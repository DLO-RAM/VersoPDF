using System.Security.Cryptography;
using System.Text;

namespace VersoPdf.Documents;

public sealed record DocumentSnapshot(int DocId, string Path, byte[] Bytes, long Size, DateTime LastWriteTimeUtc, string Sha256)
{
    // Same file whatever the path spelling (FileIdentity); null when the file system does not provide one.
    public FileIdentity? FileId { get; init; }
}

public enum DocumentOpenError { InvalidPath, NotFound, AccessDenied, TooLarge, NotAPdf, Busy, ReadFailed }

public sealed class DocumentOpenException(DocumentOpenError error, string path, Exception? inner = null)
    : Exception(error + ": " + path, inner)
{
    public DocumentOpenError Error { get; } = error;
    public string FilePath { get; } = path;
}

// Reads a whole PDF into memory and keeps no handle on it.
public sealed class DocumentRegistry(long maxBytes = DocumentRegistry.MaxDocumentBytes)
{
    public const long MaxDocumentBytes = 1L << 30;
    const int SignatureWindow = 1024;
    static readonly byte[] s_pdfSignature = Encoding.ASCII.GetBytes("%PDF-");
    static readonly string[] s_deviceNames = ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        .. Enumerable.Range(0, 10).Select(i => "COM" + i), .. Enumerable.Range(0, 10).Select(i => "LPT" + i), "COM\u00b9", "COM\u00b2", "COM\u00b3", "LPT\u00b9", "LPT\u00b2", "LPT\u00b3"];
    // UNC shares that are not file systems: \\host\pipe\x reaches a named pipe, even on this PC.
    static readonly string[] s_deviceShares = ["PIPE", "MAILSLOT", "IPC$"];

    int _lastId;

    // Throws only DocumentOpenException (or OperationCanceledException).
    public async Task<DocumentSnapshot> OpenAsync(string path, CancellationToken ct = default)
    {
        var full = NormalizePath(path);
        try
        {
            var (bytes, stamp, _, id) = await ReadAsync(full, FileShare.Read, ct).ConfigureAwait(false);
            return Snapshot(full, bytes, stamp, id);
        }
        catch (DocumentOpenException e) when (e.InnerException is IOException io && IsSharingViolation(io)) { }
        // Another program has the file open for writing: read anyway, but only if size and date did not move (one retry).
        // A second sharing violation (file locked with FileShare.None) surfaces as Busy.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var (bytes, stamp, stable, id) = await ReadAsync(full, FileShare.ReadWrite | FileShare.Delete, ct).ConfigureAwait(false);
            if (stable) return Snapshot(full, bytes, stamp, id);
        }
        throw new DocumentOpenException(DocumentOpenError.Busy, full);
    }

    DocumentSnapshot Snapshot(string full, byte[] bytes, DateTime stamp, FileIdentity? id)
    {
        var head = bytes.AsSpan(0, Math.Min(bytes.Length, SignatureWindow));
        if (head.IndexOf(s_pdfSignature) < 0) throw new DocumentOpenException(DocumentOpenError.NotAPdf, full);
        return new DocumentSnapshot(Interlocked.Increment(ref _lastId), full, bytes, bytes.Length, stamp, Convert.ToHexStringLower(SHA256.HashData(bytes))) { FileId = id };
    }

    // Stable = size and date unchanged during the read (only meaningful when others may write).
    async Task<(byte[] Bytes, DateTime Stamp, bool Stable, FileIdentity? Id)> ReadAsync(string full, FileShare share, CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, share, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var length = fs.Length;
            if (length > maxBytes) throw new DocumentOpenException(DocumentOpenError.TooLarge, full);
            var stamp = File.GetLastWriteTimeUtc(fs.SafeFileHandle);
            var bytes = new byte[length];
            await fs.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
            var stable = fs.Length == length && File.GetLastWriteTimeUtc(fs.SafeFileHandle) == stamp;
            return (bytes, stamp, stable, FileIdentity.Of(fs.SafeFileHandle));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new DocumentOpenException(Classify(full, e), full, e);
        }
    }

    static DocumentOpenError Classify(string full, Exception e) => e switch
    {
        FileNotFoundException or DirectoryNotFoundException => DocumentOpenError.NotFound,
        UnauthorizedAccessException when Directory.Exists(full) => DocumentOpenError.NotFound,
        UnauthorizedAccessException => DocumentOpenError.AccessDenied,
        EndOfStreamException => DocumentOpenError.Busy, // truncated while reading
        IOException io when IsSharingViolation(io) => DocumentOpenError.Busy,
        _ => DocumentOpenError.ReadFailed, // includes devices reached through UNC paths (\\host\pipe\x)
    };

    static bool IsSharingViolation(IOException e) => (e.HResult & 0xFFFF) is 32 or 33;

    // Local or UNC file paths only: no device namespace (any \\.\ or \\?\ prefix, even \\?\C:\), device names or alternate data streams.
    static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || IsDeviceNamespace(path)) throw new DocumentOpenException(DocumentOpenError.InvalidPath, path ?? "");
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new DocumentOpenException(DocumentOpenError.InvalidPath, path, e);
        }
        var root = Path.GetPathRoot(full) ?? "";
        var rest = full[root.Length..];
        if (IsDeviceNamespace(full) || root.Length == 0 || rest.Contains(':', StringComparison.Ordinal)
            || rest.Split('\\', StringSplitOptions.RemoveEmptyEntries).Any(IsDeviceName) || IsDeviceShare(root))
            throw new DocumentOpenException(DocumentOpenError.InvalidPath, path);
        return full;
    }

    // The checked full path (see NormalizePath), or null.
    public static string? NormalizeOrNull(string path)
    {
        try
        {
            return NormalizePath(path);
        }
        catch (DocumentOpenException)
        {
            return null;
        }
    }

    static bool IsDeviceShare(string root) =>
        root.StartsWith(@"\\", StringComparison.Ordinal) && s_deviceShares.Contains(root.TrimEnd('\\').Split('\\')[^1], StringComparer.OrdinalIgnoreCase);

    // Device namespaces and their slash forms; check the path as given and again after Path.GetFullPath.
    public static bool IsDeviceNamespace(string p) =>
        p.StartsWith(@"\\.\", StringComparison.Ordinal) || p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\??\", StringComparison.Ordinal)
        || p.StartsWith("//./", StringComparison.Ordinal) || p.StartsWith("//?/", StringComparison.Ordinal);

    static bool IsDeviceName(string segment)
    {
        var dot = segment.IndexOf('.', StringComparison.Ordinal);
        var stem = (dot < 0 ? segment : segment[..dot]).TrimEnd(' ');
        return s_deviceNames.Contains(stem, StringComparer.OrdinalIgnoreCase);
    }
}
