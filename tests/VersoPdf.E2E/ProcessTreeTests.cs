using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace VersoPdf.E2E;

// Self-check of ProcessTree.Kill on a fake tree, no app launched: root ("tree", like VersoPDF) -> a parent (like the
// WebView2 browser) -> sleeping leaves, all without a console (a conhost's death would end the processes attached to it). The tree
// lives in its own job object, whose completion port reports every exit in order, including processes created during the kill.
// Required: the root exits last and nothing of the tree outlives it.
public sealed class ProcessTreeTests
{
    const int Leaves = 6;

    static readonly string Helper = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "VersoPdf.TestHelper",
        "bin", new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name, "net11.0", "VersoPdf.TestHelper.exe"));

    // Like the WebView2 browser restarting its GPU process when it dies.
    [Fact(Timeout = 120_000)]
    public void Kill_ends_the_root_last_when_a_parent_restarts_its_children() => KillRounds("respawn", Leaves);

    // A parent still creating children while the tree is being killed (the kill starts after the first Leaves children).
    [Fact(Timeout = 120_000)]
    public void Kill_ends_the_root_last_when_a_parent_keeps_creating_children() => KillRounds("spawn", 64);

    static void KillRounds(string parentMode, int children)
    {
        for (var round = 1; round <= 5; round++)
        {
            using var job = new TreeJob();
            using var root = job.StartRoot($"tree {parentMode} {children}");
            job.WaitForProcesses(2 + Leaves);

            ProcessTree.Kill(root);

            Assert.True(root.HasExited, $"{parentMode} round {round}: root alive");
            var exits = job.ExitsUntilEmpty(TimeSpan.FromSeconds(10));
            Assert.True(exits.Count > 0 && exits[^1] == root.Id && job.ActiveProcesses == 0,
                $"{parentMode} round {round}: exit order {string.Join(" ", exits.Select(id => id == root.Id ? "ROOT" : id.ToString()))}"
                + (exits.Contains(root.Id) ? "" : " (root exit not reported)") + $"; still active: {job.ActiveProcesses}");
        }
    }

    sealed class TreeJob : IDisposable
    {
        const int ExitProcess = 7, AbnormalExitProcess = 8, ActiveProcessZero = 4;

        readonly SafeFileHandle _job;
        readonly SafeFileHandle _port;

        public TreeJob()
        {
            _job = CreateJobObjectW(IntPtr.Zero, null);
            if (_job.IsInvalid) throw Fail("CreateJobObject");
            var limit = new ExtendedLimit { Basic = new BasicLimit { LimitFlags = 0x2000 /* KILL_ON_JOB_CLOSE */ } };
            if (!SetInformationJobObject(_job, 9 /* JobObjectExtendedLimitInformation */, ref limit, Marshal.SizeOf<ExtendedLimit>())) throw Fail("SetInformationJobObject");
            _port = CreateIoCompletionPort(new IntPtr(-1), IntPtr.Zero, UIntPtr.Zero, 1);
            if (_port.IsInvalid) throw Fail("CreateIoCompletionPort");
            var association = new PortAssociation { Key = IntPtr.Zero, Port = _port.DangerousGetHandle() };
            if (!SetPortInformation(_job, 7 /* JobObjectAssociateCompletionPortInformation */, ref association, Marshal.SizeOf<PortAssociation>())) throw Fail("SetInformationJobObject (port)");
        }

        // Created suspended and detached, joins the job, then runs: every descendant inherits the job.
        public Process StartRoot(string arguments)
        {
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
            if (!CreateProcessW(Helper, new StringBuilder($"\"{Helper}\" {arguments}"), IntPtr.Zero, IntPtr.Zero, false,
                    0x4 /* CREATE_SUSPENDED */ | 0x8 /* DETACHED_PROCESS */, IntPtr.Zero, null, ref startup, out var info))
                throw Fail("CreateProcess");
            try
            {
                var root = Process.GetProcessById(info.ProcessId);
                _ = root.Handle;
                if (!AssignProcessToJobObject(_job, info.Process)) throw Fail("AssignProcessToJobObject");
                if (ResumeThread(info.Thread) == uint.MaxValue) throw Fail("ResumeThread");
                return root;
            }
            finally
            {
                CloseHandle(info.Thread);
                CloseHandle(info.Process);
            }
        }

        public int ActiveProcesses
        {
            get
            {
                if (!QueryInformationJobObject(_job, 1 /* JobObjectBasicAccountingInformation */, out var a, Marshal.SizeOf<Accounting>(), IntPtr.Zero))
                    throw Fail("QueryInformationJobObject");
                return (int)a.ActiveProcesses;
            }
        }

        public void WaitForProcesses(int count)
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (ActiveProcesses < count)
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException($"fake tree: {ActiveProcesses} of {count} processes started");
                Thread.Sleep(20);
            }
        }

        // Process ids in exit order, read from the port until the job is empty (or the timeout).
        public List<int> ExitsUntilEmpty(TimeSpan timeout)
        {
            var exits = new List<int>();
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                var wait = (uint)Math.Max(1, (deadline - DateTime.UtcNow).TotalMilliseconds);
                if (!GetQueuedCompletionStatus(_port, out var message, out _, out var pid, wait)) break;
                if (message is ExitProcess or AbnormalExitProcess) exits.Add((int)pid);
                else if (message == ActiveProcessZero) break;
            }
            return exits;
        }

        public void Dispose()
        {
            _job.Dispose();
            _port.Dispose();
        }

        static InvalidOperationException Fail(string call) => new($"{call} failed ({Marshal.GetLastWin32Error()})");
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

    [StructLayout(LayoutKind.Sequential)]
    struct Accounting
    {
        public long TotalUserTime, TotalKernelTime, ThisPeriodTotalUserTime, ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PortAssociation
    {
        public IntPtr Key, Port;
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
    static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref ExtendedLimit info, int length);

    [DllImport("kernel32.dll", EntryPoint = "SetInformationJobObject", SetLastError = true)]
    static extern bool SetPortInformation(SafeFileHandle job, int infoClass, ref PortAssociation info, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool QueryInformationJobObject(SafeFileHandle job, int infoClass, out Accounting info, int length, IntPtr returned);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern SafeFileHandle CreateIoCompletionPort(IntPtr file, IntPtr existingPort, UIntPtr key, uint threads);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetQueuedCompletionStatus(SafeFileHandle port, out uint bytes, out UIntPtr key, out IntPtr overlapped, uint milliseconds);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessW(string application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles,
        uint flags, IntPtr environment, string? directory, ref StartupInfo startup, out ProcessInformation info);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);
}
