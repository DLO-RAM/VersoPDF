using System.Runtime.InteropServices;

namespace VersoPdf.Windowing;

// Win32 pieces WinForms does not expose: monitor DPI, the launcher's show state, DWM transitions, restore + foreground.
public static partial class NativeWindows
{
    public static PixelRect ToPixel(Rectangle r) => new(r.X, r.Y, r.Width, r.Height);
    public static Rectangle ToRectangle(PixelRect r) => new(r.X, r.Y, r.Width, r.Height);

    // Screens in physical pixels (the process is per-monitor DPI aware) with their effective DPI.
    public static List<ScreenInfo> Screens() =>
        Screen.AllScreens.Select(s => new ScreenInfo(s.DeviceName, ToPixel(s.Bounds), ToPixel(s.WorkingArea), MonitorDpi(s.Bounds), s.Primary)).ToList();

    static int MonitorDpi(Rectangle bounds)
    {
        var monitor = MonitorFromPoint(new POINT { X = bounds.X + bounds.Width / 2, Y = bounds.Y + bounds.Height / 2 }, 2 /* MONITOR_DEFAULTTONEAREST */);
        return GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out var dpiX, out _) == 0 && dpiX > 0 ? (int)dpiX : 96;
    }

    // True when the launcher asked for a minimized window (shortcut "Run: Minimized", SW_SHOWMINNOACTIVE...).
    public static bool StartedMinimized()
    {
        var si = new STARTUPINFOW { cb = Marshal.SizeOf<STARTUPINFOW>() };
        GetStartupInfoW(ref si);
        return (si.dwFlags & 1 /* STARTF_USESHOWWINDOW */) != 0 && si.wShowWindow is 2 or 6 or 7 or 11;
    }

    // No minimize/restore animation (the hidden test window must never be drawn on a monitor).
    public static void DisableTransitions(IntPtr hwnd)
    {
        var on = 1;
        _ = DwmSetWindowAttribute(hwnd, 3 /* DWMWA_TRANSITIONS_FORCEDISABLED */, ref on, sizeof(int));
    }

    // F18: dark title bar (Windows 10 2004+), then on Windows 11 the exact colours of caption, caption text and
    // border, as COLORREF (0x00BBGGRR). Returns the attributes that failed (Windows 10 refuses 34 to 36), for the log.
    public static IReadOnlyList<string> UseDarkTitleBar(IntPtr hwnd, int caption, int text, int border)
    {
        var failed = new List<string>();
        void Set(int attribute, int value, string name)
        {
            var hr = DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));
            if (hr != 0) failed.Add($"{name} 0x{hr:X8}");
        }
        Set(20, 1, "DWMWA_USE_IMMERSIVE_DARK_MODE");
        Set(35, caption, "DWMWA_CAPTION_COLOR");
        Set(36, text, "DWMWA_TEXT_COLOR");
        Set(34, border, "DWMWA_BORDER_COLOR");
        return failed;
    }

    // F18: a drop-down menu window with the rounded corners of the Windows 11 menus
    // (DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND, 8 px) and a DWM border colour (COLORREF). Returns what failed (Windows 10).
    public static IReadOnlyList<string> UseRoundedPopup(IntPtr hwnd, int border)
    {
        var failed = new List<string>();
        var round = 2;
        var hr = DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
        if (hr != 0) failed.Add($"DWMWA_WINDOW_CORNER_PREFERENCE 0x{hr:X8}");
        hr = DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int));
        if (hr != 0) failed.Add($"DWMWA_BORDER_COLOR 0x{hr:X8}");
        return failed;
    }

    // Restores the previous state (normal or maximized) if minimized, then asks for the foreground
    // (granted when the forwarding client called AllowSetForegroundWindow).
    public static void BringToFront(Form form)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (form.WindowState == FormWindowState.Minimized) _ = ShowWindow(form.Handle, 9 /* SW_RESTORE */);
        _ = SetForegroundWindow(form.Handle);
    }

    // A minimized window that will come back maximized (WPF_RESTORETOMAXIMIZED).
    public static bool RestoresToMaximized(IntPtr hwnd)
    {
        var p = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        return GetWindowPlacement(hwnd, ref p) && (p.flags & 2) != 0;
    }

    // Keeps a minimized window's "restore to maximized" (used when it starts minimized from a maximized placement).
    public static void SetRestoresToMaximized(IntPtr hwnd)
    {
        var p = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(hwnd, ref p)) return;
        p.flags |= 2; // WPF_RESTORETOMAXIMIZED
        p.showCmd = 7; // SW_SHOWMINNOACTIVE: stays minimized, not activated
        _ = SetWindowPlacement(hwnd, ref p);
    }

    // Libraries load from System32 and the application folder only, never from the current directory or PATH (first thing in Main).
    public static void HardenDllSearch() => _ = SetDefaultDllDirectories(0x800 /* SYSTEM32 */ | 0x200 /* APPLICATION_DIR */);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetDefaultDllDirectories(uint flags);

    // Windows shutdown with unsaved changes: the reason is shown in the shutdown screen (F5).
    public static void BlockShutdown(IntPtr hwnd, string reason) => _ = ShutdownBlockReasonCreate(hwnd, reason);
    public static void UnblockShutdown(IntPtr hwnd) => _ = ShutdownBlockReasonDestroy(hwnd);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShutdownBlockReasonCreate(IntPtr hwnd, string reason);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShutdownBlockReasonDestroy(IntPtr hwnd);

    [StructLayout(LayoutKind.Sequential)]
    struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WINDOWPLACEMENT
    {
        public int length, flags, showCmd;
        public POINT ptMinPosition, ptMaxPosition;
        public RECT rcNormalPosition;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT placement);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT placement);

    [StructLayout(LayoutKind.Sequential)]
    struct STARTUPINFOW
    {
        public int cb;
        public nint lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public nint lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromPoint(POINT pt, uint flags);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [LibraryImport("kernel32.dll")]
    private static partial void GetStartupInfoW(ref STARTUPINFOW info);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(IntPtr hwnd, int command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr hwnd);
}
