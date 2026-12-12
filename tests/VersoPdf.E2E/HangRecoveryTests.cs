using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Playwright;
using Xunit;

namespace VersoPdf.E2E;

// A page whose main thread hangs, seen by WebView2 itself. Chromium reports a hang only for input the renderer does not
// acknowledge, only while no DevTools session is attached to the page, and only for a visible page: the page is hung through
// CDP, the CDP connection is dropped, then mouse messages are posted to the page's own window (the path of real input from
// there on, without the foreground or the desktop).
internal static class HungPage
{
    // Starts an endless loop (or one of `seconds`) in the page's main thread, then drops the CDP connection.
    public static async Task HangAsync(AppHost app, IPage page, int seconds = 0)
    {
        var loop = seconds == 0
            ? "() => { setTimeout(() => { for (;;) {} }, 500); }"
            : "s => { setTimeout(() => { const end = Date.now() + s * 1000; while (Date.now() < end) {} }, 500); }";
        await page.EvaluateAsync(loop, seconds);
        await app.ReconnectAsync();
    }

    // Posts a click to the visible page window every second until the predicate holds on a state.
    public static async Task<JsonElement> PokeUntilAsync(AppHost app, Func<JsonElement, bool> predicate, string what, int timeoutMs = 60_000)
    {
        var sw = Stopwatch.StartNew();
        JsonElement s = default;
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            PostClick(app.Process);
            s = await app.GetStateAsync();
            if (predicate(s)) return s;
            await Task.Delay(1000, TestContext.Current.CancellationToken);
        }
        throw new TimeoutException($"timed out waiting for {what}. Last state: {s}");
    }

    // Real clicks (SendInput) in the middle of the focused app window every second until the predicate holds; each click only
    // while the app is the foreground window. The pointer is put back where it was.
    public static async Task<JsonElement> ClickUntilAsync(AppHost app, Func<JsonElement, bool> predicate, string what, int timeoutMs = 60_000)
    {
        GetCursorPos(out var pointer);
        try
        {
            var sw = Stopwatch.StartNew();
            JsonElement s = default;
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (NativeInput.Focus(app.Process))
                {
                    var r = NativeInput.WindowRect(app.Process);
                    SetCursorPos((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);
                    if (NativeInput.IsForeground(app.Process)) SendInput(2, [Mouse(MOUSEEVENTF_LEFTDOWN), Mouse(MOUSEEVENTF_LEFTUP)], Marshal.SizeOf<MouseInput>());
                }
                s = await app.GetStateAsync();
                if (predicate(s)) return s;
                await Task.Delay(1000, TestContext.Current.CancellationToken);
            }
            throw new TimeoutException($"timed out waiting for {what}. Last state: {s}");
        }
        finally
        {
            SetCursorPos(pointer.X, pointer.Y);
        }
    }

    const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    const uint MOUSEEVENTF_LEFTUP = 0x0004;

    // INPUT with its MOUSEINPUT member (x64 layout).
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct MouseInput
    {
        [FieldOffset(0)]
        public uint Type;
        [FieldOffset(8)]
        public int Dx;
        [FieldOffset(12)]
        public int Dy;
        [FieldOffset(16)]
        public uint MouseData;
        [FieldOffset(20)]
        public uint Flags;
        [FieldOffset(24)]
        public uint Time;
        [FieldOffset(32)]
        public nint ExtraInfo;
    }

    static MouseInput Mouse(uint flags) => new() { Type = 0, Flags = flags };

    [StructLayout(LayoutKind.Sequential)]
    struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    static extern uint SendInput(uint count, MouseInput[] inputs, int size);

    public static bool Banner(JsonElement state, int tab, string banner) => state.GetProperty("tabs")[tab].GetProperty("banner").GetString() == banner;

    delegate bool EnumProc(nint h, nint l);

    [DllImport("user32.dll")]
    static extern bool EnumChildWindows(nint parent, EnumProc proc, nint l);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassNameW(nint h, StringBuilder name, int max);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(nint h);

    [DllImport("user32.dll")]
    static extern bool PostMessageW(nint h, uint message, nint w, nint l);

    // The input window of the visible WebView2 (the active tab's; a background tab's is hidden with its panel).
    static nint PageWindow(Process app)
    {
        app.Refresh();
        nint found = 0;
        EnumChildWindows(app.MainWindowHandle, (h, _) =>
        {
            var name = new StringBuilder(64);
            GetClassNameW(h, name, name.Capacity);
            if (found == 0 && name.ToString() == "Chrome_RenderWidgetHostHWND" && IsWindowVisible(h)) found = h;
            return true;
        }, 0);
        return found;
    }

    static void PostClick(Process app)
    {
        const uint WM_MOUSEMOVE = 0x0200;
        const uint WM_LBUTTONDOWN = 0x0201;
        const uint WM_LBUTTONUP = 0x0202;
        const nint MK_LBUTTON = 1;
        var window = PageWindow(app);
        Assert.NotEqual(0, window);
        nint point = (300 << 16) | 200;
        PostMessageW(window, WM_MOUSEMOVE, 0, point);
        PostMessageW(window, WM_LBUTTONDOWN, MK_LBUTTON, point);
        PostMessageW(window, WM_LBUTTONUP, 0, point);
    }

    [DllImport("kernel32.dll")]
    static extern nint CreateToolhelp32Snapshot(uint flags, uint pid);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public nint HeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool Process32FirstW(nint snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool Process32NextW(nint snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(nint h);

    static List<int> Children(int parent)
    {
        const uint TH32CS_SNAPPROCESS = 2;
        var children = new List<int>();
        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (Process32FirstW(snapshot, ref entry))
        {
            do
            {
                if (entry.ParentProcessId == parent) children.Add((int)entry.ProcessId);
            }
            while (Process32NextW(snapshot, ref entry));
        }
        CloseHandle(snapshot);
        return children;
    }

    static double CpuSeconds(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.TotalProcessorTime.TotalSeconds;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return 0;
        }
    }

    // The browser's child process that burns the most CPU over two seconds: the hung renderer (at least a third of a core).
    public static async Task<int> BusiestChildAsync(int browserPid)
    {
        var children = Children(browserPid);
        var before = children.ToDictionary(pid => pid, CpuSeconds);
        await Task.Delay(2000, TestContext.Current.CancellationToken);
        var busiest = children.Select(pid => (Pid: pid, Load: (CpuSeconds(pid) - before[pid]) / 2)).MaxBy(c => c.Load);
        Assert.True(busiest.Load >= 0.33, $"no busy renderer: {busiest.Pid} used {busiest.Load:P0} of a core");
        return busiest.Pid;
    }

    // The application's log so far (written while the test reads it).
    public static string Log(AppHost app) => string.Concat(Directory.GetFiles(Path.Combine(app.DataRoot, "logs"), "*.log").Select(f =>
    {
        using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new StreamReader(fs).ReadToEnd();
    }));

    public static async Task WaitExitAsync(int pid, int timeoutMs)
    {
        Process p;
        try
        {
            p = Process.GetProcessById(pid);
        }
        catch (ArgumentException)
        {
            return;
        }
        using (p)
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            try
            {
                await p.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                Assert.Fail($"the hung renderer {pid} is still running {timeoutMs} ms after the reload");
            }
        }
    }
}

