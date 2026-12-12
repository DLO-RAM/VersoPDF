using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using VersoPdf.Facts;
using Xunit;

namespace VersoPdf.E2E;

// F19, F20, F21. Test-mode contract (control pipe):
//   state.signatureItems = [{file, label, isDefault}] ; state.signatures (names with extension) unchanged ; state.closedTabs = [path] (most recent first)
//   state.restoreSession = bool ; state.toolsMenu = [{id, text, checked, enabled}] (the first one has id "restoreSession") ; state.recycled = [path]
//   state.tabs[i].{pagesAltered: bool, pagesTools: {level, reason} | null (nothing received yet), workingCopy: bool, signedPagesAcknowledged: bool,
//                  banner: also pagesUnsaved | pagesLocked}
//   state.toolbar[i] = {id, text, enabled} as before ("sign" is disabled while pages are unsaved)
//   commands: manageSignatures (opens the dialog through IUserPrompt.ManageSignatures; the scripted prompt consumes the queued answers
//             "rename <i>", "delete <i>", "default <i>", "close", and the nested questions (new name, confirmation) take the following answers:
//             a text for a name, "Yes" / "No" for a confirmation), reopenClosedTab, toolsMenu {id}, signMenu {id: "signature:<i>"|"add"|"manage"},
//             signButton, bannerAction {index, action: "save"|"undoPages"|"flatten"|"dismiss"} (the buttons of the pagesUnsaved / pagesLocked banners)  (assumed)
//   inspectMenu {id: "sign"} items gain "checked"; its non-separator items are the signatures (labels) then "Add signature image..." and "Manage signatures..."
//   Prompt kinds: signatureNameInvalid, signatureDelete, signatureRename (the text box), sessionMissing, signedPages, pagesConflict, insertPasswordProtected,
//   insertAnnotated, insertCheckFailed, plus the existing openFile / saveFile / saveAttachment / flattenWarning / confirmClose.
//   Recycling goes to a RecordingRecycleBin that moves the file to a folder of the test mode (never the user's real Recycle Bin).
// Every test uses its own --data-root and its own temporary copies of the fixtures; nothing reads or writes %APPDATA%\VersoPDF or %LOCALAPPDATA%\VersoPDF.
internal static class S9
{
    public static JsonElement Tab(JsonElement state, int index = 0) => state.GetProperty("tabs")[index];
    // numPages is null while a tab is loading or reloading.
    public static int? NumPages(JsonElement state, int index = 0) =>
        Tab(state, index).TryGetProperty("numPages", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : null;

    public static string TabState(JsonElement state, int index = 0) => Tab(state, index).GetProperty("state").GetString()!;

    // F20: the restored tabs of a session are Pending (no WebView2, file not read) until activated; the active one and the startup files load.
    public static async Task<JsonElement> WaitRestoredAsync(AppHost app, int count, int timeoutMs = 30_000) =>
        await app.WaitForStateAsync(s => TabCount(s) == count && s.GetProperty("tabs").EnumerateArray().All(t => t.GetProperty("state").GetString() is "Ready" or "Pending"),
            $"{count} tabs, each Ready or Pending", timeoutMs);

    // The page confirmed the last pagesPolicy it was sent since it loaded (getState.tabs[i].pagesPolicyApplied, F21): the wait before a gesture.
    public static async Task WaitPolicyAppliedAsync(AppHost app, int tab = 0, int timeoutMs = 20_000) =>
        await app.WaitForStateAsync(s => TabCount(s) > tab && Tab(s, tab).TryGetProperty("pagesPolicyApplied", out var a) && a.ValueKind == JsonValueKind.True, $"pagesPolicyApplied on tab {tab}", timeoutMs);

    public static int TabCount(JsonElement state) => state.GetProperty("tabs").GetArrayLength();
    public static int Active(JsonElement state) => state.GetProperty("activeTab").GetInt32();
    public static string[] TabPaths(JsonElement state) => [.. state.GetProperty("tabs").EnumerateArray().Select(t => t.GetProperty("path").GetString()!)];
    public static string[] Names(JsonElement state) => [.. TabPaths(state).Select(Path.GetFileName)!];

    // (level, reason) of the last pagesTools message of the tab; null when none was received yet.
    public static (string Level, string Reason)? Tools(JsonElement state, int tab = 0) =>
        Tab(state, tab).TryGetProperty("pagesTools", out var t) && t.ValueKind == JsonValueKind.Object
            ? (t.GetProperty("level").GetString()!, t.GetProperty("reason").GetString()!)
            : null;

    public static async Task WaitToolsAsync(AppHost app, string level, string reason, int tab = 0, int timeoutMs = 20_000) =>
        await app.WaitForStateAsync(s => Tools(s, tab) == (level, reason), $"pagesTools {level}/{reason} on tab {tab}", timeoutMs);

    public static string Banner(JsonElement state, int tab = 0) => Tab(state, tab).GetProperty("banner").GetString()!;

    public static int Prompts(JsonElement state, string kind) =>
        state.GetProperty("prompts").EnumerateArray().Count(p => p.GetProperty("kind").GetString() == kind);

    public static JsonElement LastPrompt(JsonElement state, string kind) =>
        state.GetProperty("prompts").EnumerateArray().Last(p => p.GetProperty("kind").GetString() == kind);

    public static string NewRoot() => Path.Combine(Path.GetTempPath(), "versopdf-e2e-s9-" + Guid.NewGuid().ToString("N"));

    public static void DeleteRoot(string root)
    {
        try
        {
            Directory.Delete(root, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // settings.json of an isolated data root; null when absent.
    public static JsonObject? Settings(string root)
    {
        var path = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(root);
        return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))!.AsObject() : null;
    }

    // Merges the keys into the data root's settings.json before a launch (never the real settings: the root is the test's own).
    public static void WriteSettings(string root, JsonObject keys)
    {
        var path = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(root);
        var settings = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))!.AsObject() : [];
        foreach (var (key, value) in keys.ToArray())
        {
            keys.Remove(key);
            settings[key] = value;
        }
        File.WriteAllText(path, settings.ToJsonString());
    }

