using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Playwright;
using Xunit;

namespace VersoPdf.E2E;

// External links and navigation (S2), bridge forgery (S1), pdf.js canaries (S6), preferences (F11), browser-process recovery.
// Extra state contract: externalUrls[] (what the recording launcher was asked to open), browserSettings.allowExternalDrop,
// browserPid, tabs[i].{banner: none|crashReloaded|unresponsive|crashed, changesLost, referenceSha256, rejectedMessages}.
// Extra commands: throwInHandler (throws InvalidOperationException("test: throwInHandler") in a UI handler).
public class LinkAndNavigationTests
{
    static async Task<(AppHost app, IPage page, TempFiles files)> OpenLinksAsync()
    {
        var files = new TempFiles();
        try
        {
            var app = await AppHost.LaunchAsync([files.Pdf("links.pdf", "links.pdf")]);
            await app.WaitForTabAsync("Ready");
            var page = await app.GetPageAsync();
            await AppHost.WaitFirstCanvasAsync(page);
            await page.WaitForSelectorAsync("section.linkAnnotation a");
            return (app, page, files);
        }
        catch
        {
            files.Dispose();
            throw;
        }
    }

    static JsonElement[] Prompts(JsonElement s, string kind) => s.GetProperty("prompts").EnumerateArray().Where(p => p.GetProperty("kind").GetString() == kind).ToArray();

    [Trait("Req", "S2")]
    [Fact(Timeout = 180_000)] // E-S2-01
    public async Task E_S2_01_clicking_an_external_link_asks_with_the_real_url_and_opens_only_after_yes()
    {
        var (app, page, files) = await OpenLinksAsync();
        using var _f = files;
        await using var _a = app;
        var url = page.Url;
        var link = page.Locator("section.linkAnnotation a[href^='https://example.com']").First;

        await app.AnswerNextPromptAsync("Cancel");
        await link.ClickAsync();
        var s = await app.WaitForStateAsync(x => Prompts(x, "confirmExternal").Length == 1, "confirmation");
        Assert.Contains("https://example.com/", Prompts(s, "confirmExternal")[0].GetProperty("text").GetString());
        Assert.Equal(0, s.GetProperty("externalUrls").GetArrayLength());
        Assert.Equal(url, page.Url);

        await app.AnswerNextPromptAsync("Open");
        await link.ClickAsync();
        s = await app.WaitForStateAsync(x => x.GetProperty("externalUrls").GetArrayLength() == 1, "launcher asked once");
        Assert.Equal("https://example.com/", s.GetProperty("externalUrls")[0].GetString());
        Assert.Equal(url, page.Url);                                        // the viewer never navigated
        Assert.Equal(1, s.GetProperty("windowCount").GetInt32());
        Assert.Equal(1, s.GetProperty("tabs").GetArrayLength());
    }

    [Trait("Req", "S2")]
    [Fact(Timeout = 180_000)] // E-S2-02: scripted navigation is blocked, no window, no prompt, nothing opened
    public async Task E_S2_02_scripted_navigation_and_window_open_are_blocked()
    {
        var (app, page, files) = await OpenLinksAsync();
        using var _f = files;
        await using var _a = app;
        var url = page.Url;
        foreach (var script in new[]
        {
            "location.href = 'https://example.com'",
            "location = 'file:///C:/Windows/win.ini'",
            "window.open('https://example.com')",
            "location.search = '?file=https://evil/x.pdf'",
        })
        {
            await page.EvaluateAsync($"setTimeout(() => {{ {script} }}, 0)");
            await page.WaitForTimeoutAsync(700);
            Assert.Equal(url, page.Url);
        }
        var s = await app.GetStateAsync();
        Assert.Equal(1, s.GetProperty("windowCount").GetInt32());
        Assert.Equal("Ready", s.GetProperty("tabs")[0].GetProperty("state").GetString());
        Assert.Equal(0, s.GetProperty("externalUrls").GetArrayLength());
        Assert.Empty(Prompts(s, "confirmExternal"));
    }

