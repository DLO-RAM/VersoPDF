using System.Diagnostics;
using System.Text.Json;
using Microsoft.Playwright;
using Xunit;

namespace VersoPdf.E2E;

// Crash isolation (a renderer crash only takes down its tab) and F9 (window placement), observed through getState and settings.json.
// State contract: tabs[i].reloads; window.placement {x,y,width,height,maximized,dpi,monitor}; window.actual {x,y,width,height,minimized}; settingsPath.
public class CrashTests
{
    static JsonElement Tab(JsonElement state, int i) => state.GetProperty("tabs")[i];

    static async Task<AppHost> LaunchTabsAsync(TempFiles files, int count)
    {
        var app = await AppHost.LaunchAsync([files.Pdf("t0.pdf")]);
        try
        {
            await app.WaitForTabAsync("Ready");
            for (var i = 1; i < count; i++)
            {
                Assert.True(app.StartClient(files.Pdf($"t{i}.pdf")).WaitForExit(10_000));
                await app.WaitForTabAsync("Ready", i + 1);
            }
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    static async Task CrashAsync(AppHost app, string origin)
    {
        var page = await app.GetPageByOriginAsync(origin);
        var cdp = await page.Context.NewCDPSessionAsync(page).WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            await cdp.SendAsync("Page.crash").WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception e) when (e is PlaywrightException or TimeoutException) { /* expected: the target dies, the answer never comes */ }
    }

    [Trait("Req", "F2")]
    [Fact(Timeout = 120_000)] // E-CR-03: one renderer process per tab: B crashes alone, then A does: no two of the three share one
    public async Task E_CR_03_three_tabs_crash_one_without_the_others()
    {
        using var files = new TempFiles();
        await using var app = await LaunchTabsAsync(files, 3);
        var s = await app.GetStateAsync();
        var origins = Enumerable.Range(0, 3).Select(i => Tab(s, i).GetProperty("origin").GetString()!).ToArray();
        Assert.Equal(3, origins.Distinct().Count());
        for (var i = 0; i < 3; i++)
        {
            var page = await app.GetPageByOriginAsync(origins[i]);
            await page.EvaluateAsync("n => { window.__marker = n; }", i + 1).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }

        async Task<int> MarkerAsync(int tab)
        {
            var page = await app.GetPageByOriginAsync(origins[tab]);
            return await page.EvaluateAsync<int>("window.__marker ?? 0").WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }

        async Task<JsonElement> CrashAndReloadAsync(int tab)
        {
            await CrashAsync(app, origins[tab]);
            var after = await app.WaitForStateAsync(x => Tab(x, tab).GetProperty("reloads").GetInt32() >= 1 && Tab(x, tab).GetProperty("state").GetString() == "Ready",
                $"tab {tab} reloaded");
            await app.ReconnectAsync();
            return after;
        }

        var afterB = await CrashAndReloadAsync(1);
        Assert.Equal(0, Tab(afterB, 0).GetProperty("reloads").GetInt32());
        Assert.Equal(0, Tab(afterB, 2).GetProperty("reloads").GetInt32());
        Assert.Equal(1, await MarkerAsync(0));
        Assert.Equal(0, await MarkerAsync(1));                                   // B is a new page: it did crash
        Assert.Equal(3, await MarkerAsync(2));

        var afterA = await CrashAndReloadAsync(0);
        Assert.Equal(0, Tab(afterA, 2).GetProperty("reloads").GetInt32());
        Assert.Equal(0, await MarkerAsync(0));
        Assert.Equal(3, await MarkerAsync(2));
        Assert.False(app.Process.HasExited);
    }

    [Trait("Req", "F2")]
    [Fact(Timeout = 120_000)] // E-CR-01: Page.crash in tab B reloads B only; A keeps its renderer and its page state
    public async Task E_CR_01_renderer_crash_in_one_tab_only_affects_that_tab()
    {
        using var files = new TempFiles();
        await using var app = await LaunchTabsAsync(files, 2);
        var before = await app.GetStateAsync();
        var pageA = await app.GetPageByOriginAsync(Tab(before, 0).GetProperty("origin").GetString()!);
        await pageA.EvaluateAsync("window.__marker = 42").WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var originB = Tab(before, 1).GetProperty("origin").GetString()!;

        await CrashAsync(app, originB);

        var after = await app.WaitForStateAsync(s => Tab(s, 1).GetProperty("reloads").GetInt32() >= 1 && Tab(s, 1).GetProperty("state").GetString() == "Ready", "tab B reloaded");
        Assert.Equal(0, Tab(after, 0).GetProperty("reloads").GetInt32());
        Assert.Equal("Ready", Tab(after, 0).GetProperty("state").GetString());
        Assert.False(app.Process.HasExited);
        await app.ReconnectAsync();
        var a = await app.GetPageByOriginAsync(Tab(before, 0).GetProperty("origin").GetString()!);
        Assert.Equal(42, await a.EvaluateAsync<int>("window.__marker").WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Trait("Req", "F2")]
    [Fact(Timeout = 120_000)] // E-CR-02: second crash within 60 s -> error panel (tab Failed), no reload loop
    public async Task E_CR_02_two_crashes_within_a_minute_stop_the_automatic_reload()
    {
        using var files = new TempFiles();
        await using var app = await LaunchTabsAsync(files, 2);
        var originB = Tab(await app.GetStateAsync(), 1).GetProperty("origin").GetString()!;
        await CrashAsync(app, originB);
        await app.WaitForStateAsync(s => Tab(s, 1).GetProperty("reloads").GetInt32() == 1 && Tab(s, 1).GetProperty("state").GetString() == "Ready", "first reload");
        await app.ReconnectAsync();
        await CrashAsync(app, originB);
        await app.WaitForStateAsync(s => Tab(s, 1).GetProperty("state").GetString() == "Failed", "tab B failed");
        await Task.Delay(3000, TestContext.Current.CancellationToken);
        var s2 = await app.GetStateAsync();
        Assert.Equal("Failed", Tab(s2, 1).GetProperty("state").GetString());
        Assert.Equal(1, Tab(s2, 1).GetProperty("reloads").GetInt32());
        Assert.Equal("Ready", Tab(s2, 0).GetProperty("state").GetString());
        Assert.False(app.Process.HasExited);
    }

    [Trait("Req", "F2")]
    [Fact(Timeout = 180_000)] // E-F2-04: after the browser process dies, the tab whose changes are lost is named in tabsReloaded
    public async Task E_F2_04_a_browser_crash_names_the_tab_whose_changes_were_lost()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("lost-edits.pdf")]);
        var s0 = await app.WaitForTabAsync("Ready");
        await Edit.FreeTextAsync(await app.GetPageAsync(), "will be lost");
        await Edit.WaitDirtyAsync(app, true);
        var oldBrowser = s0.GetProperty("browserPid").GetInt32();
        using (var browser = Process.GetProcessById(oldBrowser)) browser.Kill();   // a browser crash: the browser dies first

