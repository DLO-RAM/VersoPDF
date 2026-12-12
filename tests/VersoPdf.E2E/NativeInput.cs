using System.Diagnostics;
using System.Runtime.InteropServices;

using System.Runtime.CompilerServices;
namespace VersoPdf.E2E;

// Real keyboard input through SendInput (CDP key events bypass browser accelerators, so they prove nothing for E-S4-02).
internal static class NativeInput
{
    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(nint h);

    [DllImport("user32.dll")]
    static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern uint SendInput(uint n, INPUT[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    struct INPUT
    {
        public uint type;
        public KEYBDINPUT ki;
        public long pad;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT
    {
        public ushort vk;
        public ushort scan;
        public uint flags;
        public uint time;
        public nint extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    delegate bool MonitorEnumProc(nint monitor, nint dc, ref RECT rect, nint data);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(nint h, out RECT r);

    [DllImport("user32.dll")]
    static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorEnumProc proc, nint data);

    public static RECT WindowRect(Process p)
    {
        p.Refresh();
        GetWindowRect(p.MainWindowHandle, out var r);
        return r;
    }

    [DllImport("user32.dll")]
    static extern bool IsIconic(nint h);

    public static bool IsMinimized(Process p)
    {
        p.Refresh();
        return p.MainWindowHandle != 0 && IsIconic(p.MainWindowHandle);
    }

    public static bool IsForeground(Process p)
    {
        p.Refresh();
        return p.MainWindowHandle != 0 && GetForegroundWindow() == p.MainWindowHandle;
    }

    public static List<RECT> Monitors()
    {
        var list = new List<RECT>();
        EnumDisplayMonitors(0, 0, (nint _, nint _, ref RECT r, nint _) =>
        {
            list.Add(r);
            return true;
        }, 0);
        return list;
    }

    public static bool Intersects(RECT a, RECT b) => a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    public static bool Focus(Process p)
    {
        p.Refresh();
        if (p.MainWindowHandle == 0) return false;
        SetForegroundWindow(p.MainWindowHandle);
        Thread.Sleep(300);
        return GetForegroundWindow() == p.MainWindowHandle;
    }

    // Sends only the given key (optionally with Ctrl); each event is sent only while the app window is still foreground.
    public static bool Key(Process p, ushort vk, bool ctrl = false, bool shift = false)
    {
        var events = new List<(ushort Vk, bool Up)>();
        if (ctrl) events.Add((0x11, false));
        if (shift) events.Add((0x10, false));
        events.Add((vk, false));
        events.Add((vk, true));
        if (shift) events.Add((0x10, true));
        if (ctrl) events.Add((0x11, true));
        var ctrlDown = false;
        var shiftDown = false;
        foreach (var (k, up) in events)
        {
            p.Refresh();
            if (GetForegroundWindow() != p.MainWindowHandle)
            {
                if (shiftDown) SendInput(1, [Make(0x10, true)], Marshal.SizeOf<INPUT>());
                if (ctrlDown) SendInput(1, [Make(0x11, true)], Marshal.SizeOf<INPUT>());
                return false;
            }
            SendInput(1, [Make(k, up)], Marshal.SizeOf<INPUT>());
            if (k == 0x11) ctrlDown = !up;
            if (k == 0x10) shiftDown = !up;
        }
        return true;
    }

    static INPUT Make(ushort vk, bool up) => new() { type = 1, ki = new KEYBDINPUT { vk = vk, flags = up ? 2u : 0u } };
}

// Starts a process with STARTF_USESHOWWINDOW + SW_SHOWMINNOACTIVE: never drawn on a monitor, no focus taken.
internal static class MinimizedLauncher
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public nint lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION
    {
        public nint hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessW(string? app, string cmd, nint pa, nint ta, bool inherit, uint flags, nint env, string? dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(nint h);

    public static System.Diagnostics.Process Start(string exe, IEnumerable<string> args)
    {
        static string Quote(string a) => "\"" + a.Replace("\"", "\\\"") + "\"";
        var cmd = string.Join(' ', new[] { exe }.Concat(args).Select(Quote));
        var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), dwFlags = 1 /* STARTF_USESHOWWINDOW */, wShowWindow = 7 /* SW_SHOWMINNOACTIVE */ };
        if (!CreateProcessW(null, cmd, 0, 0, false, 0, 0, Path.GetDirectoryName(exe), ref si, out var pi))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        var p = System.Diagnostics.Process.GetProcessById(pi.dwProcessId);
        TestProcessJob.Add(p);   // killed with the test process, whatever ends it
        return p;
    }
}

// The test process must be per-monitor-v2 DPI aware so monitor and window rectangles are physical pixels, like the app's.
internal static class DpiAwareness
{
    [DllImport("user32.dll")]
    static extern bool SetProcessDpiAwarenessContext(nint context);

    [ModuleInitializer]
    internal static void Init() => SetProcessDpiAwarenessContext(-4); // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
}