    public static async Task WaitSettingsAsync(string root, Func<JsonObject?, bool> predicate, string what, int timeoutMs = 10_000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try
            {
                if (predicate(Settings(root))) return;
            }
            catch (IOException) { }
            catch (System.Text.Json.JsonException) { }
            await Task.Delay(100);
        }
        Assert.Fail("timed out waiting for settings.json: " + what + "\n" + (File.Exists(Path.Combine(root, "settings.json")) ? File.ReadAllText(Path.Combine(root, "settings.json")) : "(absent)"));
    }

    public static async Task CloseGracefullyAsync(AppHost app)
    {
        await app.CommandAsync("closeWindow");
        Assert.True(app.Process.WaitForExit(20_000), "application did not exit after closeWindow");
    }

    public static string[] SessionFiles(JsonObject? settings) =>
        settings?["session"]?["files"] is JsonArray a ? [.. a.Select(n => n!.GetValue<string>())] : [];

    // A one-pixel-wide PNG would do for the host; a real 600 x 200 image is made by mutool like E-F7-01 (true size, transparent-free).
    public static string MakeSignaturePng(string folder, string name)
    {
        var png = Path.Combine(folder, name);
        PdfFacts.Run(PdfFacts.MutoolExe, "draw", "-r", "72", "-o", png, Paths.Fixture("signature-source.pdf"));
        Assert.True(File.Exists(png));
        return png;
    }

    // A second, different image (the PNG of another page size), so that "which signature was inserted" can be told by its bytes.
    public static string MakeOtherSignaturePng(string folder, string name)
    {
        var png = Path.Combine(folder, name);
        PdfFacts.Run(PdfFacts.MutoolExe, "draw", "-r", "36", "-o", png, Paths.Fixture("signature-source.pdf"));
        Assert.True(File.Exists(png));
        return png;
    }
}

// The page panel (thumbnails) of one tab, driven with real mouse and keyboard events at renderer level, like the pdf.js user.
internal sealed class Panel(IPage page)
{
    public IPage Page { get; } = page;

    public static async Task<Panel> OfAsync(AppHost app, int tab)
    {
        var origin = (await app.GetStateAsync()).GetProperty("tabs")[tab].GetProperty("origin").GetString()!;
        var page = await app.GetPageByOriginAsync(origin);
        await AppHost.WaitFirstCanvasAsync(page);
        await page.WaitForSelectorAsync("#thumbnailsView .thumbnail", new() { State = WaitForSelectorState.Attached, Timeout = 20_000 });
        return new Panel(page);
    }

    public Task<int> ThumbCountAsync() => Page.EvaluateAsync<int>("() => document.querySelectorAll('#thumbnailsView .thumbnail').length");

    // pagesMapper.getMapping() (usage no. 17): the source page of every position, or null when nothing changed.
    public async Task<int[]?> MappingAsync() => await Page.EvaluateAsync<int[]?>(
        "() => { const m = PDFViewerApplication.pdfDocument?.pagesMapper?.getMapping?.(); return m ? Array.from(m) : null; }");

