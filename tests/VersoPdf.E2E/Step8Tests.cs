using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Playwright;
using Xunit;

namespace VersoPdf.E2E;

// F18 "Graphite". Test-mode contract (control pipe):
//   command snapshot {path}   : the form's client area drawn with DrawToBitmap, PNG written at `path` (chosen by the test)
//   getState.tabs[i].webViewBackground : "#rrggbb" (WebView2.DefaultBackgroundColor)
//   getState.toolbar          : [{id, text, enabled}] in this order: file, open, save, saveAs, sign, flatten, tools
//                               (the existing buttons stay; the mockup's removal of Open/Save/Save As is not applied)
// Token values are those of Theme/Graphite.cs (F18), FieldBorder = #6b6f78. Pixels are compared with a small tolerance.
internal static class Graphite
{
    public static readonly Color Title = Color.FromArgb(0x1c, 0x1d, 0x20);
    public static readonly Color Bar = Color.FromArgb(0x1c, 0x1d, 0x20);
    public static readonly Color Tab = Color.FromArgb(0x24, 0x26, 0x2a);
    public static readonly Color TabActive = Color.FromArgb(0x30, 0x32, 0x37);
    public static readonly Color Accent = Color.FromArgb(0xe0, 0xa8, 0x5c);
    public static readonly Color Canvas = Color.FromArgb(0x14, 0x15, 0x17);
    public static readonly Color PdfBar = Color.FromArgb(0x26, 0x28, 0x2c);
    public static readonly Color MenuSurface = Color.FromArgb(0x2b, 0x2d, 0x31);
    public static readonly Color Side =Color.FromArgb(0x1c, 0x1d, 0x20);
    public static readonly Color Field = Color.FromArgb(0x1c, 0x1d, 0x20);
    public static readonly Color FieldBorder = Color.FromArgb(0x6b, 0x6f, 0x78);

    public static string Hex(Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";

    public static bool Near(Color a, Color b, int tolerance) =>
        Math.Abs(a.R - b.R) <= tolerance && Math.Abs(a.G - b.G) <= tolerance && Math.Abs(a.B - b.B) <= tolerance;

    public static void AssertNear(Color expected, Color actual, string what, int tolerance = 6) =>
        Assert.True(Near(expected, actual, tolerance), $"{what}: expected {Hex(expected)}, got {Hex(actual)}");
}

internal static class Shots
{
    public static async Task<Bitmap> SnapshotAsync(AppHost app, string dir)
    {
        var path = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".png");
        await app.CommandAsync("snapshot", new { path });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!File.Exists(path) && sw.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(100);
        Assert.True(File.Exists(path), "the snapshot file was not written");
        await Task.Delay(200);
        return new Bitmap(new MemoryStream(File.ReadAllBytes(path)));
    }

    // Number of pixels of the row within the colour (tolerance per channel).
    public static int RowCount(Bitmap b, int y, Color c, int tolerance, int fromX = 0)
    {
        var n = 0;
        for (var x = fromX; x < b.Width; x++) if (Graphite.Near(b.GetPixel(x, y), c, tolerance)) n++;
        return n;
    }

    // Vertical runs of rows (within the first maxY) that hold at least minPixels of the colour: (first row, last row).
    public static List<(int From, int To)> Runs(Bitmap b, Color c, int tolerance, int minPixels, int maxY)
    {
        var runs = new List<(int, int)>();
        int? start = null;
        for (var y = 0; y <= Math.Min(maxY, b.Height - 1); y++)
        {
            var hit = RowCount(b, y, c, tolerance) >= minPixels;
            if (hit && start == null) start = y;
            if (!hit && start != null)
            {
                runs.Add((start.Value, y - 1));
                start = null;
            }
        }
        if (start != null) runs.Add((start.Value, Math.Min(maxY, b.Height - 1)));
        return runs;
    }
}

