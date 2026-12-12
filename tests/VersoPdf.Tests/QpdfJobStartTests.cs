using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using VersoPdf.Flatten;
using Xunit;

namespace VersoPdf.Tests;

// How QpdfRunner creates qpdf (S5): inside its Job Object from the first instruction, inheriting only its standard handles,
// with its argument list passed exactly.
// VersoPdf.TestHelper is the fake qpdf, as in QpdfRunnerTests.
[Collection("cwd")]
public sealed class QpdfJobStartTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    static readonly string Helper = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "VersoPdf.TestHelper",
        "bin", new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name, "net11.0", "VersoPdf.TestHelper.exe"));

    [Trait("Req", "S5")]
    [Fact] // U-QP-09
    public async Task U_QP_09_qpdf_is_inside_its_job_from_its_creation_even_if_the_runner_is_preempted()
    {
        const long limit = 300L << 20;
        uint waited = uint.MaxValue;
        var runner = new QpdfRunner(Helper, TimeSpan.FromSeconds(30), limit)
        {
            // The runner is "preempted" right after the creation: the child runs to its end before the runner goes on.
            AfterStartForTests = process => waited = WaitForSingleObject(process, 10_000),
        };
        var r = await runner.RunAsync(["job-probe"], _dir.Path, TestContext.Current.CancellationToken);
        Assert.Equal(0u, waited);
        Assert.Equal(QpdfOutcome.Success, r.Outcome);
        Assert.Equal($"job memory-limit={limit} active-limit=1", r.Stdout.Trim());
    }

    [Trait("Req", "S5")]
    [Fact] // U-QP-10
    public async Task U_QP_10_qpdf_does_not_inherit_an_unrelated_inheritable_handle()
    {
        using var marker = new EventWaitHandle(false, EventResetMode.ManualReset);
        Assert.True(SetHandleInformation(marker.SafeWaitHandle, 1 /* HANDLE_FLAG_INHERIT */, 1));
        var value = marker.SafeWaitHandle.DangerousGetHandle().ToInt64().ToString(CultureInfo.InvariantCulture);

        // Control: a plain start inherits every inheritable handle, so the probe does find and signal the event.
        var psi = new ProcessStartInfo(Helper, ["handle-probe", value]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using (var plain = Process.Start(psi)!)
        {
            var control = await plain.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            await plain.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.Equal("signaled", control.Trim());
        }
        Assert.True(marker.WaitOne(0));
        marker.Reset();

        var r = await new QpdfRunner(Helper, TimeSpan.FromSeconds(30), 1L << 30).RunAsync(["handle-probe", value], _dir.Path, TestContext.Current.CancellationToken);
        Assert.Equal(QpdfOutcome.Success, r.Outcome);
        Assert.StartsWith("not-signaled", r.Stdout.Trim(), StringComparison.Ordinal);
        Assert.False(marker.WaitOne(0));
    }

    [Trait("Req", "S5")]
    [Fact] // U-QP-11
    public async Task U_QP_11_qpdf_never_runs_when_it_cannot_be_created_in_its_job()
    {
        var pid = _dir.File("pid.txt");
        using var notAJob = new ManualResetEvent(false);
        var runner = new QpdfRunner(Helper, TimeSpan.FromSeconds(30), 1L << 30) { JobAtCreationForTests = notAJob.SafeWaitHandle };
        var r = await runner.RunAsync(["sleep", "0", pid], _dir.Path, TestContext.Current.CancellationToken);
        Assert.Equal(QpdfOutcome.Failed, r.Outcome);
        Assert.Equal(-1, r.ExitCode);
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        Assert.False(File.Exists(pid), "the fake qpdf ran");
    }

    [Trait("Req", "S5")]
    [Fact] // U-QP-12
    public async Task U_QP_12_arguments_reach_qpdf_unchanged_whatever_their_backslashes_quotes_and_spaces()
    {
        string[] args =
        [
            "echo-args", "", "--", "-", "@pages.args", "a\\b", "trailing\\", "trailing space\\ ", "x\\\"y", "\\\\\"", "\\\\server\\share\\a b\\",
            "tab\there", "two  spaces", "\"", "\"\"", "--pages=. 1-z", "C:\\dir with space\\file \"q\".pdf",
        ];
        var r = await new QpdfRunner(Helper, TimeSpan.FromSeconds(30), 1L << 30).RunAsync(args, _dir.Path, TestContext.Current.CancellationToken);
        Assert.Equal(QpdfOutcome.Success, r.Outcome);
        var lines = r.Stdout.Split("\r\n");
        Assert.Equal("", lines[^1]);
        Assert.Equal(_dir.Path, lines[0], StringComparer.OrdinalIgnoreCase);
        Assert.Equal(args.Skip(1), lines[1..^1]);
    }

    [Trait("Req", "S5")]
    [Fact] // U-QP-13
    public async Task U_QP_13_an_argument_with_a_nul_character_is_refused_before_anything_runs()
    {
        var pid = _dir.File("pid.txt");
        var runner = new QpdfRunner(Helper, TimeSpan.FromSeconds(30), 1L << 30);
        await Assert.ThrowsAsync<ArgumentException>(() => runner.RunAsync(["sleep", "0\0--", pid], _dir.Path, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(pid));
    }

    [DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetHandleInformation(SafeWaitHandle handle, uint mask, uint flags);
}
