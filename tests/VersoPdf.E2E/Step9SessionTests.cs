using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace VersoPdf.E2E;

// F20: session and Ctrl+Shift+T (E-F20-01..08). Test-mode contract: see Step9Helpers.cs, plus tabs[i].hasWebView2 (its WebView2 is created).
// Every launch uses the test's own --data-root (the caller owns and deletes it); the real settings are never read.
public class SessionE2ETests
{
    static string[] Make(TempFiles files, params string[] names) => [.. names.Select(n => files.Pdf(n))];

    // A first run that leaves a session behind: opens the files, activates one, closes the window normally.
    static async Task FirstRunAsync(string root, string[] files, int active)
    {
        await using var app = await AppHost.LaunchAsync(files, dataRoot: root);
        await app.WaitForTabAsync("Ready", files.Length);
        await app.CommandAsync("activateTab", new { index = active });
        await app.WaitForStateAsync(s => S9.Active(s) == active, "tab activated");
        await S9.CloseGracefullyAsync(app);
    }

    static void AssertSamePaths(string[] expected, string[] actual) => Assert.Equal(expected, actual, StringComparer.OrdinalIgnoreCase);

    [Trait("Req", "F20")]
    [Fact(Timeout = 180_000)] // E-F20-01
    public async Task E_F20_01_a_launch_without_files_reopens_the_last_session_in_the_same_order_on_the_same_tab()
    {
        var root = S9.NewRoot();
        using var files = new TempFiles();
        try
        {
            var f = Make(files, "a.pdf", "b.pdf", "c.pdf");
            await FirstRunAsync(root, f, 1);
            var saved = S9.Settings(root)!;
            AssertSamePaths(f, S9.SessionFiles(saved));
            Assert.Equal(1, saved["session"]!["active"]!.GetValue<int>());
            var recentBefore = saved["recentFiles"]!.ToJsonString();

            await using var app = await AppHost.LaunchAsync([], dataRoot: root);
            var s = await S9.WaitRestoredAsync(app, 3);                                          // lazy restore (F20): only the active tab loads
            AssertSamePaths(f, S9.TabPaths(s));
            Assert.Equal(1, S9.Active(s));
            Assert.Equal(["Pending", "Ready", "Pending"], Enumerable.Range(0, 3).Select(i => S9.TabState(s, i)).ToArray());
            Assert.Equal(0, s.GetProperty("prompts").GetArrayLength());                        // nothing to report
            Assert.Equal(recentBefore, new JsonArray([.. s.GetProperty("recentFiles").EnumerateArray().Select(p => (JsonNode)JsonValue.Create(p.GetString()!))]).ToJsonString());   // a restoration is not an opening by the user (F15)
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }

    [Trait("Req", "F20")]
    [Fact(Timeout = 180_000)] // E-F20-02
    public async Task E_F20_02_a_file_given_at_startup_opens_after_the_session_and_becomes_active()
    {
        var root = S9.NewRoot();
        using var files = new TempFiles();
        try
        {
            var f = Make(files, "a.pdf", "b.pdf", "c.pdf");
            var d = files.Pdf("d.pdf");
            var e = files.Pdf("e.pdf");
            await FirstRunAsync(root, f, 1);
            var saved = File.ReadAllBytes(Path.Combine(root, "settings.json"));

            await using (var app = await AppHost.LaunchAsync([d], dataRoot: root))
            {
                var s = await S9.WaitRestoredAsync(app, 4);
                AssertSamePaths([.. f, d], S9.TabPaths(s));
                Assert.Equal(3, S9.Active(s));
                Assert.Equal("Ready", S9.TabState(s, 3));                                        // the startup file is loaded and active, the session tabs wait
                Assert.Equal(["Pending", "Pending", "Pending"], Enumerable.Range(0, 3).Select(i => S9.TabState(s, i)).ToArray());
                await S9.CloseGracefullyAsync(app);
            }

            File.WriteAllBytes(Path.Combine(root, "settings.json"), saved);                      // back to a session of a, b, c
            await using (var app = await AppHost.LaunchAsync([f[1]], dataRoot: root))            // b: already in the session
            {
                var s = await S9.WaitRestoredAsync(app, 3);
                AssertSamePaths(f, S9.TabPaths(s));                                              // no duplicate
                Assert.Equal(1, S9.Active(s));
                Assert.Equal("Ready", S9.TabState(s, 1));                                        // the pending tab of the same file was activated, hence loaded
                await S9.CloseGracefullyAsync(app);
            }

            File.WriteAllBytes(Path.Combine(root, "settings.json"), saved);
            await using (var app = await AppHost.LaunchAsync([d, e], dataRoot: root))            // one process, two files
            {
                var s = await S9.WaitRestoredAsync(app, 5);
                AssertSamePaths([.. f, d, e], S9.TabPaths(s));
                Assert.Equal(4, S9.Active(s));                                                   // the last one is active
            }
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }

    [Trait("Req", "F20")]
    [Fact(Timeout = 180_000)] // E-F20-03 (lazy restore): a missing file costs nothing at startup and is reported when its tab is activated
    public async Task E_F20_03_a_missing_file_is_reported_when_its_tab_is_activated_and_the_tab_leaves_the_session()
    {
        var root = S9.NewRoot();
        using var files = new TempFiles();
        try
        {
            var f = Make(files, "a.pdf", "b.pdf", "c.pdf");
            await FirstRunAsync(root, f, 0);
            File.Delete(f[1]);

            await using var app = await AppHost.LaunchAsync([], dataRoot: root);
            var s = await S9.WaitRestoredAsync(app, 3);
            Assert.Equal(["Ready", "Pending", "Pending"], Enumerable.Range(0, 3).Select(i => S9.TabState(s, i)).ToArray());
            Assert.Equal(0, s.GetProperty("prompts").GetArrayLength());                          // nothing is read, so nothing is reported yet
            await app.CommandAsync("activateTab", new { index = 1 });                            // b.pdf: the opening error of the existing message, the tab goes away
            s = await app.WaitForStateAsync(x => S9.Prompts(x, "error") == 1 && S9.TabCount(x) == 2, "the opening error is shown and the tab removed");
            Assert.Contains("b.pdf", S9.LastPrompt(s, "error").GetProperty("text").GetString(), StringComparison.Ordinal);
            Assert.Equal(0, S9.Prompts(s, "sessionMissing"));                                    // that box no longer exists
            AssertSamePaths([f[0], f[2]], S9.TabPaths(s));
            await S9.WaitSettingsAsync(root, j => S9.SessionFiles(j).Length == 2, "session rewritten without b.pdf", timeoutMs: 8_000);
            AssertSamePaths([f[0], f[2]], S9.SessionFiles(S9.Settings(root)));
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }

    [Trait("Req", "F20")]
    [Fact(Timeout = 180_000)] // E-F20-20: the file of a session tab that is gone is told as one of the last session, with its folder, and its tab closed
    public async Task E_F20_20_a_missing_file_of_the_session_is_told_as_one_of_the_last_session()
    {
        var root = S9.NewRoot();
        using var files = new TempFiles();
        try
        {
            var f = Make(files, "a.pdf", "b.pdf");
            await FirstRunAsync(root, f, 1);
            File.Delete(f[1]);

            await using var app = await AppHost.LaunchAsync([], dataRoot: root);
            var s = await app.WaitForStateAsync(x => S9.Prompts(x, "error") == 1 && S9.TabCount(x) == 1, "the opening error is shown and the tab removed");
            var text = S9.LastPrompt(s, "error").GetProperty("text").GetString()!;
            Assert.StartsWith("A document from your last session can't be found\n\n", text, StringComparison.Ordinal);
            Assert.Contains("\"b.pdf\" is no longer in \"" + Path.GetDirectoryName(f[1]) + "\"", text, StringComparison.Ordinal);
            Assert.Contains("Its tab was closed.", text, StringComparison.Ordinal);
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }

    [Trait("Req", "F20")]
    [Fact(Timeout = 180_000)] // F20: the startup file is shown before any session file is read; an unreachable path costs nothing until its tab is activated
    public async Task E_F20_09_an_unreachable_session_path_never_delays_the_startup_file_and_survives_closing()
    {
        var root = S9.NewRoot();
        using var files = new TempFiles();
        try
        {
            var a = files.Pdf("a.pdf");
            var d = files.Pdf("d.pdf");
            const string Unreachable = @"\\192.0.2.1\share\slow.pdf";                           // TEST-NET-1: never answers
            S9.WriteSettings(root, new JsonObject
            {
                ["session"] = new JsonObject { ["files"] = new JsonArray(a, Unreachable), ["active"] = 0 },
            });
            await using var app = await AppHost.LaunchAsync([d], dataRoot: root);
            var s = await S9.WaitRestoredAsync(app, 3, timeoutMs: 15_000);                       // far less than any network timeout
            Assert.Equal(["Pending", "Pending", "Ready"], Enumerable.Range(0, 3).Select(i => S9.TabState(s, i)).ToArray());
            Assert.Equal(2, S9.Active(s));
            Assert.Equal(0, s.GetProperty("prompts").GetArrayLength());
            await S9.CloseGracefullyAsync(app);                                                  // closing with pending tabs keeps their paths
            var kept = S9.SessionFiles(S9.Settings(root));
            Assert.Equal(3, kept.Length);
            Assert.Equal(Unreachable, kept[1], ignoreCase: true);
            AssertSamePaths([a, d], [kept[0], kept[2]]);
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }

    [Trait("Req", "F20")]
    [Fact(Timeout = 180_000)] // F20: a pending tab loads when it is activated
    public async Task E_F20_10_activating_a_pending_tab_loads_it()
    {
        var root = S9.NewRoot();
        using var files = new TempFiles();
        try
        {
            var f = Make(files, "a.pdf", "b.pdf", "c.pdf");
            await FirstRunAsync(root, f, 0);
            await using var app = await AppHost.LaunchAsync([], dataRoot: root);
            var s = await S9.WaitRestoredAsync(app, 3);
            Assert.False(S9.Tab(s, 2).GetProperty("hasWebView2").GetBoolean());                  // no WebView2 for a pending tab
            await app.CommandAsync("activateTab", new { index = 2 });
            s = await app.WaitForStateAsync(x => S9.Active(x) == 2 && S9.TabState(x, 2) == "Ready", "c loaded on activation");
            Assert.True(S9.Tab(s, 2).GetProperty("hasWebView2").GetBoolean());                   // a loaded tab has one
            Assert.Equal("Pending", S9.TabState(s, 1));                                          // the others stay unloaded
            Assert.True(S9.NumPages(s, 2) >= 1);
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }

    [Trait("Req", "F20")]
    [Fact(Timeout = 180_000)] // E-F20-04
    public async Task E_F20_04_the_restored_tab_is_on_the_last_page_read()
    {
        var root = S9.NewRoot();
        using var files = new TempFiles();
        try
        {
            var three = files.Pdf("three-pages.pdf", "three-pages.pdf");
            await using (var app = await AppHost.LaunchAsync([three], dataRoot: root))
            {
                await app.WaitForTabAsync("Ready");
                var page = await app.GetPageAsync();
                await AppHost.WaitFirstCanvasAsync(page);
                await page.EvaluateAsync("PDFViewerApplication.page = 3");
                await page.WaitForTimeoutAsync(500);
                await S9.CloseGracefullyAsync(app);
            }
            await using var again = await AppHost.LaunchAsync([], dataRoot: root);
            await again.WaitForTabAsync("Ready");
            var p2 = await again.GetPageAsync();
            await AppHost.WaitFirstCanvasAsync(p2);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var current = 0;
            while (sw.Elapsed < TimeSpan.FromSeconds(10) && current != 3)
            {
                current = await p2.EvaluateAsync<int>("PDFViewerApplication.pdfViewer.currentPageNumber");
                if (current != 3) await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.Equal(3, current);
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }

    [Trait("Req", "F20")]
    [Fact(Timeout = 180_000)] // E-F20-05
    public async Task E_F20_05_the_session_is_written_as_tabs_change_so_that_a_killed_process_leaves_it_behind()
    {
        var root = S9.NewRoot();
        using var files = new TempFiles();
        try
        {
            var a = files.Pdf("a.pdf");
            var b = files.Pdf("b.pdf");
            await using var app = await AppHost.LaunchAsync([a], dataRoot: root);
            await app.WaitForTabAsync("Ready");
            await app.AnswerNextPromptAsync(b);
            await app.CommandAsync("open");
            await app.WaitForTabAsync("Ready", 2);
            await S9.WaitSettingsAsync(root, j => S9.SessionFiles(j).Length == 2, "session with a and b written by the timer", timeoutMs: 8_000);
            AppHost.KillTree(app.Process);
            AssertSamePaths([a, b], S9.SessionFiles(S9.Settings(root)));
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }

    [Trait("Req", "F20")]
    [Fact(Timeout = 180_000)] // E-F20-06
    public async Task E_F20_06_the_option_in_the_tools_menu_turns_restoration_off_and_erases_the_session()
    {
        var root = S9.NewRoot();
        using var files = new TempFiles();
        try
        {
            var f = Make(files, "a.pdf", "b.pdf");
            await using (var app = await AppHost.LaunchAsync(f, dataRoot: root))
            {
                var s = await app.WaitForTabAsync("Ready", 2);
                Assert.True(s.GetProperty("restoreSession").GetBoolean());                       // on by default
                var first = s.GetProperty("toolsMenu")[0];
                Assert.Equal("restoreSession", first.GetProperty("id").GetString());
                Assert.True(first.GetProperty("checked").GetBoolean());
                await app.CommandAsync("toolsMenu", new { id = "restoreSession" });              // untick
                await app.WaitForStateAsync(x => !x.GetProperty("restoreSession").GetBoolean(), "restoreSession off");
                await S9.WaitSettingsAsync(root, j => j != null && j["restoreSession"]?.GetValue<bool>() == false && !j.ContainsKey("session"), "restoreSession false, no session");
                await S9.CloseGracefullyAsync(app);
                Assert.False(S9.Settings(root)!.ContainsKey("session"));                         // not written again at close
            }
            await using (var off = await AppHost.LaunchAsync([], dataRoot: root))
            {
                await off.WaitForStateAsync(_ => true, "settle");
                await Task.Delay(1500, TestContext.Current.CancellationToken);
                Assert.Equal(0, S9.TabCount(await off.GetStateAsync()));                         // nothing reopened
                await off.AnswerNextPromptAsync(files.Pdf("g.pdf"));
                await off.CommandAsync("open");
                await off.WaitForTabAsync("Ready");
                await off.CommandAsync("toolsMenu", new { id = "restoreSession" });              // tick again
                await off.WaitForStateAsync(x => x.GetProperty("restoreSession").GetBoolean(), "restoreSession on");
                await S9.WaitSettingsAsync(root, j => S9.SessionFiles(j).Length == 1, "session written again", timeoutMs: 8_000);
            }
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }

    [Trait("Req", "F20")]
    [Fact(Timeout = 180_000)] // E-F20-07
    public async Task E_F20_07_a_second_launch_during_the_restoration_opens_after_the_session_and_the_first_file()
    {
        var root = S9.NewRoot();
        using var files = new TempFiles();
        try
        {
            var f = Make(files, "s1.pdf", "s2.pdf", "s3.pdf", "s4.pdf", "s5.pdf");
            var x = files.Pdf("x.pdf");
            var y = files.Pdf("y.pdf");
            await FirstRunAsync(root, f, 0);

            await using var app = await AppHost.LaunchAsync([x], dataRoot: root);
            var client = app.StartClient(y);                                                     // right away, while the session reopens
            Assert.True(client.WaitForExit(30_000), "the second process did not exit");
            var s = await S9.WaitRestoredAsync(app, 7);        // the restoration is lazy and instant: the second launch can hardly overlap it, but it is sent at once
            AssertSamePaths([.. f, x, y], S9.TabPaths(s));
            Assert.Equal(6, S9.Active(s));                                                       // the last one to arrive is active
            Assert.Equal(1, s.GetProperty("windowCount").GetInt32());
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }

    [Trait("Req", "F20")]
    [Fact(Timeout = 180_000)] // E-F20-08
    public async Task E_F20_08_ctrl_shift_t_reopens_the_last_closed_tab_with_a_bounded_stack_in_memory_only()
    {
        var root = S9.NewRoot();
        using var files = new TempFiles();
        try
        {
            var f = Make(files, "a.pdf", "b.pdf", "c.pdf");
            await using var app = await AppHost.LaunchAsync(f, dataRoot: root, prepareDataRoot: r => S9.WriteSettings(r, new JsonObject { ["restoreSession"] = false }));
            await app.WaitForTabAsync("Ready", 3);
            await app.CommandAsync("closeTab", new { index = 1 });                               // b
            await app.WaitForStateAsync(x => S9.TabCount(x) == 2, "b closed");
            await app.CommandAsync("closeTab", new { index = 1 });                               // c
            var s = await app.WaitForStateAsync(x => S9.TabCount(x) == 1, "c closed");
            AssertSamePaths([f[2], f[1]], [.. s.GetProperty("closedTabs").EnumerateArray().Select(p => p.GetString()!)]);   // most recent first

            await app.CommandAsync("reopenClosedTab");                                           // what Ctrl+Shift+T triggers (the real key: next test, opt-in)
            s = await app.WaitForTabAsync("Ready", 2);
            AssertSamePaths([f[0], f[2]], S9.TabPaths(s));
            Assert.Equal(1, S9.Active(s));                                                       // opened last, and active
            await app.CommandAsync("reopenClosedTab");
            s = await app.WaitForTabAsync("Ready", 3);
            AssertSamePaths(f.Take(1).Append(f[2]).Append(f[1]).ToArray(), S9.TabPaths(s));
            Assert.Equal(2, S9.Active(s));

            await app.CommandAsync("reopenClosedTab");                                           // empty stack: nothing
            await Task.Delay(500, TestContext.Current.CancellationToken);
            Assert.Equal(3, S9.TabCount(await app.GetStateAsync()));
            Assert.Null(S9.Settings(root)?["closedTabs"]);                                       // memory of the session only: never written

            // a file deleted before the reopening: the usual opening message, and the entry is consumed
            await app.CommandAsync("closeTab", new { index = 2 });
            await app.WaitForStateAsync(x => S9.TabCount(x) == 2, "b closed again");
            File.Delete(f[1]);
            var prompts = (await app.GetStateAsync()).GetProperty("prompts").GetArrayLength();
            await app.CommandAsync("reopenClosedTab");
            s = await app.WaitForStateAsync(x => x.GetProperty("prompts").GetArrayLength() > prompts, "an opening error is shown");
            Assert.Equal(2, S9.TabCount(s));
            Assert.DoesNotContain(s.GetProperty("closedTabs").EnumerateArray(), c => string.Equals(c.GetString(), f[1], StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }

    [Trait("Req", "F20")]
    [Fact(Timeout = 120_000, DisableParallelization = true)] // E-F20-08 with the real key: needs the foreground (CDP keys never reach the host accelerators), so only with VERSOPDF_E2E_VISIBLE=1
    public async Task E_F20_08_real_keyboard_ctrl_shift_t()
    {
        if (!AppHost.Visible) Assert.Skip("set VERSOPDF_E2E_VISIBLE=1: real keys need a foreground window");
        var root = S9.NewRoot();
        using var files = new TempFiles();
        try
        {
            var f = Make(files, "a.pdf", "b.pdf");
            await using var app = await AppHost.LaunchAsync(f, dataRoot: root, prepareDataRoot: r => S9.WriteSettings(r, new JsonObject { ["restoreSession"] = false }));
            await app.WaitForTabAsync("Ready", 2);
            await app.CommandAsync("closeTab", new { index = 1 });
            await app.WaitForStateAsync(x => S9.TabCount(x) == 1, "b closed");
            if (!NativeInput.Focus(app.Process)) Assert.Skip("cannot take the foreground");
            if (!NativeInput.Key(app.Process, 0x54, ctrl: true, shift: true)) Assert.Skip("app window lost the foreground; stopped sending keys");   // Ctrl+Shift+T
            var s = await app.WaitForTabAsync("Ready", 2);
            AssertSamePaths(f, S9.TabPaths(s));
            Assert.Equal(1, S9.Active(s));
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }

    [Trait("Req", "F20")]
    [Fact(Timeout = 240_000)] // E-F20-08: 25 closures keep 20 entries
    public async Task E_F20_08_the_closed_tabs_stack_keeps_twenty_entries()
    {
        var root = S9.NewRoot();
        using var files = new TempFiles();
        try
        {
            var f = Make(files, [.. Enumerable.Range(1, 26).Select(i => $"t{i:00}.pdf")]);
            await using var app = await AppHost.LaunchAsync([f[0]], dataRoot: root, prepareDataRoot: r => S9.WriteSettings(r, new JsonObject { ["restoreSession"] = false }));
            await app.WaitForTabAsync("Ready");
            for (var i = 1; i < f.Length; i++)
            {
                await app.AnswerNextPromptAsync(f[i]);
                await app.CommandAsync("open");
                await app.WaitForStateAsync(s => S9.TabCount(s) == 2, "second tab open");
                await app.CommandAsync("closeTab", new { index = 1 });
                await app.WaitForStateAsync(s => S9.TabCount(s) == 1, "second tab closed");
            }
            var closed = (await app.GetStateAsync()).GetProperty("closedTabs").EnumerateArray().Select(p => p.GetString()!).ToArray();
            Assert.Equal(20, closed.Length);
            AssertSamePaths([.. f.Skip(6).Reverse()], closed);                                   // t26 .. t07: the five oldest are gone
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }
}