public class ThemeTests
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    static async Task<IntPtr> WindowHandleAsync(AppHost app)
    {
        for (var i = 0; i < 100; i++)
        {
            app.Process.Refresh();
            if (app.Process.MainWindowHandle != IntPtr.Zero) return app.Process.MainWindowHandle;
            await Task.Delay(100);
        }
        Assert.Fail("no main window handle");
        return IntPtr.Zero;
    }

    [Trait("Req", "F18")]
    [Fact(Timeout = 180_000)] // E-F18-01
    public async Task E_F18_01_the_title_bar_is_dark()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        var hwnd = await WindowHandleAsync(app);

        Assert.Equal(0, DwmGetWindowAttribute(hwnd, 20, out var immersive, sizeof(int))); // DWMWA_USE_IMMERSIVE_DARK_MODE
        Assert.Equal(1, immersive);

        if (Environment.OSVersion.Version.Build < 22000) return; // exact caption colours need Windows 11
        Assert.True(GetWindowRect(hwnd, out var r));
        using var bitmap = new Bitmap(r.Right - r.Left, r.Bottom - r.Top);
        using (var g = Graphics.FromImage(bitmap))
        {
            var hdc = g.GetHdc();
            try
            {
                Assert.True(PrintWindow(hwnd, hdc, 2)); // PW_RENDERFULLCONTENT
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }
        Graphite.AssertNear(Graphite.Title, bitmap.GetPixel(bitmap.Width / 2, 12), "title bar", tolerance: 2);
    }

    [Trait("Req", "F18")]
    [Fact(Timeout = 180_000)] // E-F18-02 (toolbar, tab strip, tabs)
    public async Task E_F18_02_toolbar_sign_button_tab_strip_and_tabs_use_the_tokens()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        Assert.True(app.StartClient(files.Pdf("b.pdf")).WaitForExit(10_000));
        await app.WaitForTabAsync("Ready", 2);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        using var shot = await Shots.SnapshotAsync(app, files.Dir);

        Graphite.AssertNear(Graphite.Bar, shot.GetPixel(shot.Width - 30, 10), "toolbar background right of the buttons", 3);

        // Sign: a tall block of the accent colour in the toolbar; the active tab's line is a thin run of the same colour below it.
        var runs = Shots.Runs(shot, Graphite.Accent, 6, 20, 120);
        Assert.Contains(runs, r => r.To - r.From + 1 >= 10);
        var line = Assert.Single(runs, r => r.To - r.From + 1 <= 6);

        // Active tab: rows holding a wide span of the active-tab colour (the text of Sign has the same colour but is narrow).
        var body = Shots.Runs(shot, Graphite.TabActive, 2, 70, 120).Where(r => r.From >= line.From).ToList();
        Assert.NotEmpty(body);
        var (first, last) = (body[0].From, body[0].To);
        var middle = (first + last) / 2;
        Assert.True(Shots.RowCount(shot, middle, Graphite.Tab, 3) >= 70, "the inactive tab must be #24262a");
        Graphite.AssertNear(Graphite.Title, shot.GetPixel(shot.Width - 30, middle), "tab strip background", 3);
        var centre = Enumerable.Range(0, shot.Width).First(x => Graphite.Near(shot.GetPixel(x, middle), Graphite.TabActive, 2)) + 40;
        Assert.Contains(Enumerable.Range(Math.Max(0, first - 6), 8), y => Graphite.Near(shot.GetPixel(centre, y), Graphite.Accent, 6)); // the 2 px accent line
    }

    [Trait("Req", "F18")]
    [Fact(Timeout = 180_000)] // E-F18-02 (empty window)
    public async Task E_F18_02_the_empty_window_is_canvas_colored()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([]);
        await app.WaitForStateAsync(s => s.GetProperty("windowCount").GetInt32() == 1, "window");
        await Task.Delay(500, TestContext.Current.CancellationToken);
        using var shot = await Shots.SnapshotAsync(app, files.Dir);
        Graphite.AssertNear(Graphite.Canvas, shot.GetPixel(shot.Width - 60, shot.Height - 60), "empty window", 3);
    }

    [Trait("Req", "F18")]
    [Fact(Timeout = 240_000)] // E-F18-02 (banner)
    public async Task E_F18_02_a_banner_uses_the_tab_color()
    {
        using var files = new TempFiles();
        var empty = Path.Combine(files.Dir, "no-qpdf");
        Directory.CreateDirectory(empty);
        await using var app = await AppHost.LaunchAsync([files.Pdf("doc.pdf")], extraArgs: [$"--qpdf-dir={empty}"]);
        await app.WaitForTabAsync("Ready");
        await Edit.FreeTextAsync(await app.GetPageAsync(), "banner");
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        await app.WaitForStateAsync(s => S7.Banner(s) == "saveNotCleaned", "banner shown");
        await Task.Delay(500, TestContext.Current.CancellationToken);
        using var shot = await Shots.SnapshotAsync(app, files.Dir);

        var wide = Enumerable.Range(30, Math.Max(0, shot.Height - 30)).Where(y => Shots.RowCount(shot, y, Graphite.Tab, 3) >= shot.Width / 2).ToList();
        Assert.NotEmpty(wide); // a banner row: more than half of the row is #24262a
    }

    [Trait("Req", "F18")]
    [Fact(Timeout = 180_000)] // E-F18-03
    public async Task E_F18_03_pdfjs_uses_the_dark_theme_and_keeps_white_pages()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        var cdp = await page.Context.NewCDPSessionAsync(page);
        var issues = new List<string>();
        cdp.Event("Audits.issueAdded").OnEvent += (_, e) =>
        {
            if (e?.GetProperty("issue").GetProperty("code").GetString() == "ContentSecurityPolicyIssue") issues.Add(e.Value.ToString());
        };
        await cdp.SendAsync("Audits.enable");

        Assert.Equal(2, await page.EvaluateAsync<int>("() => PDFViewerApplicationOptions.get('viewerCssTheme')"));
        Assert.Equal("dark", await page.EvaluateAsync<string>("() => getComputedStyle(document.documentElement).colorScheme"));

        const string Background = @"(sel) => {
            let el = document.querySelector(sel);
            while (el) {
                const m = getComputedStyle(el).backgroundColor.match(/rgba?\(([^)]+)\)/);
                if (m) {
                    const p = m[1].split(/[ ,\/]+/).map(Number);
                    if (p.length < 4 || p[3] !== 0) return '#' + p.slice(0, 3).map(v => Math.round(v).toString(16).padStart(2, '0')).join('');
                }
                el = el.parentElement;
            }
            return null;
        }";
        Assert.Equal(Graphite.Hex(Graphite.PdfBar), await page.EvaluateAsync<string>(Background, "#toolbarContainer"));
        Assert.Equal(Graphite.Hex(Graphite.Canvas), await page.EvaluateAsync<string>(Background, "#viewerContainer"));

        await page.EvaluateAsync("() => document.getElementById('viewsManagerToggleButton').click()");
        await page.WaitForTimeoutAsync(500);
        Assert.Equal(Graphite.Hex(Graphite.Side), await page.EvaluateAsync<string>(Background, "#viewsManager"));
        await page.EvaluateAsync("() => document.getElementById('viewFindButton').click()");
        await page.WaitForTimeoutAsync(300);
        Assert.Equal(Graphite.Hex(Graphite.PdfBar), await page.EvaluateAsync<string>(Background, "#findbar"));
        await page.EvaluateAsync("() => document.getElementById('secondaryToolbarToggleButton').click()");
        await page.WaitForTimeoutAsync(300);
        Assert.Equal(Graphite.Hex(Graphite.MenuSurface), await page.EvaluateAsync<string>(Background, "#secondaryToolbar"));

        Assert.Equal(Graphite.Hex(Graphite.Field), await page.EvaluateAsync<string>(Background, "#pageNumber"));
        var border = await page.EvaluateAsync<string>("() => { const c = getComputedStyle(document.getElementById('pageNumber')).borderTopColor.match(/\\d+/g).map(Number); return '#' + c.slice(0, 3).map(v => v.toString(16).padStart(2, '0')).join(''); }");
        Assert.Equal(Graphite.Hex(Graphite.FieldBorder), border);

        // The page itself stays white: a pixel of the page-1 canvas in an area without text.
        var pixel = await page.EvaluateAsync<int[]>(@"() => {
            const c = document.querySelector('#viewer .page[data-page-number=""1""] canvas');
            const d = c.getContext('2d').getImageData(Math.floor(c.width * 0.9), Math.floor(c.height * 0.9), 1, 1).data;
            return [d[0], d[1], d[2]];
        }");
        Assert.Equal([255, 255, 255], pixel);

        await page.WaitForTimeoutAsync(500);
        Assert.Empty(issues);
    }

    [Trait("Req", "F18")]
    [Fact(Timeout = 180_000)] // E-F18-04
    public async Task E_F18_04_the_web_view_background_is_the_canvas_color()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        var s = await app.WaitForTabAsync("Ready");
        Assert.Equal(Graphite.Hex(Graphite.Canvas), s.GetProperty("tabs")[0].GetProperty("webViewBackground").GetString());
    }

    [Trait("Req", "F18")]
    [Fact(Timeout = 180_000)] // E-F18-05
    public async Task E_F18_05_the_toolbar_keeps_its_buttons_in_this_order()
    {
        await using var app = await AppHost.LaunchAsync([]);
        var s = await app.WaitForStateAsync(x => x.GetProperty("windowCount").GetInt32() == 1, "window");
        var items = s.GetProperty("toolbar").EnumerateArray().ToList();
        Assert.Equal(["file", "open", "save", "saveAs", "sign", "flatten", "tools"], items.Select(i => i.GetProperty("id").GetString()!).ToArray());
        Assert.All(items, i => Assert.False(string.IsNullOrWhiteSpace(i.GetProperty("text").GetString())));
        Assert.All(items, i => Assert.True(i.GetProperty("enabled").ValueKind is JsonValueKind.True or JsonValueKind.False));
        Assert.True(items[0].GetProperty("enabled").GetBoolean());
    }
}