    public async Task WaitMappingAsync(int[] expected, int timeoutMs = 10_000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int[]? last = null;
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            last = await MappingAsync();
            if (last != null && last.SequenceEqual(expected)) return;
            await Task.Delay(100);
        }
        Assert.Fail($"mapping never became [{string.Join(",", expected)}]; last: {(last == null ? "null" : "[" + string.Join(",", last) + "]")}");
    }

    // Time for a refused gesture to have had its effect (there is nothing to wait for), then the mapping must still be null.
    public async Task AssertMappingUnchangedAsync()
    {
        await Page.WaitForTimeoutAsync(700);
        Assert.Null(await MappingAsync());
    }

    public Task<bool> IsCheckedAsync(int position) =>
        Page.EvaluateAsync<bool>($"() => document.querySelector(\"#thumbnailsView .thumbnail[page-number='{position}'] > input[type=checkbox]\")?.checked === true");

    public async Task<int[]> CheckedPositionsAsync() => await Page.EvaluateAsync<int[]>(
        "() => [...document.querySelectorAll('#thumbnailsView .thumbnail > input[type=checkbox]:checked')].map(c => parseInt(c.parentElement.getAttribute('page-number'), 10))");

    public async Task<string> ColorAsync(string selector, string property) => await Page.EvaluateAsync<string>(
        "([s, p]) => getComputedStyle(document.querySelector(s))[p]", new object[] { selector, property });

    public async Task<int> StampEditorsAsync() => await Page.EvaluateAsync<int>("() => document.querySelectorAll('.stampEditor').length");

    public async Task<int> EditorModeAsync() => await Page.EvaluateAsync<int>(
        "() => PDFViewerApplication.pdfViewer.annotationEditorMode");

    public async Task CheckAsync(int position) =>
        await Page.Locator($"#thumbnailsView .thumbnail[page-number='{position}'] > input[type=checkbox]").ClickAsync(new() { Force = true, Timeout = 10_000 });

    public async Task ClickManageAsync() =>
        await Page.Locator("#viewsManagerStatusActionButton").ClickAsync(new() { Force = true, Timeout = 10_000 });

    public async Task ClickManageItemAsync(string itemId)
    {
        await ClickManageAsync();
        await Page.Locator("#" + itemId).ClickAsync(new() { Force = true, Timeout = 10_000 });
    }

    // Opens the Manage menu and clicks the item when the menu really opened; false when it did not (a refused menu has no visible items).
    public async Task<bool> TryClickManageItemAsync(string itemId)
    {
        await ClickManageAsync();
        await Page.WaitForTimeoutAsync(400);
        var item = Page.Locator("#" + itemId);
        if (!await item.IsVisibleAsync()) return false;
        await item.ClickAsync(new() { Force = true, Timeout = 10_000 });
        return true;
    }

    public async Task DeletePageAsync(int position)
    {
        await CheckAsync(position);
        await ClickManageItemAsync("viewsManagerStatusActionDelete");
    }

    // Drags the thumbnail at `from` so that it is dropped just before (moving up) or just after (moving down) the one at `to`
    // (positions at the time of the gesture). pdf.js picks the slot from the centre of the dragged image, not from the pointer, and it
    // refuses moves that would take the image out of the panel: the pointer is moved in small steps while the drag marker is read.
    public async Task DragAsync(int from, int to, bool mustSucceed = true)
    {
        var source = await Page.Locator($"#thumbnailsView .thumbnail[page-number='{from}'] .thumbnailImageContainer").BoundingBoxAsync();
        Assert.NotNull(source);
        var x = source!.X + source.Width / 2;
        var y = source.Y + source.Height / 2;
        var direction = to < from ? -1 : 1;
        await Page.Mouse.MoveAsync(x, y);
        await Page.Mouse.DownAsync();
        await Page.Mouse.MoveAsync(x + 6, y + direction * 6);                      // beyond the 5 px threshold of pdf.js
        y += direction * 6;
        const string SlotIsRight = @"([from, to]) => {
            const marker = document.querySelector('#thumbnailsView .dragMarker');
            if (!marker) return false;
            const at = parseFloat(getComputedStyle(marker).translate.split(' ')[1]);
            const thumb = n => document.querySelector(`#thumbnailsView .thumbnail[page-number='${n}']`);
            const t = thumb(to);
            if (to < from) {
                const prev = thumb(to - 1);
                return at <= t.offsetTop + 2 && (!prev || at > prev.offsetTop + prev.offsetHeight / 2);
            }
            const next = thumb(to + 1);
            return at >= t.offsetTop + t.offsetHeight / 2 && (!next || at < next.offsetTop + next.offsetHeight / 2);
        }";
        var found = false;
        for (var i = 0; i < (mustSucceed ? 400 : 25) && !found; i++)
        {
            found = await Page.EvaluateAsync<bool>(SlotIsRight, new object[] { from, to });
            if (found) break;
            y += direction * 3;
            await Page.Mouse.MoveAsync(x + 6, y);
        }
        if (mustSucceed) Assert.True(found, $"pdf.js never offered the slot for moving page {from} to position {to}");   // mustSucceed: false = a gesture the host refuses, no marker
        await Page.Mouse.UpAsync();
        await Page.WaitForTimeoutAsync(400);
    }

    // Copies the checked page, then clicks the paste button after position `pasteAfter` (0 = before the first page; N+1 buttons for N pages).
    public async Task CopyAndPasteAsync(int copyPosition, int pasteAfter)
    {
        await CheckAsync(copyPosition);
        await Page.WaitForFunctionAsync(
            $"() => document.querySelector(\"#thumbnailsView .thumbnail[page-number='{copyPosition}'] > input[type=checkbox]\")?.checked === true",
            null, new() { Timeout = 10_000 });
        await ClickManageAsync();
        var copy = Page.Locator("#viewsManagerStatusActionCopy");
        await copy.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 10_000 });   // the menu is open
        await copy.ClickAsync(new() { Force = true, Timeout = 10_000 });
        var paste = Page.Locator("#thumbnailsView .thumbnailPasteButton").Nth(pasteAfter);
        await paste.WaitForAsync(new() { State = WaitForSelectorState.Attached, Timeout = 10_000 });  // the copy put the page panel in paste mode
        // pdf.js inserts the buttons empty; their text, translated a moment later, makes them taller and moves them.
        await Page.WaitForFunctionAsync("() => [...document.querySelectorAll('#thumbnailsView .thumbnailPasteButton')].every(b => b.textContent.trim() !== '')", null, new() { Timeout = 10_000 });
        await paste.ClickAsync(new() { Force = true, Timeout = 10_000 });
    }

    // The reference gestures: delete page 3, put page 5 first, copy page 4 to the end -> source pages 5,1,2,4,4.
    public async Task DoScenarioS1Async()
    {
        await DeletePageAsync(3);
        await WaitMappingAsync([1, 2, 4, 5]);
        await DragAsync(4, 1);
        await WaitMappingAsync([5, 1, 2, 4]);
        await CopyAndPasteAsync(4, 4);
        await WaitMappingAsync([5, 1, 2, 4, 4]);
    }

    public async Task FocusFieldAndTypeAsync(string text, int pageNumber = 2)
    {
        await Page.EvaluateAsync($"PDFViewerApplication.page = {pageNumber}");
        var field = Page.Locator($".page[data-page-number='{pageNumber}'] .annotationLayer input").First;
        await field.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 20_000 });
        await field.ClickAsync(new() { Force = true });
        await Page.Keyboard.PressAsync("Control+A");
        await Page.Keyboard.TypeAsync(text);
        await Page.Keyboard.PressAsync("Tab");
    }

    public async Task<string> FieldValueAsync(int pageNumber = 2) => await Page.EvaluateAsync<string>(
        $"() => document.querySelector(\".page[data-page-number='{pageNumber}'] .annotationLayer input\")?.value ?? ''");

    // A drop of files over an element of the page (CDP drag, as E-F12).
    public async Task DropFilesOnAsync(string selector, params string[] files)
    {
        var box = await Page.Locator(selector).First.BoundingBoxAsync();
        Assert.NotNull(box);
        var x = box!.X + box.Width / 2;
        var y = box.Y + Math.Min(box.Height / 2, 200);
        var cdp = await Page.Context.NewCDPSessionAsync(Page);
        try
        {
            foreach (var type in new[] { "dragEnter", "dragOver", "drop" })
                await cdp.SendAsync("Input.dispatchDragEvent", new Dictionary<string, object>
                {
                    ["type"] = type, ["x"] = x, ["y"] = y,
                    ["data"] = new Dictionary<string, object> { ["items"] = Array.Empty<object>(), ["files"] = files, ["dragOperationsMask"] = 1 },
                });
        }
        finally
        {
            await cdp.DetachAsync();
        }
    }

    // Editor tool `mode` on, click the first editor matching the selector, Delete, tool off: the editor is gone.
    public async Task DeleteEditorAsync(int mode, string selector)
    {
        await Page.EvaluateAsync($"PDFViewerApplication.eventBus.dispatch('switchannotationeditormode', {{ source: null, mode: {mode} }})");
        var editor = Page.Locator(selector).First;
        await editor.WaitForAsync(new() { Timeout = 20_000 });
        await editor.ClickAsync();
        await Page.Keyboard.PressAsync("Delete");
        await Page.WaitForFunctionAsync($"() => document.querySelectorAll({System.Text.Json.JsonSerializer.Serialize(selector)}).length === 0");
        await Page.EvaluateAsync("PDFViewerApplication.eventBus.dispatch('switchannotationeditormode', { source: null, mode: 0 })");
    }

    // Waits for the page to be ready again after the host reloaded the tab (a save of pages, an insertion, an undo).
    public async Task WaitReloadedAsync(AppHost app, int tab, int reloadsBefore)
    {
        await app.WaitForStateAsync(s => S9.Tab(s, tab).GetProperty("reloads").GetInt32() > reloadsBefore && S9.Tab(s, tab).GetProperty("state").GetString() == "Ready", "tab reloaded");
        await AppHost.WaitFirstCanvasAsync(Page);
        await Page.WaitForSelectorAsync("#thumbnailsView .thumbnail", new() { State = WaitForSelectorState.Attached, Timeout = 20_000 });
        await S9.WaitPolicyAppliedAsync(app, tab);
    }
}

