using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace VersoPdf.Documents;

// Volume serial number + file ID: the same file whatever the path spelling (case, 8.3 name, hard link, mapped drive).
// 128-bit IDs (ReFS) use IndexHigh. Zero volume or ID means "unknown": such an identity never matches anything.
public readonly partial record struct FileIdentity(ulong Volume, ulong Index, ulong IndexHigh = 0)
{
    public bool IsValid => Volume != 0 && (Index != 0 || IndexHigh != 0);

    public static bool AreSame(FileIdentity? a, FileIdentity? b) => a is { IsValid: true } x && b is { IsValid: true } y && x == y;

    public static FileIdentity? Of(SafeFileHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        // 128-bit ID first; a file system that answers with zeros falls back to the 64-bit index.
        if (GetFileInformationByHandleEx(handle, 18 /* FileIdInfo */, out var id, Marshal.SizeOf<FileIdInfo>())
            && Valid(new FileIdentity(id.VolumeSerialNumber, id.IdLow, id.IdHigh)) is { } wide)
            return wide;
        return GetFileInformationByHandle(handle, out var info)
            ? Valid(new FileIdentity(info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow))
            : null;
    }

    // Opens the file for its metadata only (no data access, so no sharing conflict: a file another program holds with FileShare.None
    // still has an identity); call it off the UI thread (network paths).
    // Only a fully qualified file path, with the checks of a document path (no device, device name, stream or pipe share), which a
    // forwarded or chosen name could carry.
    public static FileIdentity? Of(string path)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) || DocumentRegistry.NormalizeOrNull(path) is not { } full) return null;
        // Beyond MAX_PATH, the extended prefix (as .NET adds it); the path is already full and normalised.
        var name = full.Length < 260 ? full : full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
        using var handle = CreateFile(name, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
        return handle.IsInvalid ? null : Of(handle);
    }

    static FileIdentity? Valid(FileIdentity id) => id.IsValid ? id : null;

    // Write targets (F5): the identity of `target`, then, if it has one, those of the paths in parallel; off the calling thread, all
    // within one time limit (a share that does not answer must not hold a save). An identity not read in time is null.
    // Paths has one entry per path.
    internal static async Task<(FileIdentity? Target, FileIdentity?[] Paths)> OfAllAsync(string target, IReadOnlyList<string> paths, TimeSpan limit,
        Func<string, FileIdentity?>? read = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var reader = read ?? Of;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var targetRead = Task.Run(() => reader(target));
        if (!await CompletesWithinAsync(targetRead, limit).ConfigureAwait(false) || targetRead.Result is not { } id)
            return (null, new FileIdentity?[paths.Count]);
        var pathReads = paths.Select(p => Task.Run(() => reader(p))).ToArray();
        var left = limit - clock.Elapsed;
        await CompletesWithinAsync(Task.WhenAll(pathReads), left > TimeSpan.Zero ? left : TimeSpan.Zero).ConfigureAwait(false);
        return (id, Array.ConvertAll(pathReads, r => r.IsCompletedSuccessfully ? r.Result : null));
    }

    static async Task<bool> CompletesWithinAsync(Task task, TimeSpan limit)
    {
        try
        {
            await task.WaitAsync(limit).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileIdInfo
    {
        public ulong VolumeSerialNumber, IdLow, IdHigh;
    }

    // FILETIME members are two DWORDs: 4-byte packing keeps the native layout with 64-bit fields.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public long CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    // desiredAccess 0: CreateFileW still grants FILE_READ_ATTRIBUTES, enough for both queries above.
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint desiredAccess, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation info);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out FileIdInfo info, int size);
}