        await app.WaitForStateAsync(x => x.GetProperty("browserPid").GetInt32() != oldBrowser
            && x.GetProperty("tabs")[0].GetProperty("state").GetString() == "Ready", "environment recreated", 60_000);
        var s = await app.WaitForStateAsync(x => x.GetProperty("prompts").EnumerateArray().Any(p => p.GetProperty("kind").GetString() == "tabsReloaded"),
            "tabsReloaded prompt", 10_000);
        var prompt = s.GetProperty("prompts").EnumerateArray().First(p => p.GetProperty("kind").GetString() == "tabsReloaded");
        Assert.Contains("lost-edits.pdf", prompt.GetProperty("text").GetString());
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-CR-07: unsaved page changes (F21) lost with a renderer that crashed twice: the tab is no longer modified and closes without asking
    public async Task E_CR_07_page_changes_lost_in_a_second_renderer_crash_leave_the_tab_unmodified()
    {
        await using var env = await PagesEnv.OpenAsync();
        var app = env.App;
        var origin = Tab(await app.GetStateAsync(), 0).GetProperty("origin").GetString()!;
        var window = Stopwatch.StartNew();
        await CrashAsync(app, origin);
        await app.WaitForStateAsync(s => Tab(s, 0).GetProperty("reloads").GetInt32() == 1 && Tab(s, 0).GetProperty("state").GetString() == "Ready", "first reload");
        await app.ReconnectAsync();
        var panel = await Panel.OfAsync(app, 0);
        await S9.WaitPolicyAppliedAsync(app);
        await panel.DeletePageAsync(3);
        await app.WaitForStateAsync(s => Tab(s, 0).GetProperty("pagesAltered").GetBoolean() && Tab(s, 0).GetProperty("dirty").GetBoolean(), "unsaved page change");
        Assert.True(window.Elapsed < TimeSpan.FromSeconds(45), $"setup took {window.Elapsed}: the second crash must come within the 60 s crash window");

        await CrashAsync(app, origin);

        var failed = await app.WaitForStateAsync(s => Tab(s, 0).GetProperty("state").GetString() == "Failed", "error panel");
        Assert.False(Tab(failed, 0).GetProperty("dirty").GetBoolean(), "the tab still counts as modified after its changes were lost");
        await app.CommandAsync("closeTab", new { index = 0 });
        var closed = await app.WaitForStateAsync(s => s.GetProperty("tabs").GetArrayLength() == 0
            || s.GetProperty("prompts").EnumerateArray().Any(p => p.GetProperty("kind").GetString() == "confirmClose"), "tab closed or close confirmation");
        Assert.DoesNotContain(closed.GetProperty("prompts").EnumerateArray(), p => p.GetProperty("kind").GetString() == "confirmClose");
        Assert.Equal(0, closed.GetProperty("tabs").GetArrayLength());
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 180_000)] // E-CR-08: an unsaved insertion survives a renderer crash (working copy): the crash banner does not say changes were lost
    public async Task E_CR_08_a_renderer_crash_with_only_an_unsaved_insertion_does_not_report_lost_changes()
    {
        await using var env = await PagesEnv.OpenAsync();
        var app = env.App;
        await S9.WaitToolsAsync(app, "full", "none");
        await app.AnswerNextPromptAsync(env.Files.Pdf("other-copy.pdf", "pages-other.pdf"));
        await env.Page.EvaluateAsync("PDFViewerApplication.page = 2");
        await env.Page.Locator("#viewsManagerAddFileButton").ClickAsync(new() { Force = true, Timeout = 10_000 });
        var inserted = await app.WaitForStateAsync(s => S9.NumPages(s) == 7 && Tab(s, 0).GetProperty("workingCopy").GetBoolean()
            && Tab(s, 0).GetProperty("state").GetString() == "Ready", "7 pages, working copy");
        Assert.True(Tab(inserted, 0).GetProperty("dirty").GetBoolean());
        Assert.False(Tab(inserted, 0).GetProperty("pagesAltered").GetBoolean());
        var reloads = Tab(inserted, 0).GetProperty("reloads").GetInt32();

        await CrashAsync(app, Tab(inserted, 0).GetProperty("origin").GetString()!);

        var after = await app.WaitForStateAsync(s => Tab(s, 0).GetProperty("reloads").GetInt32() > reloads
            && Tab(s, 0).GetProperty("state").GetString() == "Ready" && S9.NumPages(s) == 7, "reloaded from the working copy");
        Assert.Equal("crashReloaded", Tab(after, 0).GetProperty("banner").GetString());
        var text = Tab(after, 0).GetProperty("bannerText").GetString()!;
        Assert.Contains("reloaded", text, StringComparison.Ordinal);
        Assert.DoesNotContain("lost", text, StringComparison.OrdinalIgnoreCase);
        Assert.True(Tab(after, 0).GetProperty("workingCopy").GetBoolean());
        Assert.True(Tab(after, 0).GetProperty("dirty").GetBoolean());
        Assert.False(Tab(after, 0).GetProperty("changesLost").GetBoolean());
    }
}

