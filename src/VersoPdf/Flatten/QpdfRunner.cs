using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using VersoPdf.Resilience;

namespace VersoPdf.Flatten;

public enum QpdfOutcome { Success, SuccessWithWarnings, Failed, Timeout, MemoryLimit, Crashed, NotFound }

public enum PasswordState { NotEncrypted, RestrictionsOnly, PasswordProtected, Unknown }

// StdoutBytes: the raw output (qpdf --json is read from it without decoding); Stdout: decoded when within MaxOutputBytes.
public sealed record QpdfResult(QpdfOutcome Outcome, int ExitCode, string Stdout, string Stderr, bool Truncated)
{
    public byte[] StdoutBytes { get; init; } = [];
}

// One qpdf run (S5); a seam for the callers' tests.
public interface IQpdfRunner
{
    Task<QpdfResult> RunAsync(IReadOnlyList<string> args, string workingDirectory, CancellationToken cancellation, int stdoutLimit = QpdfRunner.MaxOutputBytes);
}

// qpdf created inside a Job Object (memory limit, one process, killed on timeout), argument list without shell, bounded output (S5).
public sealed partial class QpdfRunner(string exe, TimeSpan timeout, long memoryLimitBytes) : IQpdfRunner
{
    public const int MaxOutputBytes = 64 * 1024;
    public const long DefaultMemoryLimit = 1L << 30;
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);
    // After qpdf exits, its output must close within the rest of the time limit, and never less than this.
    static readonly TimeSpan MinOutputWait = TimeSpan.FromSeconds(1);

    // Only next to the application, never from PATH.
    public static string DefaultPath(string appDirectory) => Path.Combine(appDirectory, "qpdf", "qpdf.exe");

    // qpdf --requires-password: 0 open password, 3 restrictions only, 2 not encrypted (F6).
    public static PasswordState InterpretRequiresPassword(int exitCode) => exitCode switch
    {
        0 => PasswordState.PasswordProtected, 3 => PasswordState.RestrictionsOnly, 2 => PasswordState.NotEncrypted, _ => PasswordState.Unknown,
    };

    // Test seams: called with the process handle right after qpdf is created; a handle put in place of the job at creation.
    internal Action<SafeProcessHandle>? AfterStartForTests { get; init; }
    internal SafeHandle? JobAtCreationForTests { get; init; }
    // Called with each argument list and working folder, before qpdf is created.
    internal Action<IReadOnlyList<string>, string>? ArgumentsForTests { get; init; }

    // stdoutLimit: larger for qpdf --json (FlattenVerifier caps it at 16 MiB).
    public Task<QpdfResult> RunAsync(IReadOnlyList<string> args, string workingDirectory, CancellationToken cancellation, int stdoutLimit = MaxOutputBytes) =>
        RunAsync(args, null, workingDirectory, stdoutLimit, cancellation);

    // input: what qpdf reads on its standard input, for arguments that must not appear in a command line (@-, F26); at most
    // QpdfProcess.MaxInputBytes.
    public Task<QpdfResult> RunWithInputAsync(IReadOnlyList<string> args, byte[] input, string workingDirectory, CancellationToken cancellation) =>
        RunAsync(args, input, workingDirectory, MaxOutputBytes, cancellation);

    async Task<QpdfResult> RunAsync(IReadOnlyList<string> args, byte[]? input, string workingDirectory, int stdoutLimit, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentsForTests?.Invoke(args, workingDirectory);
        if (!File.Exists(exe)) return new(QpdfOutcome.NotFound, -1, "", "", false);
        using var job = CreateJob(memoryLimitBytes);
        QpdfProcess process;
        try
        {
            // Created inside the job (qpdf starts no child, and the job refuses any); if it cannot be, qpdf never runs: fail closed.
            process = QpdfProcess.Start(Path.GetFullPath(exe), args, workingDirectory, JobAtCreationForTests ?? job, input);
        }
        catch (Win32Exception ex)
        {
            Log.Write("qpdf: start failed " + ex.NativeErrorCode);
            var missing = ex.NativeErrorCode is 2 /* FILE_NOT_FOUND */ or 3 /* PATH_NOT_FOUND */ or 193 /* BAD_EXE_FORMAT */ or 267 /* DIRECTORY */;
            return new(missing ? QpdfOutcome.NotFound : QpdfOutcome.Failed, -1, "", "", false);
        }
        using (process)
        {
            AfterStartForTests?.Invoke(process.Handle);
            var clock = Stopwatch.StartNew();
            using var stopDrains = new CancellationTokenSource();
            var stdout = DrainAsync(process.Output, stdoutLimit, stopDrains.Token);
            var stderr = DrainAsync(process.Error, MaxOutputBytes, stopDrains.Token);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            limit.CancelAfter(timeout);
            var timedOut = false;
            try
            {
                await WaitForExitAsync(process.Exited, limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                timedOut = true;
                if (!TerminateJobObject(job, 1)) process.Terminate(1);
            }
            await WaitForExitAsync(process.Exited, CancellationToken.None).ConfigureAwait(false);
            // S5: the limit covers the output too. A process that inherited the write end of a pipe would keep it open after qpdf exits.
            var drains = Task.WhenAll(stdout, stderr);
            var left = timeout - clock.Elapsed;
            try
            {
                await drains.WaitAsync(left > MinOutputWait ? left : MinOutputWait).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                Log.Write("qpdf: output still open after exit; run refused as a timeout");
                await StopDrainsAsync(drains, stopDrains, process).ConfigureAwait(false);
                return new(QpdfOutcome.Timeout, -1, "", "", false);
            }
            var (o, ot) = await stdout.ConfigureAwait(false);
            var (e, et) = await stderr.ConfigureAwait(false);
            var code = process.ExitCode;
            // The job's peak tells a refused allocation (memory limit) from another failure.
            var atLimit = QueryInformationJobObject(job, 9, out var info, Marshal.SizeOf<ExtendedLimit>(), IntPtr.Zero)
                && (long)info.PeakProcessMemoryUsed + (16 << 20) >= memoryLimitBytes;
            var outcome = timedOut ? QpdfOutcome.Timeout : code switch
            {
                0 => QpdfOutcome.Success, 3 => QpdfOutcome.SuccessWithWarnings, _ when atLimit => QpdfOutcome.MemoryLimit, >= 0xC0000000 => QpdfOutcome.Crashed, _ => QpdfOutcome.Failed,
            };
            var text = o.Length <= MaxOutputBytes ? Encoding.UTF8.GetString(o) : "";
            return new(outcome, (int)code, text, Encoding.UTF8.GetString(e), ot || et) { StdoutBytes = o };
        }
    }

    static async Task WaitForExitAsync(WaitHandle exited, CancellationToken cancellation)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = ThreadPool.RegisterWaitForSingleObject(exited, static (state, _) => ((TaskCompletionSource)state!).TrySetResult(), done, Timeout.Infinite, executeOnlyOnce: true);
        try
        {
            await done.Task.WaitAsync(cancellation).ConfigureAwait(false);
        }
        finally
        {
            wait.Unregister(null);
        }
    }

    // Reads to the end so the process never blocks on a full pipe; keeps at most `limit` bytes. Stopped: returns what it has.
    static async Task<(byte[] Bytes, bool Truncated)> DrainAsync(Stream stream, int limit, CancellationToken stop)
    {
        using var kept = new MemoryStream();
        var buffer = new byte[65536];
        var truncated = false;
        try
        {
            int n;
            while ((n = await stream.ReadAsync(buffer, stop).ConfigureAwait(false)) > 0)
            {
                var take = (int)Math.Min(n, limit - kept.Length);
                if (take > 0) kept.Write(buffer, 0, take);
                truncated |= take < n;
            }
        }
        catch (Exception e) when (stop.IsCancellationRequested && e is OperationCanceledException or IOException)
        {
            truncated = true;
        }
        return (kept.ToArray(), truncated);
    }

    // The reads are synchronous pipe reads: each pending one is cancelled (CancelIoEx), so that closing the pipes cannot block.
    static async Task StopDrainsAsync(Task drains, CancellationTokenSource stop, QpdfProcess process)
    {
        await stop.CancelAsync().ConfigureAwait(false);
        for (var i = 0; i < 40 && !drains.IsCompleted; i++)
        {
            CancelIoEx(process.Output.SafeFileHandle, IntPtr.Zero);
            CancelIoEx(process.Error.SafeFileHandle, IntPtr.Zero);
            await Task.WhenAny(drains, Task.Delay(50, CancellationToken.None)).ConfigureAwait(false);
        }
        if (!drains.IsCompleted) Log.Write("qpdf: output reads could not be cancelled");
    }

    static SafeFileHandle CreateJob(long memoryLimit)
    {
        var job = CreateJobObjectW(IntPtr.Zero, null);
        if (job.IsInvalid) throw new IOException("CreateJobObject failed", Marshal.GetLastPInvokeError());
        // ACTIVE_PROCESS (1) | PROCESS_MEMORY | DIE_ON_UNHANDLED_EXCEPTION (no error dialog) | KILL_ON_JOB_CLOSE
        var info = new ExtendedLimit { Basic = new BasicLimit { LimitFlags = 0x8 | 0x100 | 0x400 | 0x2000, ActiveProcessLimit = 1 }, ProcessMemoryLimit = (nuint)memoryLimit };
        if (!SetInformationJobObject(job, 9 /* JobObjectExtendedLimitInformation */, ref info, Marshal.SizeOf<ExtendedLimit>()))
            throw new IOException("SetInformationJobObject failed", Marshal.GetLastPInvokeError());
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

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryInformationJobObject(SafeFileHandle job, int infoClass, out ExtendedLimit info, int length, IntPtr returned);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref ExtendedLimit info, int length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CancelIoEx(SafeFileHandle file, IntPtr overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateJobObject(SafeFileHandle job, uint exitCode);
}
