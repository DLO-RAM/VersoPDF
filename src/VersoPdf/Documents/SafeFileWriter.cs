using System.Security.Cryptography;
using System.Text;
using VersoPdf.Resilience;

namespace VersoPdf.Documents;

public sealed record FileStatInfo(long Size, DateTime LastWriteTimeUtc);

// Every disk operation of a save, so failures can be simulated (S6).
public interface IFileSystem
{
    FileStatInfo? Stat(string path);
    FileAttributes GetAttributes(string path);
    Stream OpenRead(string path);
    Stream CreateNew(string path);
    void FlushToDisk(Stream stream);
    void Replace(string source, string destination, string backup);
    void Move(string source, string destination, bool overwrite);
    void Delete(string path);
}

public sealed class RealFileSystem : IFileSystem
{
    public FileStatInfo? Stat(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? new FileStatInfo(info.Length, info.LastWriteTimeUtc) : null;
    }

    public FileAttributes GetAttributes(string path) => File.GetAttributes(path);
    public Stream OpenRead(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    // Not hidden: a moved or replaced temp keeps its attributes, and the saved file must never be hidden.
    public Stream CreateNew(string path) => new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);

    public void FlushToDisk(Stream stream)
    {
        if (stream is FileStream fs)
            fs.Flush(flushToDisk: true);
        else
            stream.Flush();
    }

    // A backup name is mandatory: without it, ERROR_UNABLE_TO_MOVE_REPLACEMENT (1176) can leave the original deleted.
    // ignoreMetadataErrors = REPLACEFILE_IGNORE_MERGE_ERRORS: sync clients and odd file systems must not fail the save.
    public void Replace(string source, string destination, string backup) => File.Replace(source, destination, backup, ignoreMetadataErrors: true);
    public void Move(string source, string destination, bool overwrite) => File.Move(source, destination, overwrite);

    public void Delete(string path)
    {
        if (File.Exists(path))
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
    }
}

// OriginalMoved: the new version is in place but the original could not be put back nor deleted: it is at BackupPath.
public enum WriteOutcome { Success, Failed, ReadOnly, Locked, AccessDenied, DiskFull, ExternalChange, Corrupt, OriginalMoved }

// NewReference: on success, the written bytes as the tab's new reference (F5). Message: technical detail for the log
// (both paths when the original could not be put back). BackupPath: where the original is, for OriginalMoved and that failure.
public sealed record WriteResult(WriteOutcome Outcome, string Message, DocumentSnapshot? NewReference = null, string? BackupPath = null);

// Writes a whole PDF without ever risking the original: temporary file in the same folder, flushed, then ReplaceFile (S6).
// Synchronous: callers run it off the UI thread.
public sealed class SafeFileWriter(IFileSystem fs)
{
    const int TailWindow = 1024;
    const int ReplaceAttempts = 5;
    static readonly TimeSpan ReplaceRetryDelay = TimeSpan.FromMilliseconds(250);
    const int BackupDeleteAttempts = 4;
    static readonly TimeSpan BackupDeleteRetryDelay = TimeSpan.FromMilliseconds(100);
    static readonly byte[] s_header = Encoding.ASCII.GetBytes("%PDF-");
    static readonly byte[] s_eof = Encoding.ASCII.GetBytes("%%EOF");

    // Shape of a whole PDF: same rule as opening, "%PDF-" in the first 1024 bytes, and "%%EOF" in the last 1024.
    public static bool LooksComplete(ReadOnlySpan<byte> bytes) =>
        bytes[..Math.Min(bytes.Length, TailWindow)].IndexOf(s_header) >= 0 && bytes[Math.Max(0, bytes.Length - TailWindow)..].IndexOf(s_eof) >= 0;

