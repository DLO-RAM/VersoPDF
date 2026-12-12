using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Playwright;
using Xunit;

namespace VersoPdf.E2E;

// Reads a saved PDF with the published qpdf (artifacts/app/qpdf/qpdf.exe): the structure is checked on the file, not on what pdf.js shows.
internal static class Qpdf
{
    static string Exe => Path.Combine(Paths.AppDir, "qpdf", "qpdf.exe");

    static string Run(params string[] args)
    {
        Assert.True(File.Exists(Exe), Exe + " missing: run build.ps1 publish");
        var psi = new ProcessStartInfo(Exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        Assert.True(p.WaitForExit(30_000), "qpdf timed out");
        Assert.True(p.ExitCode is 0 or 3, $"qpdf exit {p.ExitCode}: {stderr.Result}");
        return stdout.Result;
    }

    public static void Check(string pdf) => Run("--check", pdf);

    // Every dictionary object of the file (stream dictionaries included).
    public static List<JsonElement> Dictionaries(string pdf)
    {
        using var doc = JsonDocument.Parse(Run("--json=2", "--json-key=qpdf", "--json-stream-data=none", pdf));
        var objects = doc.RootElement.GetProperty("qpdf")[1];
        var list = new List<JsonElement>();
        foreach (var o in objects.EnumerateObject().Where(o => o.Name.StartsWith("obj:", StringComparison.Ordinal)))
        {
            if (o.Value.TryGetProperty("stream", out var s) && s.TryGetProperty("dict", out var d))
                list.Add(d.Clone());
            else if (o.Value.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Object) list.Add(v.Clone());
        }
        return list;
    }

    public static string? Str(JsonElement dict, string key) => dict.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // qpdf JSON v2 prefixes text strings with "u:" (unicode) or "b:" (binary)
    public static string? Text(JsonElement dict, string key) => Str(dict, key) is { } s && s.StartsWith("u:", StringComparison.Ordinal) ? s[2..] : Str(dict, key);

    public static List<JsonElement> Annotations(string pdf, string subtype) =>
        Dictionaries(pdf).Where(d => Str(d, "/Subtype") == "/" + subtype && d.TryGetProperty("/Rect", out _)).ToList();

    public static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
}

// Drives pdf.js's own editor UI with renderer-level input (works in the hidden, off-screen window).
internal static class Edit
{
    static readonly TimeSpan Bound = TimeSpan.FromSeconds(20);

    public static async Task ClickToolbarAsync(IPage page, string id) =>
        await page.EvaluateAsync($"document.getElementById('{id}').click()").WaitAsync(Bound);

    static async Task<(float X, float Y, float W, float H)> PageBoxAsync(IPage page)
    {
        var el = await page.WaitForSelectorAsync("#viewer .page[data-page-number='1']");
        var b = await el!.BoundingBoxAsync();
        Assert.NotNull(b);
        return (b!.X, b.Y, b.Width, b.Height);
    }

    // Text typed in a free-text box. commit=false leaves the box in edition (caret inside), for E-F5-08.
    public static async Task FreeTextAsync(IPage page, string text, bool commit = true, float dx = 120, float dy = 150)
    {
        await AppHost.WaitFirstCanvasAsync(page);
        await ClickToolbarAsync(page, "editorFreeTextButton");
        // pdf.js switches the editor mode asynchronously: a click before the editor layer is enabled creates nothing.
        await page.WaitForFunctionAsync("() => !!document.querySelector('#viewer .page[data-page-number=\"1\"] .annotationEditorLayer:not(.disabled)')",
            null, new() { Timeout = 20_000 });
        var b = await PageBoxAsync(page);
        await page.Mouse.ClickAsync(b.X + dx, b.Y + dy);
        // pdf.js moves the new box in the DOM, then gives it the focus back, in two successive 0 ms timers: keys sent in between are lost.
        await page.EvaluateAsync("() => new Promise(r => setTimeout(() => setTimeout(r, 0), 0))");
        await page.WaitForFunctionAsync("() => document.activeElement?.isContentEditable === true && !!document.activeElement.closest('.freeTextEditor')", null, new() { Timeout = 20_000 });
        await page.Keyboard.TypeAsync(text);
        if (commit)
        {
            await page.Keyboard.PressAsync("Escape");
            await ClickToolbarAsync(page, "editorFreeTextButton"); // leave the tool
        }
    }

