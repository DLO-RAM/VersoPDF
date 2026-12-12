using System.Security.Cryptography;
using System.Text;
using VersoPdf.Documents;
using VersoPdf.Resilience;
using Xunit;

namespace VersoPdf.Tests;

// U-SW-13..15. Requirements: F5 (external changes are never overwritten), F14 (no leftover copy of removed content), S6 (safe write).
// The real file system, with hooks: OnFlush runs while the temporary file is being flushed (another program acting on the target
// in the meantime); DeleteFault decides whether a Delete throws.
internal sealed class HookFs(IFileSystem inner) : IFileSystem
{
    public Action OnFlush { get; set; } = () => { };
    public Func<string, Exception?> DeleteFault { get; set; } = _ => null;
    public List<string> Deletes { get; } = [];

    public FileStatInfo? Stat(string path) => inner.Stat(path);
    public FileAttributes GetAttributes(string path) => inner.GetAttributes(path);
    public Stream OpenRead(string path) => inner.OpenRead(path);
    public Stream CreateNew(string path) => inner.CreateNew(path);

    public void FlushToDisk(Stream stream)
    {
        inner.FlushToDisk(stream);
        OnFlush();
    }

    public void Replace(string source, string destination, string backup) => inner.Replace(source, destination, backup);
    public void Move(string source, string destination, bool overwrite) => inner.Move(source, destination, overwrite);

    public void Delete(string path)
    {
        Deletes.Add(path);
        if (DeleteFault(path) is { } e) throw e;
        inner.Delete(path);
    }
}

// The process-wide Log sends its lines to one folder: a test that reads the log takes it over alone, then puts the previous folder back.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LogFolder
{
    public const string Name = "log folder";
    static readonly System.Reflection.FieldInfo s_field = typeof(Log).GetField("s_dir", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
        ?? throw new InvalidOperationException("Log has no s_dir field: update LogFolder");

    public static IDisposable Redirect(string directory)
    {
        var previous = (string?)s_field.GetValue(null);
        Log.Initialize(directory);
        return new Restore(() => s_field.SetValue(null, previous));
    }

    sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}

[Collection(LogFolder.Name)]
public sealed class SafeFileWriterRaceTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly HookFs _fs = new(new RealFileSystem());

    public void Dispose() => _dir.Dispose();

    static byte[] OldPdf => Encoding.ASCII.GetBytes("%PDF-1.4\nold content\n%%EOF\n");
    static byte[] NewPdf => Encoding.ASCII.GetBytes("%PDF-1.4\nnew content\n%%EOF\n");
    static byte[] TheirPdf => Encoding.ASCII.GetBytes("%PDF-1.4\nwritten by another program meanwhile, longer\n%%EOF\n");

    string Original()
    {
        var path = _dir.File("doc.pdf");
        File.WriteAllBytes(path, OldPdf);
        return path;
    }

    static DocumentSnapshot Snapshot(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return new DocumentSnapshot(1, path, bytes, bytes.Length, File.GetLastWriteTimeUtc(path), Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    IEnumerable<string> Leftovers() => Directory.GetFileSystemEntries(_dir.Path)
        .Where(e => e.EndsWith(Product.TempFileSuffix, StringComparison.Ordinal) || e.EndsWith(Product.BackupFileSuffix, StringComparison.Ordinal));

    [Trait("Req", "F5")]
    [Fact] // U-SW-13: the external-change check holds until the replace, not only before the temporary file is written
    public void U_SW_13_a_change_of_the_target_while_the_temporary_file_is_written_is_an_external_change()
    {
        var path = Original();
        var reference = Snapshot(path);
        _fs.OnFlush = () => File.WriteAllBytes(path, TheirPdf);
        var bytes = NewPdf;
        var r = new SafeFileWriter(_fs).Save(path, bytes, bytes.Length, reference);
        Assert.Equal(WriteOutcome.ExternalChange, r.Outcome);
        Assert.Equal(TheirPdf, File.ReadAllBytes(path));                         // the other program's version is kept
        Assert.Empty(Leftovers());
    }

    [Trait("Req", "F5")]
    [Fact] // U-SW-13: a target deleted meanwhile is an external change too (never recreated silently, never a plain failure)
    public void U_SW_13_the_target_deleted_while_the_temporary_file_is_written_is_an_external_change()
    {
        var path = Original();
        var reference = Snapshot(path);
        _fs.OnFlush = () => File.Delete(path);
        var bytes = NewPdf;
        var r = new SafeFileWriter(_fs).Save(path, bytes, bytes.Length, reference);
        Assert.Equal(WriteOutcome.ExternalChange, r.Outcome);
        Assert.False(File.Exists(path), "the deleted file was recreated");
        Assert.Empty(Leftovers());
    }

    [Trait("Req", "S6")]
    [Fact] // U-SW-14: a backup left behind after a successful replace is written to the log with its name
    public void U_SW_14_a_backup_that_cannot_be_deleted_after_the_replace_is_logged()
    {
        var logs = Path.Combine(_dir.Path, "logs");
        using (LogFolder.Redirect(logs))
        {
            var path = Original();
            _fs.DeleteFault = p => p.EndsWith(Product.BackupFileSuffix, StringComparison.Ordinal) ? new IOException("simulated: backup in use") : null;
            var bytes = NewPdf;
            var r = new SafeFileWriter(_fs).Save(path, bytes, bytes.Length, Snapshot(path));
            Assert.Equal(WriteOutcome.Success, r.Outcome);
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
        var backup = Path.GetFileName(Assert.Single(Leftovers()));
        var logged = Directory.Exists(logs) ? string.Concat(Directory.GetFiles(logs).Select(File.ReadAllText)) : "";
        Assert.Contains(backup, logged, StringComparison.Ordinal);
    }

    [Trait("Req", "F14")]
    [Fact] // U-SW-15: the backup holds the content the cleaner removed; a brief sharing violation on its deletion does not leave it behind
    public void U_SW_15_a_backup_whose_deletion_fails_once_is_deleted_by_a_retry()
    {
        var path = Original();
        var failures = 1;
        _fs.DeleteFault = p => p.EndsWith(Product.BackupFileSuffix, StringComparison.Ordinal) && failures-- > 0
            ? new IOException("sharing violation", unchecked((int)0x80070020))
            : null;
        var bytes = NewPdf;
        var r = new SafeFileWriter(_fs).Save(path, bytes, bytes.Length, Snapshot(path));
        Assert.Equal(WriteOutcome.Success, r.Outcome);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Empty(Leftovers());
    }
}