// Canary (bridge.js internal no. 16): the overridden variables resolve in the page to the token values.
public class ThemeCanaryTests
{
    static readonly (string Name, Color Value, string Where)[] Variables =
    [
        ("--main-color", Color.FromArgb(0xe2, 0xe3, 0xe5), "root"),
        ("--body-bg-color", Graphite.Canvas, "root"),
        ("--toolbar-bg-color", Graphite.PdfBar, "root"),
        ("--toolbar-border-color", Color.FromArgb(0x33, 0x36, 0x3c), "root"),
        ("--sidebar-toolbar-bg-color", Graphite.Side, "root"),
        ("--sidebar-narrow-bg-color", Graphite.Side, "root"),
        ("--button-hover-color", Color.FromArgb(0x3a, 0x3d, 0x43), "root"),
        ("--toggled-btn-color", Graphite.Accent, "root"),
        ("--toggled-btn-bg-color", Color.FromArgb(0x3a, 0x3d, 0x43), "root"),
        ("--toggled-hover-active-btn-color", Graphite.TabActive, "root"),
        ("--dropdown-btn-bg-color", Graphite.Field, "root"),
        ("--separator-color", Color.FromArgb(0x33, 0x36, 0x3c), "root"),
        ("--field-color", Color.FromArgb(0xe2, 0xe3, 0xe5), "root"),
        ("--field-bg-color", Graphite.Field, "root"),
        ("--field-border-color", Graphite.FieldBorder, "root"),
        ("--doorhanger-bg-color", Graphite.PdfBar, "root"),
        ("--doorhanger-border-color", Color.FromArgb(0x33, 0x36, 0x3c), "root"),
        ("--doorhanger-hover-color", Color.FromArgb(0xf3, 0xf3, 0xf4), "root"),
        ("--doorhanger-separator-color", Color.FromArgb(0x33, 0x36, 0x3c), "root"),
        ("--scrollbar-color", Graphite.FieldBorder, "root"),
        ("--scrollbar-bg-color", Graphite.Canvas, "root"),
        ("--progressBar-color", Graphite.Accent, "root"),
        ("--progressBar-bg-color", Graphite.Side, "root"),
        ("--toolbar-icon-bg-color", Color.FromArgb(0xd9, 0xda, 0xdd), "root"),
        ("--toolbar-icon-hover-bg-color", Color.FromArgb(0xf3, 0xf3, 0xf4), "root"),
        ("--text-color", Color.FromArgb(0xe2, 0xe3, 0xe5), "root"),
        ("--background-color-box", Graphite.Side, "root"),
        ("--background-color-canvas", Graphite.Side, "root"),
        ("--color-accent-primary", Graphite.Accent, "root"),
        ("--focus-outline-color", Graphite.Accent, "root"),
        ("--border-color-interactive", Graphite.FieldBorder, "root"),
        ("--button-background-color", Color.FromArgb(0x3a, 0x3d, 0x43), "root"),
        ("--button-background-color-hover", Graphite.TabActive, "root"),
        ("--button-background-color-primary", Graphite.Accent, "root"),
        ("--button-text-color-primary", Graphite.TabActive, "root"),
        ("--sidebar-bg-color", Graphite.Side, "viewsManager"),
        ("--header-bg", Graphite.PdfBar, "viewsManager"),
        ("--image-page-number-bg", Color.FromArgb(0x3a, 0x3d, 0x43), "viewsManager"),
        ("--editor-toolbar-bg-color", Graphite.PdfBar, "editToolbar"),
        ("--editor-toolbar-fg-color", Color.FromArgb(0xe2, 0xe3, 0xe5), "editToolbar"),
        ("--editor-toolbar-border-color", Graphite.FieldBorder, "editToolbar"),
        ("--editor-toolbar-hover-bg-color", Color.FromArgb(0x3a, 0x3d, 0x43), "editToolbar"),
    ];

