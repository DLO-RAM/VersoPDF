using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace VersoPdf.E2E;

// Every process a test starts joins one Job Object with KILL_ON_JOB_CLOSE, held open by the test process only. Its children
// (WebView2 browser and renderers, qpdf) inherit the job. When the test process ends for any reason (normal exit, killed,
// out of memory, session closed), Windows closes the handle and kills the whole tree: no orphan app or WebView2 is left.
internal static class TestProcessJob
{
    static readonly SafeFileHandle s_job = Create();

    public static void Add(Process process)
    {
        if (!AssignProcessToJobObject(s_job, process.Handle))
            throw new InvalidOperationException($"AssignProcessToJobObject failed ({Marshal.GetLastWin32Error()}) for process {process.Id}");
    }

    static SafeFileHandle Create()
    {
        var job = CreateJobObjectW(IntPtr.Zero, null);
        if (job.IsInvalid) throw new InvalidOperationException($"CreateJobObject failed ({Marshal.GetLastWin32Error()})");
        var info = new ExtendedLimit { Basic = new BasicLimit { LimitFlags = 0x2000 /* KILL_ON_JOB_CLOSE */ } };
        if (!SetInformationJobObject(job, 9 /* JobObjectExtendedLimitInformation */, ref info, Marshal.SizeOf<ExtendedLimit>()))
            throw new InvalidOperationException($"SetInformationJobObject failed ({Marshal.GetLastWin32Error()})");
        return job;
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref ExtendedLimit info, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
}
