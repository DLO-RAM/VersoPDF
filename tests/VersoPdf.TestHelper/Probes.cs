using System.Runtime.InteropServices;

// Probes of the fake qpdf's own process (U-QP-09, U-QP-10): its Job Object and the handles it inherited.
static class Probes
{
    // "job memory-limit=<bytes> active-limit=<n>" for the immediate job of this process, or "no-job".
    public static string Job()
    {
        if (!IsProcessInJob(GetCurrentProcess(), IntPtr.Zero, out var inJob)) return "error " + Marshal.GetLastWin32Error();
        if (!inJob) return "no-job";
        if (!QueryInformationJobObject(IntPtr.Zero, 9 /* JobObjectExtendedLimitInformation */, out var info, Marshal.SizeOf<ExtendedLimit>(), IntPtr.Zero))
            return "error " + Marshal.GetLastWin32Error();
        return $"job memory-limit={info.ProcessMemoryLimit} active-limit={info.Basic.ActiveProcessLimit}";
    }

    // Signals the event whose handle value the parent passed: it succeeds only if this process inherited that handle.
    public static string SignalEvent(string handleValue)
    {
        var handle = (IntPtr)long.Parse(handleValue, System.Globalization.CultureInfo.InvariantCulture);
        return SetEvent(handle) ? "signaled" : "not-signaled " + Marshal.GetLastWin32Error();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BasicLimit
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimit
    {
        public BasicLimit Basic;
        public ulong IoReads, IoWrites, IoOthers, IoReadBytes, IoWriteBytes, IoOtherBytes;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool QueryInformationJobObject(IntPtr job, int infoClass, out ExtendedLimit info, int length, IntPtr returned);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetEvent(IntPtr handle);
}