    [Trait("Req", "S6")]
    [Fact(Timeout = 180_000)] // E-PJ-09
    public async Task E_PJ_09_the_overridden_pdfjs_variables_resolve_to_the_token_values()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        foreach (var id in new[] { "viewsManager", "toolbarContainer", "findbar", "secondaryToolbar", "pageNumber" })
            Assert.True(await page.EvaluateAsync<bool>($"() => document.getElementById('{id}') !== null"), id + " is missing");

        // A stand-in editor toolbar under an editor layer: the rule that defines its variables matches it like the real one.
        await page.EvaluateAsync(@"() => {
            const layer = document.createElement('div'); layer.className = 'annotationEditorLayer';
            const editor = document.createElement('div'); editor.className = 'stampEditor';
            const bar = document.createElement('div'); bar.className = 'editToolbar'; bar.id = 'canaryEditToolbar';
            editor.appendChild(bar); layer.appendChild(editor); document.body.appendChild(layer);
        }");
        var failures = new List<string>();
        foreach (var (name, value, where) in Variables)
        {
            var target = where switch
            {
                "viewsManager" => "document.getElementById('viewsManager')",
                "editToolbar" => "document.getElementById('canaryEditToolbar')",
                _ => "document.documentElement",
            };
            var actual = (await page.EvaluateAsync<string>($"() => getComputedStyle({target}).getPropertyValue('{name}')")).Trim().ToLowerInvariant();
            if (actual != Graphite.Hex(value)) failures.Add($"{name}: expected {Graphite.Hex(value)}, got '{actual}'");
        }
        Assert.Empty(failures);
    }
}