// F2: a tab whose page hangs gets the "not responding" banner from WebView2's own report, and its Reload brings it back
// without touching the other tabs.
public class HangRecoveryTests
{
    [Trait("Req", "F2")]
    [Fact(Timeout = 180_000, DisableParallelization = true)] // E-CR-09 (alone: it measures the CPU of the browser's children)
    public async Task E_CR_09_a_hung_page_gets_the_banner_from_input_and_reload_ends_its_renderer_only()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("t0.pdf")]);
        await app.WaitForTabAsync("Ready");
        Assert.True(app.StartClient(files.Pdf("t1.pdf")).WaitForExit(10_000));
        var s0 = await app.WaitForTabAsync("Ready", 2);
        await app.CommandAsync("activateTab", new { index = 0 });
        await app.WaitForStateAsync(s => s.GetProperty("activeTab").GetInt32() == 0, "tab 0 active");
        var origin0 = s0.GetProperty("tabs")[0].GetProperty("origin").GetString()!;
        var origin1 = s0.GetProperty("tabs")[1].GetProperty("origin").GetString()!;
        var page = await app.GetPageByOriginAsync(origin0);
        await AppHost.WaitFirstCanvasAsync(page);

        await HungPage.HangAsync(app, page);
        var s = await HungPage.PokeUntilAsync(app, x => HungPage.Banner(x, 0, "unresponsive"), "unresponsive banner");
        Assert.True(HungPage.Banner(s, 1, "none"));
        var hung = await HungPage.BusiestChildAsync(s.GetProperty("browserPid").GetInt32());

        await app.CommandAsync("bannerAction", new { index = 0, action = "reload" });
        s = await app.WaitForStateAsync(x => x.GetProperty("tabs")[0].GetProperty("state").GetString() == "Ready"
            && HungPage.Banner(x, 0, "none") && x.GetProperty("tabs")[0].GetProperty("reloads").GetInt32() >= 1, "tab 0 usable again", 30_000);
        await HungPage.WaitExitAsync(hung, 10_000);
        var again = await app.GetPageByOriginAsync(origin0);
        await AppHost.WaitFirstCanvasAsync(again);
        Assert.Equal(2, await again.EvaluateAsync<int>("() => 1 + 1"));
        // The other tab kept its page and its renderer.
        Assert.Equal("Ready", s.GetProperty("tabs")[1].GetProperty("state").GetString());
        Assert.Equal(0, s.GetProperty("tabs")[1].GetProperty("reloads").GetInt32());
        Assert.False(s.GetProperty("tabs")[1].GetProperty("changesLost").GetBoolean());
        var other = await app.GetPageByOriginAsync(origin1);
        Assert.Equal(2, await other.EvaluateAsync<int>("() => 1 + 1"));
        Assert.False(app.Process.HasExited);
    }

    [Trait("Req", "F2")]
    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-CR-10
    public async Task E_CR_10_reload_of_a_hung_tab_with_unsaved_changes_asks_first_and_reports_them_lost()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("t0.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        await Edit.FreeTextAsync(page, "will be lost");
        await Edit.WaitDirtyAsync(app, true);

        await HungPage.HangAsync(app, page);
        await HungPage.PokeUntilAsync(app, x => HungPage.Banner(x, 0, "unresponsive"), "unresponsive banner");

        // No answer queued: the question is cancelled and nothing changes.
        await app.CommandAsync("bannerAction", new { index = 0, action = "reload" });
        var s = await app.WaitForStateAsync(x => Edit.HasPrompt(x, "confirmDiscard"), "discard question");
        var tab = s.GetProperty("tabs")[0];
        Assert.True(tab.GetProperty("dirty").GetBoolean());
        Assert.Equal(0, tab.GetProperty("reloads").GetInt32());
        Assert.Equal("unresponsive", tab.GetProperty("banner").GetString());

        await app.AnswerNextPromptAsync("Reload");
        await app.CommandAsync("bannerAction", new { index = 0, action = "reload" });
        s = await app.WaitForStateAsync(x => x.GetProperty("tabs")[0].GetProperty("state").GetString() == "Ready"
            && x.GetProperty("tabs")[0].GetProperty("reloads").GetInt32() >= 1, "tab usable again", 30_000);
        tab = s.GetProperty("tabs")[0];
        Assert.True(tab.GetProperty("changesLost").GetBoolean());
        Assert.False(tab.GetProperty("dirty").GetBoolean());
        Assert.Equal("none", tab.GetProperty("banner").GetString());
        var again = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(again);
        Assert.Equal(2, await again.EvaluateAsync<int>("() => 1 + 1"));
    }

    [Trait("Req", "F2")]
    [Fact(Timeout = 180_000)] // E-CR-11
    public async Task E_CR_11_wait_brings_the_banner_back_while_the_page_still_hangs_and_it_goes_once_the_page_answers()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("t0.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        var started = Stopwatch.StartNew();

        await HungPage.HangAsync(app, page, seconds: 60);
        await HungPage.PokeUntilAsync(app, x => HungPage.Banner(x, 0, "unresponsive"), "unresponsive banner");
        await app.CommandAsync("bannerAction", new { index = 0, action = "wait" });
        await app.WaitForStateAsync(x => HungPage.Banner(x, 0, "none"), "banner hidden by Wait");
        await HungPage.PokeUntilAsync(app, x => HungPage.Banner(x, 0, "unresponsive"), "banner back");
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(58), $"banner back only after {started.Elapsed}: the page was no longer hung");

        var s = await app.WaitForStateAsync(x => HungPage.Banner(x, 0, "none"), "banner gone once the page answers", 60_000);
        Assert.True(started.Elapsed > TimeSpan.FromSeconds(55), $"banner gone after {started.Elapsed}, before the page answered");
        Assert.Equal(0, s.GetProperty("tabs")[0].GetProperty("reloads").GetInt32());
        Assert.Equal("Ready", s.GetProperty("tabs")[0].GetProperty("state").GetString());
    }

    [Trait("Req", "F2")]
    [Fact(Timeout = 180_000, DisableParallelization = true)] // E-CR-12: what a user does, with real clicks in the focused window
    public async Task E_CR_12_real_clicks_on_a_hung_page_bring_the_banner_and_reload_recovers()
    {
        if (!AppHost.Visible) Assert.Skip("set VERSOPDF_E2E_VISIBLE=1: real clicks need a visible, focused window");
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("t0.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);

        await HungPage.HangAsync(app, page);
        await HungPage.ClickUntilAsync(app, x => HungPage.Banner(x, 0, "unresponsive"), "unresponsive banner");
        await app.CommandAsync("bannerAction", new { index = 0, action = "reload" });
        await app.WaitForStateAsync(x => x.GetProperty("tabs")[0].GetProperty("state").GetString() == "Ready"
            && HungPage.Banner(x, 0, "none") && x.GetProperty("tabs")[0].GetProperty("reloads").GetInt32() >= 1, "tab usable again", 30_000);
        var again = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(again);
        Assert.Equal(2, await again.EvaluateAsync<int>("() => 1 + 1"));
        // F2: the new page takes the keyboard focus back, as after an engine recovery.
        Assert.True(await again.EvaluateAsync<bool>("() => document.hasFocus()"), "the reloaded page does not have the focus");
    }

    static bool Prompted(JsonElement state, string kind) => state.GetProperty("prompts").EnumerateArray().Any(p => p.GetProperty("kind").GetString() == kind);

    [Trait("Req", "F2")]
    [Fact(Timeout = 180_000)] // E-CR-13: closing a hung tab while its Reload builds the new WebView2 is not an error
    public async Task E_CR_13_closing_a_hung_tab_during_its_reload_shows_no_error()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("t0.pdf")]);
        await app.WaitForTabAsync("Ready");
        Assert.True(app.StartClient(files.Pdf("t1.pdf")).WaitForExit(10_000));
        var s0 = await app.WaitForTabAsync("Ready", 2);
        await app.CommandAsync("activateTab", new { index = 0 });
        await app.WaitForStateAsync(s => s.GetProperty("activeTab").GetInt32() == 0, "tab 0 active");
        var page = await app.GetPageByOriginAsync(s0.GetProperty("tabs")[0].GetProperty("origin").GetString()!);
        await AppHost.WaitFirstCanvasAsync(page);
        await HungPage.HangAsync(app, page);
        await HungPage.PokeUntilAsync(app, x => HungPage.Banner(x, 0, "unresponsive"), "unresponsive banner");

        await app.CommandAsync("bannerAction", new { index = 0, action = "reload" });
        await app.CommandAsync("closeTab", new { index = 0 });

        await app.WaitForStateAsync(x => x.GetProperty("tabs").GetArrayLength() == 1, "hung tab closed");
        await Task.Delay(3000, TestContext.Current.CancellationToken);
        var s = await app.GetStateAsync();
        Assert.False(Prompted(s, "error"), "an error was reported: " + s.GetProperty("prompts"));
        Assert.Equal("Ready", s.GetProperty("tabs")[0].GetProperty("state").GetString());
        Assert.False(app.Process.HasExited);
    }

    [Trait("Req", "F2")]
    // E-CR-14: a hang ends with its renderer: a crash that fails the tab is not covered by the hang banner. Alone: it measures
    // the CPU of the browser's children.
    [Fact(Timeout = 180_000, DisableParallelization = true)]
    public async Task E_CR_14_a_second_crash_after_a_hang_keeps_the_error_panel_without_the_hang_banner()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("t0.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        await HungPage.HangAsync(app, page);
        var s = await HungPage.PokeUntilAsync(app, x => HungPage.Banner(x, 0, "unresponsive"), "first unresponsive banner");
        Process.GetProcessById(await HungPage.BusiestChildAsync(s.GetProperty("browserPid").GetInt32())).Kill();
        await app.WaitForStateAsync(x => x.GetProperty("tabs")[0].GetProperty("state").GetString() == "Ready"
            && x.GetProperty("tabs")[0].GetProperty("reloads").GetInt32() >= 1 && HungPage.Banner(x, 0, "crashReloaded"), "reloaded after the first crash", 30_000);

        page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        await HungPage.HangAsync(app, page);
        s = await HungPage.PokeUntilAsync(app, x => HungPage.Banner(x, 0, "unresponsive"), "second unresponsive banner");
        Process.GetProcessById(await HungPage.BusiestChildAsync(s.GetProperty("browserPid").GetInt32())).Kill();
        await app.WaitForStateAsync(x => x.GetProperty("tabs")[0].GetProperty("state").GetString() == "Failed" && HungPage.Banner(x, 0, "crashed"),
            "error panel after the second crash", 30_000);

        // Three hang intervals: the banner of a hang must not come back over the error.
        for (var i = 0; i < 15; i++)
        {
            await Task.Delay(1000, TestContext.Current.CancellationToken);
            s = await app.GetStateAsync();
            Assert.Equal("crashed", s.GetProperty("tabs")[0].GetProperty("banner").GetString());
        }
    }

    [Trait("Req", "F2")]
    [Trait("Req", "F21")]
    [Fact(Timeout = 180_000)] // E-CR-15: Wait gives back the unsaved-pages banner; its Undo page changes reloads a hung tab
    public async Task E_CR_15_wait_restores_the_pages_banner_and_undo_page_changes_reloads_a_hung_tab()
    {
        await using var env = await PagesEnv.OpenAsync();
        var app = env.App;
        await InsertAsync(env);

        await HungPage.HangAsync(app, env.Page);
        await HungPage.PokeUntilAsync(app, x => HungPage.Banner(x, 0, "unresponsive"), "unresponsive banner");
        await app.CommandAsync("bannerAction", new { index = 0, action = "wait" });
        await app.WaitForStateAsync(x => HungPage.Banner(x, 0, "pagesUnsaved"), "unsaved-pages banner back after Wait", 3000);

        await app.CommandAsync("bannerAction", new { index = 0, action = "undoPages" });
        var s = await app.WaitForStateAsync(x => S9.Tab(x).GetProperty("state").GetString() == "Ready" && S9.NumPages(x) == 5
            && !S9.Tab(x).GetProperty("workingCopy").GetBoolean(), "saved version reloaded", 30_000);
        Assert.False(S9.Tab(s).GetProperty("dirty").GetBoolean());
        var again = await app.GetPageAsync();
        Assert.Equal(2, await again.EvaluateAsync<int>("() => 1 + 1"));
    }

    [Trait("Req", "F5")]
    [Trait("Req", "F21")]
    [Fact(Timeout = 180_000)] // E-CR-16: an unsaved insertion survives the Reload of a hung tab (working copy), after the usual question
    public async Task E_CR_16_reload_of_a_hung_tab_keeps_an_unsaved_insertion()
    {
        await using var env = await PagesEnv.OpenAsync();
        var app = env.App;
        var inserted = await InsertAsync(env);
        var reloads = S9.Tab(inserted).GetProperty("reloads").GetInt32();

        await HungPage.HangAsync(app, env.Page);
        await HungPage.PokeUntilAsync(app, x => HungPage.Banner(x, 0, "unresponsive"), "unresponsive banner");
        await app.AnswerNextPromptAsync("Reload");
        await app.CommandAsync("bannerAction", new { index = 0, action = "reload" });

        var s = await app.WaitForStateAsync(x => S9.Tab(x).GetProperty("reloads").GetInt32() > reloads
            && S9.Tab(x).GetProperty("state").GetString() == "Ready" && S9.NumPages(x) == 7, "working copy reloaded", 30_000);
        Assert.True(Prompted(s, "confirmDiscard"));
        Assert.True(S9.Tab(s).GetProperty("workingCopy").GetBoolean());
        Assert.True(S9.Tab(s).GetProperty("dirty").GetBoolean());
        Assert.False(S9.Tab(s).GetProperty("changesLost").GetBoolean());
        Assert.Equal("pagesUnsaved", S9.Tab(s).GetProperty("banner").GetString());
    }

    [Trait("Req", "F2")]
    [Fact(Timeout = 180_000)] // E-CR-17: the browser process ends around a hung tab's Reload, before or after its new WebView2 is wired
    public async Task E_CR_17_a_browser_exit_at_the_reload_of_a_hung_tab_in_either_order_recreates_the_engine()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("t0.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        await HungPage.HangAsync(app, page);
        var s0 = await HungPage.PokeUntilAsync(app, x => HungPage.Banner(x, 0, "unresponsive"), "unresponsive banner");
        var oldBrowser = s0.GetProperty("browserPid").GetInt32();

        await app.CommandAsync("bannerAction", new { index = 0, action = "reload" });
        Process.GetProcessById(oldBrowser).Kill();

        var s = await app.WaitForStateAsync(x => x.GetProperty("browserPid").GetInt32() is var pid && pid != 0 && pid != oldBrowser
            && x.GetProperty("tabs")[0].GetProperty("state").GetString() == "Ready", "engine recreated and tab reloaded", 60_000);
        Assert.Contains("engine recreated", HungPage.Log(app), StringComparison.Ordinal);
        Assert.False(Prompted(s, "error"), "an error was reported: " + s.GetProperty("prompts"));
        Assert.False(app.Process.HasExited);
        await app.ReconnectAsync();
        var again = await app.GetPageAsync();
        Assert.Equal(2, await again.EvaluateAsync<int>("() => 1 + 1"));
    }

    [Trait("Req", "F2")]
    [Fact(Timeout = 240_000)] // E-CR-18: with one tab, the Reload of a hung page keeps the engine; three in a row do not use up its recoveries
    public async Task E_CR_18_hung_reloads_of_the_only_tab_keep_the_browser_process()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("t0.pdf")]);
        var s = await app.WaitForTabAsync("Ready");
        var browser = s.GetProperty("browserPid").GetInt32();
        for (var i = 1; i <= 3; i++)
        {
            var page = await app.GetPageAsync();
            await AppHost.WaitFirstCanvasAsync(page);
            await HungPage.HangAsync(app, page);
            await HungPage.PokeUntilAsync(app, x => HungPage.Banner(x, 0, "unresponsive"), $"unresponsive banner {i}");
            await app.CommandAsync("bannerAction", new { index = 0, action = "reload" });
            var reloads = i;
            s = await app.WaitForStateAsync(x => x.GetProperty("tabs")[0].GetProperty("state").GetString() == "Ready"
                && x.GetProperty("tabs")[0].GetProperty("reloads").GetInt32() == reloads, $"reload {i} done", 30_000);
            Assert.Equal(browser, s.GetProperty("browserPid").GetInt32());
            await app.ReconnectAsync();
        }
        await Task.Delay(3000, TestContext.Current.CancellationToken);
        s = await app.GetStateAsync();
        Assert.Equal(browser, s.GetProperty("browserPid").GetInt32());
        Assert.Equal("none", s.GetProperty("tabs")[0].GetProperty("banner").GetString());
        var log = HungPage.Log(app);
        Assert.DoesNotContain("engine recreated", log, StringComparison.Ordinal);
        Assert.DoesNotContain("giving up", log, StringComparison.Ordinal);
        Assert.DoesNotContain("process failed BrowserProcessExited", log, StringComparison.Ordinal);
        var again = await app.GetPageAsync();
        Assert.Equal(2, await again.EvaluateAsync<int>("() => 1 + 1"));
    }

    [Trait("Req", "F2")]
    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-CR-19: the banner covered by the hang banner comes back after Wait and when the page answers
    public async Task E_CR_19_the_banner_under_the_hang_banner_comes_back()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("t0.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        var cdp = await page.Context.NewCDPSessionAsync(page).WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            await cdp.SendAsync("Page.crash").WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception e) when (e is PlaywrightException or TimeoutException) { /* expected: the target dies, the answer never comes */ }
        await app.WaitForStateAsync(x => x.GetProperty("tabs")[0].GetProperty("state").GetString() == "Ready" && HungPage.Banner(x, 0, "crashReloaded"),
            "reloaded after the crash", 30_000);
        await app.ReconnectAsync();
        page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        var text = (await app.GetStateAsync()).GetProperty("tabs")[0].GetProperty("bannerText").GetString();

        await HungPage.HangAsync(app, page, 60);
        await HungPage.PokeUntilAsync(app, x => HungPage.Banner(x, 0, "unresponsive"), "unresponsive banner");
        await app.CommandAsync("bannerAction", new { index = 0, action = "wait" });
        var s = await app.WaitForStateAsync(x => HungPage.Banner(x, 0, "crashReloaded"), "crash banner back after Wait", 3000);
        Assert.Equal(text, s.GetProperty("tabs")[0].GetProperty("bannerText").GetString());

        await HungPage.PokeUntilAsync(app, x => HungPage.Banner(x, 0, "unresponsive"), "unresponsive banner again");
        s = await app.WaitForStateAsync(x => HungPage.Banner(x, 0, "crashReloaded"), "crash banner back when the page answers", 70_000);
        Assert.Equal(text, s.GetProperty("tabs")[0].GetProperty("bannerText").GetString());
        await app.CommandAsync("bannerAction", new { index = 0, action = "dismiss" });
        await app.WaitForStateAsync(x => HungPage.Banner(x, 0, "none"), "restored banner dismissed", 3000);
    }

    // E-CR-20: the banner a hang banner covered does not come back over the error panel of a crash that fails the tab. Alone:
    // it measures the CPU of the browser's children.
    [Trait("Req", "F2")]
    [Fact(Timeout = 180_000, DisableParallelization = true)]
    public async Task E_CR_20_a_crash_after_a_hang_over_a_banner_leaves_only_the_error_panel()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("t0.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        var cdp = await page.Context.NewCDPSessionAsync(page).WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            await cdp.SendAsync("Page.crash").WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception e) when (e is PlaywrightException or TimeoutException) { /* expected: the target dies, the answer never comes */ }
        await app.WaitForStateAsync(x => x.GetProperty("tabs")[0].GetProperty("state").GetString() == "Ready" && HungPage.Banner(x, 0, "crashReloaded"),
            "reloaded after the first crash", 30_000);
        await app.ReconnectAsync();
        page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);

        await HungPage.HangAsync(app, page);
        var s = await HungPage.PokeUntilAsync(app, x => HungPage.Banner(x, 0, "unresponsive"), "unresponsive banner over the crash banner");
        Process.GetProcessById(await HungPage.BusiestChildAsync(s.GetProperty("browserPid").GetInt32())).Kill();
        s = await app.WaitForStateAsync(x => x.GetProperty("tabs")[0].GetProperty("state").GetString() == "Failed" && HungPage.Banner(x, 0, "crashed"),
            "error panel after the second crash", 30_000);

        await Task.Delay(2000, TestContext.Current.CancellationToken);
        s = await app.GetStateAsync();
        var tab = s.GetProperty("tabs")[0];
        Assert.Equal("crashed", tab.GetProperty("banner").GetString());
        Assert.Equal("", tab.GetProperty("bannerText").GetString());
        Assert.Equal(0, tab.GetProperty("bannerButtons").GetArrayLength());
    }

    // F21: inserts pages-other.pdf after page 2 (as E-CR-08): 7 pages from the working copy, not saved.
    static async Task<JsonElement> InsertAsync(PagesEnv env)
    {
        var app = env.App;
        await S9.WaitToolsAsync(app, "full", "none");
        await app.AnswerNextPromptAsync(env.Files.Pdf("other-copy.pdf", "pages-other.pdf"));
        await env.Page.EvaluateAsync("PDFViewerApplication.page = 2");
        await env.Page.Locator("#viewsManagerAddFileButton").ClickAsync(new() { Force = true, Timeout = 10_000 });
        var s = await app.WaitForStateAsync(x => S9.NumPages(x) == 7 && S9.Tab(x).GetProperty("workingCopy").GetBoolean()
            && S9.Tab(x).GetProperty("state").GetString() == "Ready" && HungPage.Banner(x, 0, "pagesUnsaved"), "7 pages, working copy");
        await AppHost.WaitFirstCanvasAsync(env.Page);
        return s;
    }
}
