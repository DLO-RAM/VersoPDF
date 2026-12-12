using System.Diagnostics;
using System.Runtime.InteropServices;
using Xunit;

namespace VersoPdf.E2E;

// Windows asks every window before a shutdown (WM_QUERYENDSESSION) and ends the session only with WM_ENDSESSION(TRUE);
// WM_ENDSESSION(FALSE) means the shutdown was cancelled (by the user or by another application) and the window stays.
public class ShutdownQueryTests
{
    const uint WmQueryEndSession = 0x0011;
    const uint WmEndSession = 0x0016;
    const uint SmtoAbortIfHung = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    static extern nint SendMessageTimeout(nint hwnd, uint msg, nint wParam, nint lParam, uint flags, uint timeoutMs, out nint result);

    static nint MainWindow(Process process)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(20))
        {
            process.Refresh();
            if (process.MainWindowHandle != 0) return process.MainWindowHandle;
            Thread.Sleep(100);
        }
        throw new TimeoutException("no main window");
    }

    static nint Send(nint hwnd, uint msg, nint wParam)
    {
        var sent = SendMessageTimeout(hwnd, msg, wParam, 0, SmtoAbortIfHung, 10_000, out var result);
        Assert.True(sent != 0, $"message 0x{msg:X4} not delivered (error {Marshal.GetLastPInvokeError()})");
        return result;
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-16
    public async Task E_F5_16_after_a_cancelled_shutdown_save_and_the_close_confirmation_still_write_the_file()
    {
        using var files = new TempFiles();
        var path = files.Pdf("doc.pdf");
        await using var app = await AppHost.LaunchAsync([path]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        var hwnd = MainWindow(app.Process);

        // Nothing unsaved: the window agrees to the shutdown, which is then cancelled.
        Assert.Equal(1, Send(hwnd, WmQueryEndSession, 0));
        Send(hwnd, WmEndSession, 0);
        var state = await app.GetStateAsync();
        Assert.False(app.Process.HasExited, "the application exited after a cancelled shutdown");
        Assert.Equal(1, state.GetProperty("tabs").GetArrayLength());

        // Ctrl+S on a modified tab writes the file and leaves the tab clean.
        await Edit.InkAsync(page);
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        Assert.NotEmpty(Qpdf.Annotations(path, "Ink"));
        Assert.False(Edit.HasPrompt(await app.GetStateAsync(), "saveError"));

        // Closing the window with a new change: Save writes it and the application exits.
        var savedSha = Qpdf.Sha(path);
        await Edit.WaitPageFreeAsync(app, page);
        await Edit.HighlightAsync(page);
        await Edit.WaitDirtyAsync(app, true);
        await app.AnswerNextPromptAsync("Save");
        await app.CommandAsync("closeWindow");
        Assert.True(app.Process.WaitForExit(60_000), "the application did not exit after Save in the close confirmation");
        Assert.NotEqual(savedSha, Qpdf.Sha(path));
    }

    static string AppLog(AppHost app) => string.Concat(Directory.GetFiles(Path.Combine(app.DataRoot, "logs"), "*.log").Select(f =>
    {
        using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new StreamReader(fs).ReadToEnd();
    }));

    static string[] TabStates(System.Text.Json.JsonElement state) =>
        [.. state.GetProperty("tabs").EnumerateArray().Select(t => t.GetProperty("state").GetString()!)];

    // With Windows, the WebView2 browser process may end between the window's yes to the shutdown query and WM_ENDSESSION.
    [Trait("Req", "F20")]
    [Fact(Timeout = 180_000)] // E-F20-13
    public async Task E_F20_13_after_a_yes_to_a_shutdown_query_an_engine_exit_changes_nothing_until_the_shutdown_is_cancelled()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf");
        var b = files.Pdf("b.pdf");
        await using var app = await AppHost.LaunchAsync([a, b]);
        var s0 = await app.WaitForTabAsync("Ready", 2);
        await S9.WaitSettingsAsync(app.DataRoot, j => S9.SessionFiles(j).Length == 2, "session with a and b", timeoutMs: 8_000);
        var hwnd = MainWindow(app.Process);

        // Nothing unsaved: the window agrees to the shutdown (and writes the session); then the engine ends.
        Assert.Equal(1, Send(hwnd, WmQueryEndSession, 0));
        var sessionAtQuery = S9.Settings(app.DataRoot)!["session"]!.ToJsonString();
        using (var browser = Process.GetProcessById(s0.GetProperty("browserPid").GetInt32())) browser.Kill();
        await app.WaitForStateAsync(s => TabStates(s).All(t => t == "Failed"), "both tabs failed with the engine", 30_000);
        await app.CommandAsync("activateTab", new { index = 0 });                 // would rewrite the session 2 s later

        // Longer than a recovery takes (E-CR-04) and than the session write delay.
        await Task.Delay(15_000, TestContext.Current.CancellationToken);
        var held = await app.GetStateAsync();
        var prompts = held.GetProperty("prompts").ToString();
        Assert.True(TabStates(held).All(t => t == "Failed"), $"the engine was recovered during an agreed shutdown: {string.Join(", ", TabStates(held))}; log:\n{AppLog(app)}");
        Assert.All(held.GetProperty("tabs").EnumerateArray(), t => Assert.Equal(0, t.GetProperty("reloads").GetInt32()));
        Assert.False(Edit.HasPrompt(held, "tabsReloaded"), "a box was shown during an agreed shutdown: " + prompts);
        Assert.False(Edit.HasPrompt(held, "error"), "an error box was shown during an agreed shutdown: " + prompts);
        Assert.Equal(sessionAtQuery, S9.Settings(app.DataRoot)!["session"]!.ToJsonString());   // both tabs reopen at the next startup
        Assert.Contains("recovery held back", AppLog(app), StringComparison.Ordinal);

        // The shutdown is cancelled: the engine is recovered and the session catches up (tab a now active).
        Send(hwnd, WmEndSession, 0);
        var recovered = await app.WaitForStateAsync(s => s.GetProperty("tabs").EnumerateArray().All(t => t.GetProperty("state").GetString() == "Ready"
            && t.GetProperty("reloads").GetInt32() >= 1), "engine recovered after the cancelled shutdown", 60_000);
        Assert.False(app.Process.HasExited);
        Assert.Equal(2, recovered.GetProperty("tabs").GetArrayLength());
        await S9.WaitSettingsAsync(app.DataRoot, j => S9.SessionFiles(j).Length == 2 && j!["session"]!["active"]!.GetValue<int>() == 0,
            "session written again after the cancel, tab a active", timeoutMs: 8_000);
    }

    // Installers, close-app utilities and Restart Manager may send the query as a probe, with no WM_ENDSESSION after it.
    [Trait("Req", "F20")]
    [Fact(Timeout = 300_000)] // E-F20-14
    public async Task E_F20_14_a_shutdown_query_never_followed_by_wm_endsession_ends_as_a_cancelled_shutdown_after_the_limit()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf");
        var b = files.Pdf("b.pdf");
        await using var app = await AppHost.LaunchAsync([a, b]);
        var s0 = await app.WaitForTabAsync("Ready", 2);
        await S9.WaitSettingsAsync(app.DataRoot, j => S9.SessionFiles(j).Length == 2, "session with a and b", timeoutMs: 8_000);
        var hwnd = MainWindow(app.Process);

        // The probe: the window agrees, and nothing follows. Then the engine ends.
        var probed = Stopwatch.StartNew();
        Assert.Equal(1, Send(hwnd, WmQueryEndSession, 0));
        using (var browser = Process.GetProcessById(s0.GetProperty("browserPid").GetInt32())) browser.Kill();
        await app.WaitForStateAsync(s => TabStates(s).All(t => t == "Failed"), "both tabs failed with the engine", 30_000);
        await app.CommandAsync("activateTab", new { index = 0 });

        // Well before the limit, the agreement still holds: Windows may still be on its way to WM_ENDSESSION.
        await Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        var held = await app.GetStateAsync();
        Assert.True(TabStates(held).All(t => t == "Failed"), $"the agreement ended too early: {string.Join(", ", TabStates(held))}; log:\n{AppLog(app)}");

        // Without WM_ENDSESSION, the agreement lapses: the engine is recovered and the session catches up (tab a now active).
        var recovered = await app.WaitForStateAsync(s => s.GetProperty("tabs").EnumerateArray().All(t => t.GetProperty("state").GetString() == "Ready"
            && t.GetProperty("reloads").GetInt32() >= 1), "engine recovered after the probe", 200_000);
        Assert.True(probed.Elapsed >= TimeSpan.FromSeconds(60), $"recovered {probed.Elapsed} after the query; log:\n{AppLog(app)}");
        Assert.False(app.Process.HasExited);
        Assert.Equal(2, recovered.GetProperty("tabs").GetArrayLength());
        await S9.WaitSettingsAsync(app.DataRoot, j => S9.SessionFiles(j).Length == 2 && j!["session"]!["active"]!.GetValue<int>() == 0,
            "session written again after the lapse, tab a active", timeoutMs: 8_000);
    }

    // A second query while the window still agrees to the first (a probe, then a real shutdown): the session written then is
    // replaced by the current one, tabs opened since included.
    [Trait("Req", "F20")]
    [Fact(Timeout = 180_000)] // E-F20-15
    public async Task E_F20_15_a_new_shutdown_query_while_still_agreed_writes_the_current_session()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf");
        var b = files.Pdf("b.pdf");
        await using var app = await AppHost.LaunchAsync([a]);
        await app.WaitForTabAsync("Ready");
        await S9.WaitSettingsAsync(app.DataRoot, j => S9.SessionFiles(j).Length == 1, "session with a", timeoutMs: 8_000);
        var hwnd = MainWindow(app.Process);

        Assert.Equal(1, Send(hwnd, WmQueryEndSession, 0));                       // the probe: nothing follows
        await app.AnswerNextPromptAsync(b);
        await app.CommandAsync("open");
        await app.WaitForTabAsync("Ready", 2);
        // Longer than the session write delay: still agreed, the window has not written b yet.
        await Task.Delay(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
        Assert.Single(S9.SessionFiles(S9.Settings(app.DataRoot)));

        Assert.Equal(1, Send(hwnd, WmQueryEndSession, 0));                       // the real shutdown asks again
        // settings.json is written in the background: wait for it.
        await S9.WaitSettingsAsync(app.DataRoot, j => S9.SessionFiles(j).Length == 2, "session with a and b written at the second query", timeoutMs: 8_000);
        var written = S9.SessionFiles(S9.Settings(app.DataRoot));
        Assert.Contains(written, f => string.Equals(Path.GetFileName(f), "b.pdf", StringComparison.OrdinalIgnoreCase));
    }

    // Same, after the engine stopped during the first agreement (its recovery held back): the tabs it failed stay in the session.
    [Trait("Req", "F20")]
    [Fact(Timeout = 180_000)] // E-F20-16
    public async Task E_F20_16_a_new_shutdown_query_keeps_in_the_session_the_tabs_failed_while_their_recovery_is_held_back()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf");
        var b = files.Pdf("b.pdf");
        await using var app = await AppHost.LaunchAsync([a, b]);
        var s0 = await app.WaitForTabAsync("Ready", 2);
        await S9.WaitSettingsAsync(app.DataRoot, j => S9.SessionFiles(j).Length == 2, "session with a and b", timeoutMs: 8_000);
        var hwnd = MainWindow(app.Process);

        Assert.Equal(1, Send(hwnd, WmQueryEndSession, 0));
        using (var browser = Process.GetProcessById(s0.GetProperty("browserPid").GetInt32())) browser.Kill();
        await app.WaitForStateAsync(s => TabStates(s).All(t => t == "Failed"), "both tabs failed with the engine", 30_000);

        Assert.Equal(1, Send(hwnd, WmQueryEndSession, 0));
        // settings.json is written in the background, and not at all when the session did not change: wait long enough for it.
        await Task.Delay(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
        var written = S9.SessionFiles(S9.Settings(app.DataRoot));
        Assert.True(written.Length == 2, $"the session after the second query: [{string.Join(", ", written)}]; log:\n{AppLog(app)}");
    }

    // A probe, then the user closes the window before the agreement lapses: the close writes the current session.
    [Trait("Req", "F20")]
    [Fact(Timeout = 180_000)] // E-F20-17
    public async Task E_F20_17_a_user_close_while_still_agreed_to_a_shutdown_query_writes_the_current_session()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf");
        var b = files.Pdf("b.pdf");
        await using var app = await AppHost.LaunchAsync([a]);
        await app.WaitForTabAsync("Ready");
        await S9.WaitSettingsAsync(app.DataRoot, j => S9.SessionFiles(j).Length == 1, "session with a", timeoutMs: 8_000);
        var hwnd = MainWindow(app.Process);

        Assert.Equal(1, Send(hwnd, WmQueryEndSession, 0));                       // the probe: nothing follows
        await app.AnswerNextPromptAsync(b);
        await app.CommandAsync("open");
        await app.WaitForTabAsync("Ready", 2);
        // Longer than the session write delay: still agreed, the window has not written b yet.
        await Task.Delay(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
        Assert.Single(S9.SessionFiles(S9.Settings(app.DataRoot)));

        await app.AnswerNextPromptAsync("DontSave");                             // nothing is modified: only if asked
        await app.CommandAsync("closeWindow");
        Assert.True(app.Process.WaitForExit(60_000), $"the application did not exit; log:\n{AppLog(app)}");
        var written = S9.SessionFiles(S9.Settings(app.DataRoot));
        Assert.True(written.Length == 2, $"the session after the close: [{string.Join(", ", written)}]; log:\n{AppLog(app)}");
        Assert.Contains(written, f => string.Equals(Path.GetFileName(f), "b.pdf", StringComparison.OrdinalIgnoreCase));
    }

    // Tabs failed with the engine reopen at the next startup even when the engine is given up (third stop in 5 minutes) and
    // the session is written afterwards: their files are fine.
    [Trait("Req", "F20")]
    [Fact(Timeout = 240_000)] // E-F20-18
    public async Task E_F20_18_tabs_failed_with_an_engine_given_up_stay_in_the_session()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf");
        var b = files.Pdf("b.pdf");
        await using var app = await AppHost.LaunchAsync([a, b]);
        var state = await app.WaitForTabAsync("Ready", 2);
        await S9.WaitSettingsAsync(app.DataRoot, j => S9.SessionFiles(j).Length == 2 && j!["session"]!["active"]!.GetValue<int>() == 1,
            "session with a and b, b active", timeoutMs: 8_000);

        for (var stop = 1; stop <= 3; stop++)
        {
            var pid = state.GetProperty("browserPid").GetInt32();
            using (var browser = Process.GetProcessById(pid)) browser.Kill();
            if (stop < 3)
            {
                state = await app.WaitForStateAsync(s => s.GetProperty("browserPid").GetInt32() is var p && p != 0 && p != pid
                    && TabStates(s).All(t => t == "Ready"), $"engine recovered after stop {stop}", 60_000);
            }
        }
        await app.WaitForStateAsync(s => TabStates(s).All(t => t == "Failed"), "both tabs failed with the engine", 30_000);
        var deadline = Stopwatch.StartNew();
        while (!AppLog(app).Contains("giving up", StringComparison.Ordinal) && deadline.Elapsed < TimeSpan.FromSeconds(30))
            await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Contains("giving up", AppLog(app), StringComparison.Ordinal);

        await app.CommandAsync("activateTab", new { index = 0 });                 // rewrites the session 2 s later
        await S9.WaitSettingsAsync(app.DataRoot, j => j!["session"]!["active"]!.GetValue<int>() == 0, "session written again, a active", timeoutMs: 8_000);
        var written = S9.SessionFiles(S9.Settings(app.DataRoot));
        Assert.True(written.Length == 2, $"the session after the engine was given up: [{string.Join(", ", written)}]; log:\n{AppLog(app)}");
    }

    // A probe, then the real shutdown query is refused (a change is unsaved) and the user picks "Shut down anyway" before the
    // agreement lapses: the refused query wrote the current session.
    [Trait("Req", "F20")]
    [Fact(Timeout = 180_000)] // E-F20-19
    public async Task E_F20_19_a_refused_shutdown_query_while_still_agreed_writes_the_current_session()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf");
        var b = files.Pdf("b.pdf");
        await using var app = await AppHost.LaunchAsync([a]);
        await app.WaitForTabAsync("Ready");
        await S9.WaitSettingsAsync(app.DataRoot, j => S9.SessionFiles(j).Length == 1, "session with a", timeoutMs: 8_000);
        var page = await app.GetPageAsync();
        var hwnd = MainWindow(app.Process);

        Assert.Equal(1, Send(hwnd, WmQueryEndSession, 0));                       // the probe: nothing follows
        await Edit.InkAsync(page);                                               // a: a change, unsaved
        await Edit.WaitDirtyAsync(app, true);
        await app.AnswerNextPromptAsync(b);
        await app.CommandAsync("open");
        await app.WaitForTabAsync("Ready", 2);
        // Longer than the session write delay: still agreed, the window has not written b yet.
        await Task.Delay(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
        Assert.Single(S9.SessionFiles(S9.Settings(app.DataRoot)));

        await app.AnswerNextPromptAsync("Cancel");                               // the close confirmation that follows the refusal
        Assert.Equal(0, Send(hwnd, WmQueryEndSession, 0));                       // the real shutdown: refused, a is modified
        Send(hwnd, WmEndSession, 1);                                             // "Shut down anyway"
        Assert.True(app.Process.WaitForExit(60_000), $"the application did not exit; log:\n{AppLog(app)}");
        var written = S9.SessionFiles(S9.Settings(app.DataRoot));
        Assert.True(written.Length == 2, $"the session after the refused query: [{string.Join(", ", written)}]; log:\n{AppLog(app)}");
        Assert.Contains(written, f => string.Equals(Path.GetFileName(f), "b.pdf", StringComparison.OrdinalIgnoreCase));
    }
}