// Accessibility of the theme.
public class ThemeAccessibilityTests
{
    [Trait("Req", "F18")]
    [Fact(Timeout = 180_000)] // under forced colors (Windows high contrast) pdf.js's own colours apply, not the Graphite sheet
    public async Task E_F18_06_forced_colors_leave_the_pdfjs_colours_alone()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        const string Read = "() => getComputedStyle(document.documentElement).getPropertyValue('--toolbar-icon-bg-color').trim().toLowerCase()";
        Assert.Equal("#d9dadd", await page.EvaluateAsync<string>(Read)); // positive control: the theme applies normally

        var cdp = await page.Context.NewCDPSessionAsync(page);
        await cdp.SendAsync("Emulation.setEmulatedMedia", new Dictionary<string, object>
        {
            ["features"] = new[] { new Dictionary<string, string> { ["name"] = "forced-colors", ["value"] = "active" } },
        });
        await page.WaitForTimeoutAsync(500);
        Assert.NotEqual("#d9dadd", await page.EvaluateAsync<string>(Read));
        Assert.NotEqual("#e0a85c", await page.EvaluateAsync<string>("() => getComputedStyle(document.documentElement).getPropertyValue('--toggled-btn-color').trim().toLowerCase()"));
    }

    [Trait("Req", "S6")]
    [Fact(Timeout = 180_000)] // E-PJ-09 (extension): the primary button states are amber, and .toolbarButton exists
    public async Task E_PJ_09_primary_button_states_are_amber_and_toolbar_buttons_exist()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        Assert.True(await page.EvaluateAsync<bool>("() => document.querySelector('.toolbarButton') !== null"));
        foreach (var name in new[] { "--button-background-color-primary-hover", "--button-background-color-primary-active" })
        {
            var value = (await page.EvaluateAsync<string>($"() => getComputedStyle(document.documentElement).getPropertyValue('{name}')")).Trim();
            var color = System.Drawing.ColorTranslator.FromHtml(value);
            Assert.InRange(color.GetHue(), 25, 50);
            Assert.True(color.GetSaturation() > 0.4, $"{name} is {value}");
        }
    }
}