    [Trait("Req", "S2")]
    [Fact(Timeout = 180_000)] // E-S2-03: javascript: and file: links in a PDF open nothing
    public async Task E_S2_03_javascript_and_file_links_open_nothing()
    {
        var (app, page, files) = await OpenLinksAsync();
        using var _f = files;
        await using var _a = app;
        var url = page.Url;
        var box = (await (await page.QuerySelectorAsync("#viewer .page[data-page-number='1']"))!.BoundingBoxAsync())!;
        var scale = box.Width / 612.0;
        foreach (var (x, pdfY) in new[] { (186.0, 647.5), (186.0, 587.5) }) // centres of the 2nd and 3rd link rectangles
            await page.Mouse.ClickAsync((float)(box.X + x * scale), (float)(box.Y + (792 - pdfY) * scale));
        var others = page.Locator("section.linkAnnotation a:not([href^='https://example.com'])");
        for (var i = 0; i < await others.CountAsync(); i++) await others.Nth(i).ClickAsync();
        await page.WaitForTimeoutAsync(1000);
        var s = await app.GetStateAsync();
        Assert.Equal(url, page.Url);
        Assert.Equal(0, s.GetProperty("externalUrls").GetArrayLength());
        Assert.Empty(Prompts(s, "confirmExternal"));
        Assert.Equal(1, s.GetProperty("windowCount").GetInt32());
    }

    // E-S2-04 (external drop disabled) was removed: F12 supersedes it, see E-F12-04 in Step7Tests.cs.

    [Trait("Req", "S1")]
    [Fact(Timeout = 180_000)] // E-S1-01: messages forged from the page are refused and counted, and no file is written
    public async Task E_S1_01_forged_bridge_messages_are_rejected_and_nothing_is_written()
    {
        using var files = new TempFiles();
        var path = files.Pdf("a.pdf");
        await using var app = await AppHost.LaunchAsync([path]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        var win = @"C:\Windows\win.ini";
        var winBefore = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(win)));
        var fileBefore = Qpdf.Sha(path);
        var before = (await app.GetStateAsync()).GetProperty("tabs")[0].GetProperty("rejectedMessages").GetInt32();
        await page.EvaluateAsync(@"() => {
            const post = m => chrome.webview.postMessage(m);
            post({ v: 1, type: 'saveReady', requestId: 999, size: 10, path: 'C:\\Windows\\win.ini' });
            post({ v: 1, type: 'saveWritten', requestId: 1 });
            post({ v: 1, type: 'modified', seq: 0 });
            post({ v: 1, type: 'openFile', path: 'C:\\Windows\\win.ini' });
            post('not an object');
        }");
        var s = await app.WaitForStateAsync(x => x.GetProperty("tabs")[0].GetProperty("rejectedMessages").GetInt32() >= before + 5, "5 rejections");
        Assert.False(s.GetProperty("tabs")[0].GetProperty("dirty").GetBoolean());
        Assert.Equal(winBefore, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(win))));
        Assert.Equal(fileBefore, Qpdf.Sha(path));
        Assert.Equal("Ready", s.GetProperty("tabs")[0].GetProperty("state").GetString());
    }
}

