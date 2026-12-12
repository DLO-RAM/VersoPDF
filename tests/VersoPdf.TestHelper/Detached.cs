using System.Runtime.InteropServices;

// Starts this helper again without a console (DETACHED_PROCESS): no conhost.exe in the fake trees of the ProcessTree self-check,
// whose death would end every process attached to its console, as the real app and WebView2 have no console.
static class Detached
{
    public static void StartAndWait(string arguments) => Wait(Start(arguments));

    public static void StartOnly(string arguments) => CloseHandle(Start(arguments));

    static IntPtr Start(string arguments)
    {
        var exe = Environment.ProcessPath!;
        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
        if (!CreateProcessW(exe, new System.Text.StringBuilder($"\"{exe}\" {arguments}"), IntPtr.Zero, IntPtr.Zero, false, 0x8 /* DETACHED_PROCESS */, IntPtr.Zero, null, ref startup, out var info))
            throw new InvalidOperationException($"CreateProcess failed ({Marshal.GetLastWin32Error()})");
        CloseHandle(info.Thread);
        return info.Process;
    }

    static void Wait(IntPtr process)
    {
        WaitForSingleObject(process, uint.MaxValue);
        CloseHandle(process);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo
    {
        public int Size;
        public string? Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2;
        public IntPtr Reserved3, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessW(string application, System.Text.StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles,
        uint flags, IntPtr environment, string? directory, ref StartupInfo startup, out ProcessInformation info);

    [DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);
}