    // reference: the tab's snapshot when saving over its own file (external-change check), else null.
    public WriteResult Save(string path, byte[] bytes, long announcedSize, DocumentSnapshot? reference, bool allowExternalChange = false)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length != announcedSize || !LooksComplete(bytes)) return new WriteResult(WriteOutcome.Corrupt, "bytes are not a complete PDF");
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full)!;
        var name = Path.GetFileName(full);
        // Short names: each component stays under 255 characters whatever the document name.
        var stem = name.Length > 100 ? name[..100] : name;
        var temp = Path.Combine(dir, $".{stem}.{Guid.NewGuid().ToString("N")[..12]}" + Product.TempFileSuffix);
        var backup = Path.Combine(dir, $".{stem}.{Guid.NewGuid().ToString("N")[..12]}" + Product.BackupFileSuffix);
        var exists = false;
        try
        {
            var stat = fs.Stat(full);
            exists = stat is not null;
            if (exists && (fs.GetAttributes(full) & FileAttributes.ReadOnly) != 0) return new WriteResult(WriteOutcome.ReadOnly, full);
            // Changed or deleted since it was opened: never overwritten or recreated silently (F5).
            if (reference is not null && !allowExternalChange && (!exists || ChangedOnDisk(full, stat!, reference)))
                return new WriteResult(WriteOutcome.ExternalChange, full);
            using (var stream = fs.CreateNew(temp))
            {
                stream.Write(bytes);
                fs.FlushToDisk(stream);
            }
            // Checked again right before the replace: another program may have written or deleted the file meanwhile (F5).
            if (reference is not null && !allowExternalChange && (fs.Stat(full) is not { } again || ChangedOnDisk(full, again, reference)))
            {
                TryDelete(temp);
                return new WriteResult(WriteOutcome.ExternalChange, full);
            }
            if (exists)
            {
                ReplaceWithRetry(temp, full, backup);
                DeleteBackup(backup);
            }
            else
                fs.Move(temp, full, overwrite: false);
            return new WriteResult(WriteOutcome.Success, full, Written(full, bytes, reference));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var code = e.HResult & 0xFFFF;
            if (exists && code == 1177) return PutBack(full, temp, backup, e, bytes, reference); // ERROR_UNABLE_TO_MOVE_REPLACEMENT_2: original sits under the backup name
            TryDelete(temp);
            // File or path not found by the replace: the file was deleted after the last check, never recreated silently (F5).
            if (exists && reference is not null && code is 2 or 3 && Gone(full)) return new WriteResult(WriteOutcome.ExternalChange, full);
            var outcome = e switch
            {
                UnauthorizedAccessException => WriteOutcome.AccessDenied,
                _ when code is 32 or 33 or 1175 => WriteOutcome.Locked, // sharing/lock violation, ERROR_UNABLE_TO_REMOVE_REPLACED
                _ when code is 112 or 39 => WriteOutcome.DiskFull,
                _ => WriteOutcome.Failed,
            };
            return new WriteResult(outcome, e.GetType().Name + " " + code);
        }
    }

    // The written bytes as the new reference; a failed stat after the write is not a failed save (the next check compares hashes).
    DocumentSnapshot Written(string full, byte[] bytes, DocumentSnapshot? reference)
    {
        FileStatInfo? written = null;
        try
        {
            written = fs.Stat(full);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new DocumentSnapshot(reference?.DocId ?? 0, full, bytes, bytes.Length, written?.LastWriteTimeUtc ?? DateTime.MinValue,
            Convert.ToHexStringLower(SHA256.HashData(bytes))) { FileId = reference?.FileId };
    }

    // Size and date as when opened = unchanged; otherwise only a different hash is a real change (F5).
    bool ChangedOnDisk(string full, FileStatInfo stat, DocumentSnapshot reference)
    {
        if (stat.Size == reference.Size && stat.LastWriteTimeUtc == reference.LastWriteTimeUtc) return false;
        using var s = fs.OpenRead(full);
        return Convert.ToHexStringLower(SHA256.HashData(s)) != reference.Sha256;
    }

    // Sharing violations from sync clients or antivirus scans are usually brief (S6).
    void ReplaceWithRetry(string temp, string full, string backup)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                fs.Replace(temp, full, backup);
                return;
            }
            catch (IOException e) when ((e.HResult & 0xFFFF) is 32 or 33 or 1175 && attempt < ReplaceAttempts)
            {
                Thread.Sleep(ReplaceRetryDelay);
            }
        }
    }

    // The original is under the backup name: put it back; if impossible, at least put the new version in place.
    WriteResult PutBack(string full, string temp, string backup, Exception e, byte[] bytes, DocumentSnapshot? reference)
    {
        try
        {
            fs.Move(backup, full, overwrite: false);
            TryDelete(temp);
            return new WriteResult(WriteOutcome.Failed, e.GetType().Name + " 1177, original restored");
        }
        catch (Exception again) when (again is IOException or UnauthorizedAccessException)
        {
            var message = $"the original could not be put back: it is at \"{backup}\"; expected at \"{full}\"";
            try
            {
                fs.Move(temp, full, overwrite: false);
                return new WriteResult(WriteOutcome.OriginalMoved, message, Written(full, bytes, reference), backup); // saved: new reference
            }
            catch (Exception third) when (third is IOException or UnauthorizedAccessException)
            {
                TryDelete(temp);
                return new WriteResult(WriteOutcome.Failed, message, BackupPath: backup);
            }
        }
    }

    // The backup is the previous version (with what the cleaner removed, F14): a brief sharing violation (antivirus, sync client,
    // indexer) is retried; a backup that stays is named in the log (S6).
    void DeleteBackup(string backup)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                fs.Delete(backup);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt < BackupDeleteAttempts && (e.HResult & 0xFFFF) is 5 or 32 or 33)
                {
                    Thread.Sleep(BackupDeleteRetryDelay);
                    continue;
                }
                Log.Write($"save: the previous version is left next to the file as {Path.GetFileName(backup)} ({e.GetType().Name} {e.HResult & 0xFFFF})");
                return;
            }
        }
    }

    bool Gone(string full)
    {
        try
        {
            return fs.Stat(full) is null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    void TryDelete(string path)
    {
        try
        {
            fs.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

// The host owns the "modified" flag: pdf.js resets its own even when saving fails.
public sealed class DirtyTracker
{
    int _lastSeq;

    public bool Dirty { get; private set; }

    public void Modified(int seq)
    {
        _lastSeq = Math.Max(_lastSeq, seq);
        Dirty = true;
    }

    // Token = the last modification included in the bytes being saved.
    public int BeginSave() => _lastSeq;

    // Clean only if the write succeeded and nothing was modified since the bytes were produced.
    public void CompleteSave(int token, bool success)
    {
        if (success && token == _lastSeq) Dirty = false;
    }
}