public class PdfJsCanaryStep4Tests
{
    const string InsertStamp = @"async () => {
        const url = '/pdfjs/web/images/loading-icon.gif'; // same-origin and allowlisted: connect-src 'self' would block a blob: URL
        const bus = PDFViewerApplication.eventBus;
        bus.dispatch('switchannotationeditormode', { source: null, mode: 13 });
        await new Promise(r => setTimeout(r, 400));
        bus.dispatch('switchannotationeditorparams', { source: null, type: 2, value: { bitmapUrl: url } });
        await new Promise(r => setTimeout(r, 1200));
        return document.querySelectorAll('.stampEditor').length;
    }";

    [Trait("Req", "S6")]
    [Fact(Timeout = 180_000)] // E-PJ-05 (bridge.js internal no. 5)
    public async Task E_PJ_05_create_with_bitmapUrl_adds_a_stamp_editor()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        Assert.True(await page.EvaluateAsync<int>(InsertStamp).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken) >= 1);
        await Edit.WaitDirtyAsync(app, true);
    }

    [Trait("Req", "S6")]
    [Fact(Timeout = 180_000)] // E-PJ-06 (bridge.js internal no. 6)
    public async Task E_PJ_06_stamp_editor_is_reachable_in_annotation_storage_and_can_be_resized()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        // The Sign insertion finds the editor layer of the current page by this selector.
        var current = await page.EvaluateAsync<int>("() => PDFViewerApplication.page");
        await page.WaitForSelectorAsync($".page[data-page-number='{current}'] .annotationEditorLayer", new() { State = WaitForSelectorState.Attached, Timeout = 20_000 });
        await page.EvaluateAsync<int>(InsertStamp).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        var result = await page.EvaluateAsync<string>(@"() => {
            let editor = null;
            for (const [, value] of PDFViewerApplication.pdfDocument.annotationStorage) if (value?.constructor?.name?.includes('Stamp') || value?.name === 'stampEditor') editor = value;
            if (!editor) return 'no editor in annotationStorage';
            for (const p of ['width', 'height', 'x', 'y', 'pageDimensions']) if (!(p in editor)) return 'missing ' + p;
            for (const m of ['setDims', 'fixAndSetPosition', 'serialize']) if (typeof editor[m] !== 'function') return 'missing method ' + m;
            const r0 = editor.serialize().rect;
            editor.width = editor.width / 2; editor.height = editor.height / 2;
            editor.setDims(); editor.fixAndSetPosition();
            const r1 = editor.serialize().rect;
            return (r1[2] - r1[0]) < (r0[2] - r0[0]) - 1 ? 'ok' : 'rect did not change: ' + JSON.stringify([r0, r1]);
        }");
        Assert.Equal("ok", result);
    }

    [Trait("Req", "S6")]
    [Fact(Timeout = 180_000)] // E-PJ-17 (bridge.js internal no. 12)
    public async Task E_PJ_17_editingstateschanged_reports_hasSelectedEditor_when_an_editor_is_selected_then_unselected()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        await page.EvaluateAsync("() => { window.__es = []; PDFViewerApplication.eventBus.on('editingstateschanged', e => window.__es.push(e.details?.hasSelectedEditor)); }");
        Assert.True(await page.EvaluateAsync<int>(InsertStamp).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken) >= 1);

        // Selected: a click on the editor.
        await page.Locator(".stampEditor").First.ClickAsync(new() { Force = true, Timeout = 10_000 });
        await page.WaitForFunctionAsync("() => window.__es.includes(true)", null, new() { Timeout = 20_000 });

        // Unselected: leaving the editing mode unselects every editor.
        await page.EvaluateAsync("() => PDFViewerApplication.eventBus.dispatch('switchannotationeditormode', { source: null, mode: 0 })");
        await page.WaitForFunctionAsync("() => { const i = window.__es.indexOf(true); return i >= 0 && window.__es.indexOf(false, i + 1) > i; }", null, new() { Timeout = 20_000 });

        var states = await page.EvaluateAsync<JsonElement>("() => window.__es");
        Assert.All(states.EnumerateArray(), s => Assert.True(s.ValueKind is JsonValueKind.True or JsonValueKind.False, "hasSelectedEditor is not a boolean: " + states));
    }
}

public class PreferencesE2ETests
{
    static string NewRoot() => Path.Combine(Path.GetTempPath(), "versopdf-e2e-prefs-" + Guid.NewGuid().ToString("N"));

