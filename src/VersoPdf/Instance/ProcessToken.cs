using System.Runtime.InteropServices;

namespace VersoPdf.Instance;

// Token elevation of another process (TokenElevation), for the elevated single-instance server. Least access needed.
static partial class ProcessToken
{
    const uint ProcessQueryLimitedInformation = 0x1000;
    const uint TokenQuery = 0x0008;
    const int TokenElevationClass = 20;

    public static bool IsElevated(int processId)
    {
        var process = OpenProcess(ProcessQueryLimitedInformation, false, (uint)processId);
        if (process == IntPtr.Zero) return false;
        try
        {
            if (!OpenProcessToken(process, TokenQuery, out var token)) return false;
            try
            {
                return GetTokenInformation(token, TokenElevationClass, out var elevation, sizeof(int), out _) && elevation != 0;
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    // Image path and integrity level (mandatory label RID; -1 when unknown) of a process, to check who serves the instance pipe.
    public static unsafe (string? Path, int Integrity) Describe(int processId)
    {
        var process = OpenProcess(ProcessQueryLimitedInformation, false, (uint)processId);
        if (process == IntPtr.Zero) return (null, -1);
        var label = Marshal.AllocHGlobal(256);
        try
        {
            var buffer = new char[32_768];
            var size = (uint)buffer.Length;
            string? path = null;
            fixed (char* p = buffer) if (QueryFullProcessImageNameW(process, 0, p, ref size)) path = new string(buffer, 0, (int)size);
            var integrity = -1;
            if (OpenProcessToken(process, TokenQuery, out var token))
            {
                // TOKEN_MANDATORY_LABEL -> SID: revision, count, authority (6 bytes), then the sub-authorities; the last one is the level.
                if (GetTokenInformation(token, 25 /* TokenIntegrityLevel */, label, 256, out _) && Marshal.ReadIntPtr(label) is var sid && sid != IntPtr.Zero)
                    integrity = Marshal.ReadInt32(sid, 8 + 4 * (Marshal.ReadByte(sid, 1) - 1));
                CloseHandle(token);
            }
            return (path, integrity);
        }
        finally
        {
            Marshal.FreeHGlobal(label);
            CloseHandle(process);
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageNameW(IntPtr process, uint flags, char* buffer, ref uint size);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returned);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);
}
