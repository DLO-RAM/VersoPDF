using System.Diagnostics;
using Xunit;

namespace VersoPdf.E2E;

// E-S4-05: options never travel through the single-instance pipe. Runs the delivered exe (no test DLL) in the
// production instance namespace, so it refuses to run while a real VersoPDF is open, starts the window minimized without
// activation, and leaves the user's real settings exactly as found.
public class DeliveredSingleInstanceTests
{
    static async Task WaitTitleContains(Process p, string text, int seconds = 20)
    {
        var sw = Stopwatch.StartNew();
        string title = "";
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            p.Refresh();
            title = p.MainWindowTitle;
            if (title.Contains(text, StringComparison.OrdinalIgnoreCase)) return;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.Fail($"window title never contained '{text}' (last: '{title}')");
    }

    static string[] VersoPdfPipes() => Directory.GetFiles(@"\\.\pipe\").Select(Path.GetFileName).Where(n => n!.StartsWith("VersoPDF.Test.", StringComparison.Ordinal)).ToArray()!;

    [Trait("Req", "S4")]
    [Fact(Timeout = 120_000, DisableParallelization = true)]
    public async Task E_S4_05_second_launch_with_test_flags_only_forwards_paths()
    {
        if (!AppHost.Visible) Assert.Skip("set VERSOPDF_E2E_VISIBLE=1 to run: forwarding files restores and activates the delivered window on the user's desktop. F1 is covered automatically by the test-mode E-F1 tests");
        Production.RequireNoRealInstance();
        using var settings = new Production.SettingsSnapshot();
        settings.DisableSessionRestore();   // F20: the real session is never reopened by a test
        using var files = new TempFiles();
        var first = files.Pdf("first.pdf");
        var b = files.Pdf("b-forwarded.pdf");
        var named = files.Pdf("--test-mode.pdf");           // a rooted path whose file name looks like an option
        var exe = Paths.Exe("app");
        var port = AppHost.FreePort();
        Process? primary = null;
        try
        {
            primary = AppHost.Visible ? AppHost.Start(exe, [first]) : MinimizedLauncher.Start(exe, [first]);
            await WaitTitleContains(primary, "first.pdf", 30);

            var c1 = AppHost.Start(exe, ["--test-mode", $"--cdp-port={port}", "--instance-scope=x", b]);
            Assert.True(c1.WaitForExit(5000), "client did not exit");
            Assert.Equal(0, c1.ExitCode);
            await WaitTitleContains(primary, "b-forwarded.pdf");

            var c2 = AppHost.Start(exe, ["--test-mode", $"--cdp-port={port}", "--instance-scope=x", named]);
            Assert.True(c2.WaitForExit(5000), "client did not exit");
            Assert.Equal(0, c2.ExitCode);
            await WaitTitleContains(primary, "--test-mode.pdf");

            using var tcp = new System.Net.Sockets.TcpClient();
            await Assert.ThrowsAnyAsync<System.Net.Sockets.SocketException>(async () => await tcp.ConnectAsync("127.0.0.1", port, TestContext.Current.CancellationToken).AsTask());
            Assert.Empty(VersoPdfPipes());
            Assert.DoesNotContain("[TEST]", primary.MainWindowTitle);
            var exeName = Path.GetFullPath(exe);
            var running = Process.GetProcessesByName("VersoPDF").Count(p =>
            {
                try
                {
                    return string.Equals(p.MainModule?.FileName, exeName, StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    return false;
                }
            });
            Assert.Equal(1, running);
        }
        finally
        {
            AppHost.KillTree(primary);
        }
        settings.AssertUnchanged();
    }
}