    static JsonElement Settings(string root)
    {
        using var d = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "settings.json")));
        return d.RootElement.Clone();
    }

    static async Task CloseGracefullyAsync(AppHost app)
    {
        await app.CommandAsync("closeWindow");
        Assert.True(app.Process.WaitForExit(15_000), "application did not exit after closeWindow");
    }

    // F20 restores the session on a relaunch: a test that relaunches with the same data root and expects only its own files turns it
    // off first (merged into settings.json, which holds the last pages written by the first launch).
    static void DisableSessionRestore(string root)
    {
        var path = Path.Combine(root, "settings.json");
        var settings = File.Exists(path) ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject() : [];
        settings["restoreSession"] = false;
        File.WriteAllText(path, settings.ToJsonString());
    }

    [Trait("Req", "F11")]
    [Fact(Timeout = 180_000)] // viewer layout and annotation defaults survive a restart
    public async Task F11_view_and_tool_preferences_are_saved_at_close_and_restored()
    {
        var root = NewRoot();
        using var files = new TempFiles();
        try
        {
            var path = files.Pdf("three.pdf", "three-pages.pdf");
            await using (var app = await AppHost.LaunchAsync([path], dataRoot: root))
            {
                await app.WaitForTabAsync("Ready");
                var page = await app.GetPageAsync();
                await AppHost.WaitFirstCanvasAsync(page);
                await page.EvaluateAsync(@"() => {
                    const $ = id => document.getElementById(id);
                    $('scrollWrapped').click();
                    $('spreadOdd').click();
                    const z = $('scaleSelect'); z.value = 'page-fit'; z.dispatchEvent(new Event('change', { bubbles: true }));
                    const set = (id, v) => { const e = $(id); e.value = v; e.dispatchEvent(new Event('input', { bubbles: true })); e.dispatchEvent(new Event('change', { bubbles: true })); };
                    $('editorInkButton').click(); set('editorInkColor', '#12ab34'); set('editorInkThickness', '9'); $('editorInkButton').click();
                    $('editorFreeTextButton').click(); set('editorFreeTextFontSize', '33'); $('editorFreeTextButton').click();
                }").WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
                await page.WaitForTimeoutAsync(500);
                await CloseGracefullyAsync(app);
            }
            var prefs = Settings(root).GetProperty("preferences");
            Assert.Equal(2, prefs.GetProperty("scrollMode").GetInt32()); // wrapped: spread buttons are disabled in horizontal mode
            Assert.Equal(1, prefs.GetProperty("spreadMode").GetInt32());
            Assert.Equal("page-fit", prefs.GetProperty("defaultZoom").GetString());
            Assert.Equal("#12ab34", prefs.GetProperty("inkColor").GetString());
            Assert.Equal(9, prefs.GetProperty("inkThickness").GetInt32());
            Assert.Equal(33, prefs.GetProperty("freeTextSize").GetInt32());

            await using var again = await AppHost.LaunchAsync([path], dataRoot: root);
            await again.WaitForTabAsync("Ready");
            var p2 = await again.GetPageAsync();
            await AppHost.WaitFirstCanvasAsync(p2);
            Assert.Equal(2, await p2.EvaluateAsync<int>("PDFViewerApplication.pdfViewer.scrollMode"));
            Assert.Equal(1, await p2.EvaluateAsync<int>("PDFViewerApplication.pdfViewer.spreadMode"));
            Assert.Equal("page-fit", await p2.EvaluateAsync<string>("document.getElementById('scaleSelect').value"));
            var tools = await p2.EvaluateAsync<string>(@"() => {
                document.getElementById('editorInkButton').click();
                const ink = [document.getElementById('editorInkColor').value, document.getElementById('editorInkThickness').value].join();
                document.getElementById('editorInkButton').click();
                document.getElementById('editorFreeTextButton').click();
                const ft = document.getElementById('editorFreeTextFontSize').value;
                document.getElementById('editorFreeTextButton').click();
                return ink + '|' + ft;
            }");
            Assert.Equal("#12ab34,9|33", tools);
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

    [Trait("Req", "F11")]
    [Fact(Timeout = 180_000)] // reopening at the last page read; the key is the document fingerprint, not the path
    public async Task F11_document_reopens_at_the_last_page_read_whatever_its_path()
    {
        var root = NewRoot();
        using var files = new TempFiles();
        try
        {
            var first = files.Pdf("three.pdf", "three-pages.pdf");
            await using (var app = await AppHost.LaunchAsync([first], dataRoot: root, prepareDataRoot: DisableSessionRestore))
            {
                var s = await app.WaitForTabAsync("Ready");
                var fingerprint = s.GetProperty("tabs")[0].GetProperty("fingerprint").GetString()!;
                var page = await app.GetPageAsync();
                await AppHost.WaitFirstCanvasAsync(page);
                await page.EvaluateAsync("PDFViewerApplication.page = 3").WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                Assert.Equal(3, await page.EvaluateAsync<int>("PDFViewerApplication.pdfViewer.currentPageNumber"));
                await page.WaitForTimeoutAsync(500);
                await CloseGracefullyAsync(app);
                var entry = Assert.Single(Settings(root).GetProperty("lastPages").EnumerateArray(), e => e.GetProperty("fingerprint").GetString() == fingerprint);
                Assert.Equal(3, entry.GetProperty("page").GetInt32());
            }
            var copy = files.Pdf("renamed copy.pdf", "three-pages.pdf");          // same bytes, other name and folder entry
            await using var again = await AppHost.LaunchAsync([copy], dataRoot: root, prepareDataRoot: DisableSessionRestore);
            await again.WaitForTabAsync("Ready");
            var p2 = await again.GetPageAsync();
            await AppHost.WaitFirstCanvasAsync(p2);
            await again.WaitForStateAsync(_ => true, "settle");
            var sw = Stopwatch.StartNew();
            var current = 0;
            while (sw.Elapsed < TimeSpan.FromSeconds(10) && current != 3)
            {
                current = await p2.EvaluateAsync<int>("PDFViewerApplication.pdfViewer.currentPageNumber");
                if (current != 3) await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.Equal(3, current);

            // another document starts at page 1
            var other = files.Pdf("other.pdf", "simple-text.pdf");
            Assert.True(again.StartClient(other).WaitForExit(10_000));
            var s2 = await again.WaitForTabAsync("Ready", 2);
            var page2 = await again.GetPageByOriginAsync(s2.GetProperty("tabs")[1].GetProperty("origin").GetString()!);
            Assert.Equal(1, await page2.EvaluateAsync<int>("PDFViewerApplication.pdfViewer.currentPageNumber"));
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

// Browser process exit, unresponsive renderer, exception in a UI handler.
public class RecoveryTests
{
    [Trait("Req", "F2")]
    [Fact(Timeout = 180_000)] // E-CR-04
    public async Task E_CR_04_killing_the_browser_process_recreates_the_environment_and_reloads_every_tab()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("t0.pdf")]);
        await app.WaitForTabAsync("Ready");
        Assert.True(app.StartClient(files.Pdf("t1.pdf")).WaitForExit(10_000));
        var s0 = await app.WaitForTabAsync("Ready", 2);
        await app.CommandAsync("activateTab", new { index = 0 });
        await app.WaitForStateAsync(s => s.GetProperty("activeTab").GetInt32() == 0, "tab 0 active");
        await Edit.FreeTextAsync(await app.GetPageByOriginAsync(s0.GetProperty("tabs")[0].GetProperty("origin").GetString()!), "will be lost");
        await Edit.WaitDirtyAsync(app, true, 0);
        var oldBrowser = s0.GetProperty("browserPid").GetInt32();
        Process.GetProcessById(oldBrowser).Kill();

        var s = await app.WaitForStateAsync(x => x.GetProperty("browserPid").GetInt32() != oldBrowser
            && x.GetProperty("tabs").EnumerateArray().All(t => t.GetProperty("state").GetString() == "Ready" && t.GetProperty("reloads").GetInt32() >= 1), "environment recreated and tabs reloaded", 60_000);
        Assert.True(s.GetProperty("tabs")[0].GetProperty("changesLost").GetBoolean());
        Assert.False(s.GetProperty("tabs")[0].GetProperty("dirty").GetBoolean());
        Assert.False(s.GetProperty("tabs")[1].GetProperty("changesLost").GetBoolean());
        Assert.False(app.Process.HasExited);
        await app.ReconnectAsync();
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
    }

    [Trait("Req", "F2")]
    [Fact(Timeout = 180_000)] // E-CR-06 / U-CR-03 at application level
    public async Task E_CR_06_exception_in_a_ui_handler_is_logged_and_the_application_survives()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("t0.pdf")]);
        await app.WaitForTabAsync("Ready");
        await app.CommandAsync("throwInHandler");
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        Assert.False(app.Process.HasExited);
        var s = await app.WaitForTabAsync("Ready");   // still answers and the tab is intact
        Assert.Equal(1, s.GetProperty("windowCount").GetInt32());
        var logs = Directory.GetFiles(Path.Combine(app.DataRoot, "logs"), "*.log");
        Assert.NotEmpty(logs);
        var text = string.Concat(logs.Select(f =>
        {
            using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new StreamReader(fs).ReadToEnd();
        }));
        Assert.Contains("test: throwInHandler", text);
    }
}
