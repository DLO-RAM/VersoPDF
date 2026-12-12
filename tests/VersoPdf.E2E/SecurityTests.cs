using System.Net.NetworkInformation;
using System.Text.Json;
using Microsoft.Playwright;
using Xunit;

namespace VersoPdf.E2E;

// Step-2 security checks: S1-S4.
public class SecurityTests
{
    static readonly string[] Fixtures = ["simple-text.pdf", "three-pages.pdf", "javascript.pdf", "malformed-garbage.pdf"];
    public static IEnumerable<object[]> FixtureNames => Fixtures.Select(f => new object[] { f });

    [Trait("Req", "S3")]
    [Fact(Timeout = 120_000)] // E-S3-01: no script runs, no pdf.sandbox.mjs request, field unchanged, no dialog
    public async Task E_S3_01_pdf_javascript_does_not_run()
    {
        await using var app = await AppHost.LaunchAsync([Paths.Fixture("javascript.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        var dialogs = new List<string>();
        page.Dialog += (_, d) =>
        {
            dialogs.Add(d.Message);
            _ = d.DismissAsync();
        };
        await AppHost.WaitFirstCanvasAsync(page);
        var field = page.Locator(".textWidgetAnnotation input, .textWidgetAnnotation textarea").First;
        await field.WaitForAsync();
        await page.WaitForTimeoutAsync(1500); // scripts would have run by now
        Assert.Equal("initial", await field.InputValueAsync());
        Assert.Empty(dialogs);
        var state = await app.GetStateAsync();
        Assert.Equal(0, state.GetProperty("prompts").GetArrayLength());
        Assert.DoesNotContain(state.GetProperty("servedRequests").EnumerateArray(),
            s => s.GetProperty("path").GetString()!.Contains("pdf.sandbox", StringComparison.Ordinal));
    }

    [Trait("Req", "S3")]
    [Fact(Timeout = 120_000)] // E-S3-02 + the other official pdf.js options applied by bridge.js
    public async Task E_S3_02_official_options_are_applied()
    {
        await using var app = await AppHost.LaunchAsync([Paths.Fixture("simple-text.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        async Task<JsonElement> Opt(string name) => await page.EvaluateAsync<JsonElement>($"PDFViewerApplicationOptions.get('{name}')");
        // pdf.js silently ignores unknown option names: each one we set must exist in the option table
        var known = await page.EvaluateAsync<string[]>("Object.keys(PDFViewerApplicationOptions.getAll())");
        foreach (var n in new[] { "enableScripting", "enableXfa", "disablePreferences", "defaultUrl", "externalLinkTarget", "disableRange", "enableSignatureEditor", "annotationEditorMode", "isOffscreenCanvasSupported" })
            Assert.Contains(n, known);
        Assert.False((await Opt("enableScripting")).GetBoolean());
        Assert.False((await Opt("enableXfa")).GetBoolean());
        Assert.True((await Opt("disablePreferences")).GetBoolean());
        Assert.True((await Opt("disableRange")).GetBoolean());
        Assert.Equal("", (await Opt("defaultUrl")).GetString());
        Assert.False((await Opt("enableSignatureEditor")).GetBoolean());
        Assert.Equal(2, (await Opt("externalLinkTarget")).GetInt32());
        Assert.Equal(0, (await Opt("annotationEditorMode")).GetInt32());
        Assert.True((await Opt("isOffscreenCanvasSupported")).GetBoolean());
    }

    [Trait("Req", "S2")]
    [Theory(Timeout = 120_000)] // E-S2-05: no CSP violation while opening each step-2 fixture (Audits replays issues raised before we attached)
    [MemberData(nameof(FixtureNames))]
    public async Task E_S2_05_no_csp_violation(string fixture)
    {
        await using var app = await AppHost.LaunchAsync([Paths.Fixture(fixture)]);
        await app.WaitForTabAsync(fixture.StartsWith("malformed", StringComparison.Ordinal) ? "Failed" : "Ready");
        var page = await app.GetPageAsync();
        if (!fixture.StartsWith("malformed", StringComparison.Ordinal)) await AppHost.WaitFirstCanvasAsync(page);
        var cdp = await page.Context.NewCDPSessionAsync(page);
        var issues = new List<string>();
        cdp.Event("Audits.issueAdded").OnEvent += (_, e) =>
        {
            var code = e?.GetProperty("issue").GetProperty("code").GetString();
            if (code == "ContentSecurityPolicyIssue") issues.Add(e!.Value.ToString());
        };
        await cdp.SendAsync("Audits.enable");
        await page.WaitForTimeoutAsync(1000);
        Assert.Empty(issues);
        // also after interaction that triggers workers/wasm/fonts
        await page.EvaluateAsync("PDFViewerApplication.pdfViewer.currentScaleValue = 'page-fit'");
        await page.WaitForTimeoutAsync(500);
        Assert.Empty(issues);
    }

    [Trait("Req", "S2")]
    [Fact(Timeout = 120_000)] // CSP header as seen by the page (U-WEB-04 at E2E level) + E-S1-02 single-tab part
    public async Task E_S1_02_page_can_fetch_only_its_own_document_and_allowlisted_files()
    {
        await using var app = await AppHost.LaunchAsync([Paths.Fixture("simple-text.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        var id = int.Parse(System.Text.RegularExpressions.Regex.Match(page.Url, @"/doc/(\d+)$").Groups[1].Value);
        async Task<int> Status(string url) => await page.EvaluateAsync<int>("async u => (await fetch(u)).status", url);
        Assert.Equal(200, await Status($"/doc/{id}"));
        Assert.Equal(404, await Status($"/doc/{id + 1}"));
        Assert.Equal(404, await Status("/doc/9999"));
        Assert.Equal(404, await Status("/pdfjs/web/viewer.mjs.map"));
        Assert.Equal(404, await Status("/pdfjs/%2e%2e%2fmanifest.json"));
        Assert.Equal(404, await Status("/manifest.json"));
        var csp = await page.EvaluateAsync<string>("async () => (await fetch('/pdfjs/web/viewer.html')).headers.get('content-security-policy')");
        Assert.Contains("default-src 'none'", csp);
        Assert.DoesNotContain("'unsafe-eval'", csp);
        // a different tab origin must not be reachable (no host, .invalid never resolves)
        var other = await page.EvaluateAsync<string>("async () => { try { await fetch('https://versopdf-99.invalid/doc/1'); return 'ok'; } catch (e) { return 'failed'; } }");
        Assert.Equal("failed", other);
    }

    [Trait("Req", "S4")]
    [Fact(Timeout = 120_000)] // E-S4-02 (settings part): production browser settings applied under --test-mode --production-settings
    public async Task E_S4_02_production_browser_settings()
    {
        await using var app = await AppHost.LaunchAsync([Paths.Fixture("simple-text.pdf")], productionSettings: true);
        var state = await app.WaitForTabAsync("Ready");
        var s = state.GetProperty("browserSettings");
        Assert.False(s.GetProperty("devToolsEnabled").GetBoolean());
        Assert.False(s.GetProperty("defaultContextMenusEnabled").GetBoolean());
        Assert.False(s.GetProperty("browserAcceleratorKeysEnabled").GetBoolean());
        Assert.False(s.GetProperty("statusBarEnabled").GetBoolean());
        Assert.False(s.GetProperty("zoomControlEnabled").GetBoolean());
        Assert.False(s.GetProperty("hostObjectsAllowed").GetBoolean());
    }

    [Trait("Req", "S4")]
    [Fact(Timeout = 120_000, DisableParallelization = true)] // E-S4-02 (keys part): real keyboard F5 / Ctrl+R must not reload. Needs an interactive desktop.
    public async Task E_S4_02_f5_and_ctrl_r_do_not_reload_the_page()
    {
        if (!AppHost.Visible) Assert.Skip("set VERSOPDF_E2E_VISIBLE=1 to run: this test takes the foreground and sends real keys");
        await using var app = await AppHost.LaunchAsync([Paths.Fixture("simple-text.pdf")], productionSettings: true);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        await page.EvaluateAsync("window.__marker = 42");
        if (!NativeInput.Focus(app.Process)) Assert.Skip("cannot bring the window to the foreground (no interactive desktop)");
        if (!NativeInput.Key(app.Process, 0x74)) Assert.Skip("app window lost the foreground; stopped sending keys");  // F5
        if (!NativeInput.Key(app.Process, 0x52, ctrl: true)) Assert.Skip("app window lost the foreground; stopped sending keys");  // Ctrl+R
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        Assert.Equal(42, await page.EvaluateAsync<int>("window.__marker"));
    }

    [Trait("Req", "S4")]
    [Fact(Timeout = 120_000)] // E-S4-06: CDP listens on loopback only
    public async Task E_S4_06_cdp_port_listens_only_on_loopback()
    {
        await using var app = await AppHost.LaunchAsync([Paths.Fixture("simple-text.pdf")]);
        await app.WaitForTabAsync("Ready");
        var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(e => e.Port == app.CdpPort).ToList();
        Assert.NotEmpty(listeners);
        Assert.All(listeners, e => Assert.True(System.Net.IPAddress.IsLoopback(e.Address), "listening on " + e.Address));
    }

    [Trait("Req", "S4")]
    [Fact(Timeout = 120_000)] // E-S4-03 (published-folder part; build.ps1 package checks the zip)
    public void E_S4_03_published_folder_has_no_test_mode_assembly_and_deps_do_not_mention_it()
    {
        Assert.True(File.Exists(Paths.Exe("app")), "artifacts/app missing: run build.ps1 publish");
        Assert.Empty(Directory.GetFiles(Paths.AppDir, "VersoPDF.TestMode*", SearchOption.AllDirectories));
        Assert.DoesNotContain("VersoPDF.TestMode", File.ReadAllText(Path.Combine(Paths.AppDir, "VersoPDF.deps.json")), StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(Paths.E2EDir, "VersoPDF.TestMode.dll")), "test DLL must sit only in artifacts/e2e-app");
    }

    [Trait("Req", "S4")]
    [Fact(Timeout = 120_000)] // e2e-app is the published exe byte for byte
    public void Published_exe_and_dll_are_identical_in_app_and_e2e_app()
    {
        foreach (var f in new[] { "VersoPDF.exe", "VersoPDF.dll", "VersoPDF.deps.json" })
            Assert.Equal(File.ReadAllBytes(Path.Combine(Paths.AppDir, f)), File.ReadAllBytes(Path.Combine(Paths.E2EDir, f)));
    }

    [Trait("Req", "S4")]
    [Fact(Timeout = 120_000)] // package layout: web/ (pdf.js + manifest), bridge/, qpdf/ next to the exe
    public void Published_folder_layout()
    {
        foreach (var rel in new[] { @"web\manifest.json", @"web\pdfjs\web\viewer.html", @"web\pdfjs\build\pdf.worker.mjs", @"bridge\bridge.js", @"qpdf\qpdf.exe" })
            Assert.True(File.Exists(Path.Combine(Paths.AppDir, rel)), rel + " missing in artifacts/app");
    }

    public static IEnumerable<object[]> DistCases() =>
    [
        [false, "E-S4-01: --cdp-port without --test-mode"],
        [true, "E-S4-04: --test-mode without the DLL"],
    ];

    [Trait("Req", "S4")]
    [Theory(Timeout = 120_000, DisableParallelization = true)] // E-S4-01 / E-S4-04 (delivered folder, no DLL): no CDP port, no control pipe, no [TEST] title
    [MemberData(nameof(DistCases))]
    public async Task E_S4_01_04_delivered_folder_never_enters_test_mode(bool withTestFlag, string label)
    {
        _ = label;
        Production.RequireNoRealInstance();   // the delivered exe is single-instance: never join the user's real window
        using var settings = new Production.SettingsSnapshot();
        settings.DisableSessionRestore();   // F20: the real session is never reopened by a test
        var port = AppHost.FreePort();
        var logOffset = LogLength();
        var args = new List<string>();
        if (withTestFlag) args.Add("--test-mode");
        args.Add("--test-visible");
        args.Add($"--cdp-port={port}");
        args.Add(Paths.Fixture("simple-text.pdf"));
        var proc = AppHost.Visible ? AppHost.Start(Paths.Exe("app"), args) : MinimizedLauncher.Start(Paths.Exe("app"), args);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            string title = "";
            while (DateTime.UtcNow < deadline && !proc.HasExited)
            {
                proc.Refresh();
                title = proc.MainWindowTitle;
                if (proc.MainWindowHandle != 0 && !AppHost.Visible)
                {
                    Assert.True(NativeInput.IsMinimized(proc), "window was not minimized when it first appeared");
                    Assert.False(NativeInput.IsForeground(proc), "window took the foreground");
                }
                if (proc.MainWindowHandle != 0 && title.Length > 0) break;
                await Task.Delay(200, TestContext.Current.CancellationToken);
            }
            Assert.False(proc.HasExited, "app exited");
            Assert.NotEmpty(title);
            await Task.Delay(3000, TestContext.Current.CancellationToken); // give a (wrongly) enabled CDP port time to open
            Assert.DoesNotContain("[TEST]", proc.MainWindowTitle);
            using var tcp = new System.Net.Sockets.TcpClient();
            await Assert.ThrowsAnyAsync<System.Net.Sockets.SocketException>(async () => await tcp.ConnectAsync("127.0.0.1", port, TestContext.Current.CancellationToken).AsTask());
            Assert.DoesNotContain(Directory.GetFiles(@"\\.\pipe\"), p => Path.GetFileName(p).StartsWith("VersoPDF.Test.", StringComparison.Ordinal));
            if (withTestFlag) AssertLogMentions("test mode ignored", logOffset);
        }
        finally
        {
            AppHost.KillTree(proc);
        }
        settings.AssertUnchanged();   // nothing may write the user's real settings (a minimized test window must never be persisted)
    }

    static string TodayLog => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VersoPDF", "logs", $"versopdf-{DateTime.Now:yyyyMMdd}.log");

    static long LogLength() => File.Exists(TodayLog) ? new FileInfo(TodayLog).Length : 0;

    // Only what was written since `fromOffset` (the log length when the test started) counts.
    static void AssertLogMentions(string text, long fromOffset)
    {
        var file = TodayLog;
        Assert.True(File.Exists(file), file + " missing");
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        fs.Seek(Math.Min(fromOffset, fs.Length), SeekOrigin.Begin);
        using var r = new StreamReader(fs);
        Assert.Contains(text, r.ReadToEnd(), StringComparison.OrdinalIgnoreCase);
    }
}