// One tab on a fixture with the page panel open on its thumbnails, in an isolated data root with session restoration off.
internal sealed class PagesEnv : IAsyncDisposable
{
    public required TempFiles Files { get; init; }
    public required string Root { get; init; }
    public required AppHost App { get; init; }
    public required Panel Panel { get; init; }
    public required string DocPath { get; init; }
    public IPage Page => Panel.Page;
    public string Dir => Files.Dir;
    public string Output(string name) => Path.Combine(Files.Dir, name);

    // fixture: file name of tests/fixtures; the copy is named like the fixture (the export dialog suggests "<name> (pages).pdf").
    // transformDoc: receives the copy's path before the launch and may replace the file (an encrypted or signed variant made by qpdf).
    public static async Task<PagesEnv> OpenAsync(string fixture = "pages-plain.pdf", Action<string>? transformDoc = null, string? docName = null)
    {
        var files = new TempFiles();
        var root = S9.NewRoot();
        AppHost? app = null;
        try
        {
            var doc = files.Pdf(docName ?? fixture, fixture);
            transformDoc?.Invoke(doc);
            app = await AppHost.LaunchAsync([doc], dataRoot: root, prepareDataRoot: r =>
                S9.WriteSettings(r, new JsonObject { ["restoreSession"] = false, ["preferences"] = new JsonObject { ["sidebarView"] = 1 } }));
            await app.WaitForTabAsync("Ready");
            var panel = await Panel.OfAsync(app, 0);
            await S9.WaitPolicyAppliedAsync(app);
            return new PagesEnv { Files = files, Root = root, App = app, Panel = panel, DocPath = doc };
        }
        catch
        {
            if (app != null) await app.DisposeAsync();
            files.Dispose();
            S9.DeleteRoot(root);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        Files.Dispose();
        S9.DeleteRoot(Root);
    }

    // The host's own signature image (E-F7-01 pattern), then its insertion in the document, unsaved.
    public async Task InsertSignatureUnsavedAsync(string png)
    {
        await App.AnswerNextPromptAsync(png);
        await App.CommandAsync("addSignature");
        await App.WaitForStateAsync(s => s.GetProperty("signatures").GetArrayLength() == 1, "signature listed");
        await App.CommandAsync("insertSignature", new { index = 0 });
        await Edit.WaitDirtyAsync(App, true);
        await Page.WaitForSelectorAsync(".stampEditor", new() { State = WaitForSelectorState.Attached, Timeout = 20_000 });
    }

    public async Task<int> ReloadsAsync(int tab = 0) => S9.Tab(await App.GetStateAsync(), tab).GetProperty("reloads").GetInt32();

    // Runs qpdf (the published copy) for the setup of a variant file.
    public static void MakeVariant(params string[] qpdfArgs)
    {
        var run = PdfFacts.Run(PdfFacts.QpdfExe, qpdfArgs);
        Assert.True(run.Code is 0 or 3, run.Err);
    }
}
