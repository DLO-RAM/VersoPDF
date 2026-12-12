using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using VersoPdf.Flatten;
using Xunit;

namespace VersoPdf.Tests;

// U-QP-14 (S5): the time limit of a qpdf run covers its output too. A process that inherited the write end of qpdf's output
// pipes keeps them open after qpdf exits; the run must still end within its limit, as a timeout, never as a success.
// VersoPdf.TestHelper is the fake qpdf. Its child needs a job that allows one (the runner's own job refuses any child):
// the run is created in a test job without limits, which also kills the child when the test ends.
[Collection("cwd")]
public sealed class QpdfDrainTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly SafeFileHandle _job = CreateKillOnCloseJob();

    public void Dispose()
    {
        _job.Dispose();
        _dir.Dispose();
    }

    static readonly string Helper = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "VersoPdf.TestHelper",
        "bin", new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name, "net11.0", "VersoPdf.TestHelper.exe"));

    [Trait("Req", "S5")]
    [Fact] // U-QP-14
    public async Task U_QP_14_output_kept_open_after_qpdf_exits_ends_the_run_within_its_limit_as_a_timeout()
    {
        var pid = _dir.File("pid.txt");
        var runner = new QpdfRunner(Helper, TimeSpan.FromSeconds(3), 1L << 30) { JobAtCreationForTests = _job };
        var clock = Stopwatch.StartNew();
        var r = await runner.RunAsync(["leak-stdout", pid], _dir.Path, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True(File.Exists(pid + ".child"), "control: the child holding the output did not start");
        Assert.True(File.Exists(pid), "control: the fake qpdf did not reach its end");
        var child = Process.GetProcessById(int.Parse(File.ReadAllText(pid + ".child"), CultureInfo.InvariantCulture));
        Assert.False(child.HasExited, "control: the child holding the output is gone");
        Assert.Equal(QpdfOutcome.Timeout, r.Outcome);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"the run took {clock.Elapsed} with a 3 s limit");
    }

    static SafeFileHandle CreateKillOnCloseJob()
    {
        var job = CreateJobObjectW(IntPtr.Zero, null);
        Assert.False(job.IsInvalid);
        var info = new ExtendedLimit { Basic = new BasicLimit { LimitFlags = 0x2000 /* KILL_ON_JOB_CLOSE */ } };
        Assert.True(SetInformationJobObject(job, 9, ref info, Marshal.SizeOf<ExtendedLimit>()));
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

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref ExtendedLimit info, int length);
}