    public static async Task InkAsync(IPage page)
    {
        await AppHost.WaitFirstCanvasAsync(page);
        await ClickToolbarAsync(page, "editorInkButton");
        var b = await PageBoxAsync(page);
        await page.Mouse.MoveAsync(b.X + 100, b.Y + 300);
        await page.Mouse.DownAsync();
        for (var i = 1; i <= 12; i++) await page.Mouse.MoveAsync(b.X + 100 + i * 12, b.Y + 300 + (i % 3) * 15);
        await page.Mouse.UpAsync();
        await page.WaitForTimeoutAsync(300);
        await ClickToolbarAsync(page, "editorInkButton");
    }

    // Drag over the first text span of the page with the highlight tool on.
    public static async Task HighlightAsync(IPage page)
    {
        await AppHost.WaitFirstCanvasAsync(page);
        var span = page.Locator("#viewer .textLayer span").First;
        await span.WaitForAsync();
        await ClickToolbarAsync(page, "editorHighlightButton");
        var b = await span.BoundingBoxAsync();
        Assert.NotNull(b);
        var y = b!.Y + b.Height / 2;
        await page.Mouse.MoveAsync(b.X + 2, y);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(b.X + b.Width / 2, y, new() { Steps = 5 });
        await page.Mouse.MoveAsync(b.X + b.Width - 2, y, new() { Steps = 5 });
        await page.Mouse.UpAsync();
        await page.WaitForTimeoutAsync(300);
        await ClickToolbarAsync(page, "editorHighlightButton");
    }

    // Image through the paste path (the file chooser is deliberately unusable: bridge.js refuses file inputs).
    public static async Task PasteImageAsync(IPage page, int width = 60, int height = 30)
    {
        await AppHost.WaitFirstCanvasAsync(page);
        await page.EvaluateAsync("PDFViewerApplication.eventBus.dispatch('switchannotationeditormode', { source: null, mode: 13 })");
        await page.WaitForTimeoutAsync(300);
        await page.EvaluateAsync(@"async ([w, h]) => {
            const c = document.createElement('canvas'); c.width = w; c.height = h;
            const g = c.getContext('2d'); g.fillStyle = '#cc2200'; g.fillRect(0, 0, w, h); g.fillStyle = '#ffffff'; g.fillRect(5, 5, w / 2, h / 2);
            const blob = await new Promise(r => c.toBlob(r, 'image/png'));
            const dt = new DataTransfer(); dt.items.add(new File([blob], 'pasted.png', { type: 'image/png' }));
            (document.activeElement || document.body).dispatchEvent(new ClipboardEvent('paste', { clipboardData: dt, bubbles: true, cancelable: true }));
        }", new object[] { width, height });
        await page.WaitForTimeoutAsync(800);
        await page.EvaluateAsync("PDFViewerApplication.eventBus.dispatch('switchannotationeditormode', { source: null, mode: 0 })");
    }

    public static async Task WaitDirtyAsync(AppHost app, bool dirty, int tab = 0) =>
        await app.WaitForStateAsync(s => s.GetProperty("tabs")[tab].GetProperty("dirty").GetBoolean() == dirty, $"tab {tab} dirty={dirty}");

    public static bool HasPrompt(JsonElement state, string kind, string? code = null) =>
        state.GetProperty("prompts").EnumerateArray().Any(p => p.GetProperty("kind").GetString() == kind
            && (code == null || (p.TryGetProperty("code", out var c) && c.GetString() == code)));

    public static async Task WaitPromptAsync(AppHost app, string kind, string? code = null) =>
        await app.WaitForStateAsync(s => HasPrompt(s, kind, code), $"prompt {kind}/{code}");

    // Ctrl+S on the active tab, waiting until the host reports the tab clean again.
    public static async Task SaveCleanAsync(AppHost app, int tab = 0)
    {
        await app.CommandAsync("save");
        await WaitSavedAsync(app, tab);
    }

    // The page accepts editor gestures: it applied the host's last pagesPolicy and is not busy (a save makes it busy for a moment, F21).
    public static async Task WaitPageFreeAsync(AppHost app, IPage page, int tab = 0)
    {
        await S9.WaitPolicyAppliedAsync(app, tab);
        await page.WaitForFunctionAsync("() => document.documentElement.dataset.versoBusy !== 'true' && document.documentElement.dataset.versoPolicy === 'applied'",
            null, new() { Timeout = 20_000 });
    }

    // Not modified and no save in flight (the host may still be processing a `modified` the page sent before the save).
    public static async Task WaitSavedAsync(AppHost app, int tab = 0) =>
        await app.WaitForStateAsync(s => s.GetProperty("pendingSaves").GetInt32() == 0 && !s.GetProperty("tabs")[tab].GetProperty("dirty").GetBoolean(), $"tab {tab} saved (pendingSaves 0, not dirty)");
}