public class WindowPlacementE2ETests
{
    // Monitor bounds as Windows reports them (the test never moves a real window onto them).
    static NativeInput.RECT PrimaryMonitor() => NativeInput.Monitors().First(m => m.Left <= 0 && m.Top <= 0 && m.Right > 0 && m.Bottom > 0);

    static JsonElement Placement(JsonElement s) => s.GetProperty("window").GetProperty("placement");
    static (int X, int Y, int W, int H) Rect(JsonElement p) => (p.GetProperty("x").GetInt32(), p.GetProperty("y").GetInt32(), p.GetProperty("width").GetInt32(), p.GetProperty("height").GetInt32());

    // title bar band (32 px, >= 120 px) inside some monitor
    static void AssertTitleBarOnAScreen((int X, int Y, int W, int H) r)
    {
        var need = Math.Min(120, r.W);
        Assert.Contains(NativeInput.Monitors(), m =>
            Math.Min(r.X + r.W, m.Right) - Math.Max(r.X, m.Left) >= need && Math.Min(r.Y + 32, m.Bottom) - Math.Max(r.Y, m.Top) >= 32);
    }

    static string NewDataRoot() => Path.Combine(Path.GetTempPath(), "versopdf-e2e-settings-" + Guid.NewGuid().ToString("N"));

    static JsonElement ReadSettings(string root)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "settings.json")));
        return doc.RootElement.Clone();
    }

    [Trait("Req", "F9")]
    [Fact(Timeout = 120_000)] // E-F9-01: position and size survive a restart (same PC); settings live in the local data root
    public async Task E_F9_01_placement_is_saved_at_close_and_restored_at_start()
    {
        var root = NewDataRoot();
        using var files = new TempFiles();
        try
        {
            var m = PrimaryMonitor();
            if (m.Right - m.Left < 900 || m.Bottom - m.Top < 700) Assert.Skip("primary monitor too small");
            var (x, y, w, h) = (m.Left + 60, m.Top + 50, 700, 500);
            await using (var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")], dataRoot: root))
            {
                var s0 = await app.WaitForTabAsync("Ready");
                Assert.Equal(Path.Combine(root, "settings.json"), s0.GetProperty("settingsPath").GetString(), ignoreCase: true);
                await app.CommandAsync("setPlacement", new { x, y, width = w, height = h, maximized = false });
                await app.WaitForStateAsync(s => Rect(Placement(s)) == (x, y, w, h), "placement applied");
                await app.CommandAsync("closeWindow");
                Assert.True(app.Process.WaitForExit(15_000), "application did not exit after closeWindow");
            }
            var win = ReadSettings(root).GetProperty("window");
            Assert.Equal((x, y, w, h), (win.GetProperty("x").GetInt32(), win.GetProperty("y").GetInt32(), win.GetProperty("width").GetInt32(), win.GetProperty("height").GetInt32()));
            Assert.False(win.GetProperty("maximized").GetBoolean());

            await using var again = await AppHost.LaunchAsync([files.Pdf("b.pdf")], dataRoot: root, prepareDataRoot: r =>
        {
            // F20 restores the session of the first launch (a pending tab); this test is about the window placement only
            var path = Path.Combine(r, "settings.json");
            var settings = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            settings["restoreSession"] = false;
            File.WriteAllText(path, settings.ToJsonString());
        });
            var s = await again.WaitForTabAsync("Ready");
            Assert.Equal((x, y, w, h), Rect(Placement(s)));
        }
        finally
        {
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException) { }
        }
    }

    [Trait("Req", "F9")]
    [Theory(Timeout = 120_000)] // E-F9-02: a saved position that is off every screen is brought back (checked on the app's believed placement, not on a real window)
    [InlineData(50000, 50000)]
    [InlineData(-32000, -32000)]
    [InlineData(-8000, 100)]
    [InlineData(100, -400)]
    public async Task E_F9_02_off_screen_saved_position_is_brought_back_on_a_screen(int x, int y)
    {
        var root = NewDataRoot();
        using var files = new TempFiles();
        try
        {
            await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")], dataRoot: root, prepareDataRoot: dir =>
                File.WriteAllText(Path.Combine(dir, "settings.json"),
                    $"{{\"window\":{{\"x\":{x},\"y\":{y},\"width\":900,\"height\":600,\"dpi\":96,\"maximized\":false}}}}"));
            var s = await app.WaitForTabAsync("Ready");
            AssertTitleBarOnAScreen(Rect(Placement(s)));
        }
        finally
        {
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException) { }
        }
    }

    [Trait("Req", "F9")]
    [Theory(Timeout = 120_000)] // E-F9-02 / U-WP-08: unusable settings give the default placement on the primary screen
    [InlineData(null)]
    [InlineData("{broken")]
    [InlineData("{\"window\":{\"x\":1,\"y\":1,\"width\":0,\"height\":0,\"dpi\":96,\"maximized\":false}}")]
    public async Task E_F9_02_missing_or_unusable_settings_give_a_default_placement_on_the_primary_screen(string? content)
    {
        var root = NewDataRoot();
        using var files = new TempFiles();
        try
        {
            await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")], dataRoot: root, prepareDataRoot: dir =>
            {
                if (content != null) File.WriteAllText(Path.Combine(dir, "settings.json"), content);
            });
            var s = await app.WaitForTabAsync("Ready");
            var r = Rect(Placement(s));
            var m = PrimaryMonitor();
            Assert.True(r.X >= m.Left && r.Y >= m.Top && r.X + r.W <= m.Right && r.Y + r.H <= m.Bottom, $"{r} not inside primary monitor");
            Assert.False(Placement(s).GetProperty("maximized").GetBoolean());
        }
        finally
        {
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException) { }
        }
    }

    [Trait("Req", "F9")]
    [Fact(Timeout = 120_000)] // E-F9-03: a window minimized at close is never saved as minimized or with minimized coordinates
    public async Task E_F9_03_minimized_state_is_never_persisted()
    {
        var root = NewDataRoot();
        using var files = new TempFiles();
        try
        {
            var m = PrimaryMonitor();
            var (x, y, w, h) = (m.Left + 80, m.Top + 70, 650, 450);
            await using (var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")], dataRoot: root))
            {
                await app.WaitForTabAsync("Ready");
                await app.CommandAsync("setPlacement", new { x, y, width = w, height = h, maximized = false });
                await app.WaitForStateAsync(s => Rect(Placement(s)) == (x, y, w, h), "placement applied");
                await app.CommandAsync("minimizeWindow");
                await app.WaitForStateAsync(s => s.GetProperty("window").GetProperty("actual").GetProperty("minimized").GetBoolean(), "minimized");
                await app.CommandAsync("closeWindow");
                Assert.True(app.Process.WaitForExit(15_000));
            }
            var win = ReadSettings(root).GetProperty("window");
            Assert.Equal((x, y, w, h), (win.GetProperty("x").GetInt32(), win.GetProperty("y").GetInt32(), win.GetProperty("width").GetInt32(), win.GetProperty("height").GetInt32()));
            Assert.False(win.GetProperty("maximized").GetBoolean());
            Assert.False(win.TryGetProperty("minimized", out _));
        }
        finally
        {
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException) { }
        }
    }
}
