using System.Drawing;
using System.Text.Json;
using Xunit;

namespace VersoPdf.E2E;

// F18 menu design "Windows 11 without icons". Test-mode contract used (control pipe, top-level command):
//   {"v":1,"cmd":"inspectMenu","id":"file|sign|tools","path":"<png>"} -> {ok, menu:{visible, deviceDpi, ownerDpi, width, height, padding, renderer,
//   cornerHr, corner, items:[{text, separator, x, y, width, height}]}} : opens the real toolbar drop-down (opacity 0), hovers its first item when a
//   path is given and draws it to the PNG. padding = one integer, in device pixels. Item coordinates are relative to the menu.
// Spec at 96 DPI (scaled by deviceDpi): surface #2b2d31, 1 px border #3f4249, corner preference 2 (DWMWCP_ROUND) on Windows 11 (build >= 22000),
// padding 4, items at least 30 high, text at least 10 from the inner left edge, hover #3a3d43 inset at least 4, shortcut gap at least 22.
public class RealMenuTests
{
    static readonly Color Surface = Color.FromArgb(0x2b, 0x2d, 0x31);
    static readonly Color Border = Color.FromArgb(0x3f, 0x42, 0x49);
    static readonly Color Hover = Color.FromArgb(0x3a, 0x3d, 0x43);
    static readonly Color Muted = Color.FromArgb(0x9a, 0x9d, 0xa4);

    static int Scale(int pixels, int dpi) => (int)Math.Round(pixels * dpi / 96.0);

    static bool Close(Color a, Color b, int tolerance) =>
        Math.Abs(a.R - b.R) <= tolerance && Math.Abs(a.G - b.G) <= tolerance && Math.Abs(a.B - b.B) <= tolerance;

    static void AssertNear(Color expected, Color actual, string what, int tolerance = 3) =>
        Assert.True(Close(expected, actual, tolerance), $"{what}: expected #{expected.R:x2}{expected.G:x2}{expected.B:x2}, got #{actual.R:x2}{actual.G:x2}{actual.B:x2}");

    static async Task<(JsonElement Menu, Bitmap Picture)> InspectAsync(AppHost app, string id, string dir)
    {
        var path = Path.Combine(dir, id + ".png");
        var response = await app.CallAsync(JsonSerializer.Serialize(new { v = 1, cmd = "inspectMenu", id, path }));
        var menu = response.GetProperty("menu");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!File.Exists(path) && sw.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.True(File.Exists(path), "the menu picture was not written");
        await Task.Delay(200, TestContext.Current.CancellationToken);
        return (menu, new Bitmap(new MemoryStream(File.ReadAllBytes(path))));
    }

    static int PaddingOf(JsonElement menu)
    {
        var p = menu.GetProperty("padding");
        return p.ValueKind == JsonValueKind.Number ? p.GetInt32() : int.Parse(System.Text.RegularExpressions.Regex.Match(p.GetString()!, @"\d+").Value);
    }

    // Columns of an item band that hold text, as clusters separated by more than minGap columns.
    static List<(int From, int To)> InkClusters(Bitmap b, int top, int height, Color background, int minGap)
    {
        var ink = new List<int>();
        for (var x = 2; x < b.Width - 2; x++)
        {
            for (var y = top + 3; y < top + height - 3; y++)
            {
                var p = b.GetPixel(x, y);
                if (Math.Abs(p.R - background.R) + Math.Abs(p.G - background.G) + Math.Abs(p.B - background.B) > 90)
                {
                    ink.Add(x);
                    break;
                }
            }
        }
        var clusters = new List<(int, int)>();
        foreach (var x in ink)
        {
            if (clusters.Count > 0 && x - clusters[^1].Item2 <= minGap) clusters[^1] = (clusters[^1].Item1, x);
            else clusters.Add((x, x));
        }
        return clusters;
    }

    [Trait("Req", "F18")]
    [Theory(Timeout = 180_000)]
    [InlineData("file")]
    [InlineData("sign")]
    [InlineData("tools")]
    public async Task The_real_toolbar_menus_follow_the_windows_11_spec(string id)
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        var (menu, picture) = await InspectAsync(app, id, files.Dir);
        using (picture)
        {
            Assert.True(menu.GetProperty("visible").GetBoolean());
            var dpi = menu.GetProperty("deviceDpi").GetInt32();
            Assert.Equal(dpi, menu.GetProperty("ownerDpi").GetInt32());
            Assert.Contains("GraphiteRenderer", menu.GetProperty("renderer").GetString());
            Assert.True(PaddingOf(menu) >= Scale(4, dpi), $"padding {PaddingOf(menu)}");
            if (Environment.OSVersion.Version.Build >= 22000)
            {
                Assert.Equal(0, menu.GetProperty("cornerHr").GetInt32());
                Assert.Equal(2, menu.GetProperty("corner").GetInt32());
            }

            var items = menu.GetProperty("items").EnumerateArray().ToList();
            Assert.NotEmpty(items);
            foreach (var item in items.Where(i => !i.GetProperty("separator").GetBoolean()))
                Assert.True(item.GetProperty("height").GetInt32() >= Scale(30, dpi), $"'{item.GetProperty("text").GetString()}' is {item.GetProperty("height").GetInt32()} px high");

            var (w, h) = (picture.Width, picture.Height);
            Assert.Equal(menu.GetProperty("width").GetInt32(), w);
            Assert.Equal(menu.GetProperty("height").GetInt32(), h);
            AssertNear(Border, picture.GetPixel(w / 2, 0), "top border");
            AssertNear(Border, picture.GetPixel(0, h / 2), "left border");
            AssertNear(Border, picture.GetPixel(w - 1, h / 2), "right border");
            AssertNear(Border, picture.GetPixel(w / 2, h - 1), "bottom border");
            AssertNear(Surface, picture.GetPixel(w / 2, Scale(2, dpi)), "surface");

            // The first item is hovered: a rounded rectangle inset from the edges.
            var first = items.First(i => !i.GetProperty("separator").GetBoolean());
            var y = first.GetProperty("y").GetInt32() + first.GetProperty("height").GetInt32() / 2;
            AssertNear(Hover, picture.GetPixel(w - Scale(8, dpi), y), "hovered item");
            AssertNear(Surface, picture.GetPixel(2, y), "2 px from the left edge");
            AssertNear(Surface, picture.GetPixel(w - 3, y), "2 px from the right edge");

            // Every other item: text at least 10 px in; two clusters (label, shortcut) are at least 22 px apart and the shortcut is dimmer.
            var withShortcut = 0;
            foreach (var item in items.Skip(items.IndexOf(first) + 1).Where(i => !i.GetProperty("separator").GetBoolean()))
            {
                var (top, height) = (item.GetProperty("y").GetInt32(), item.GetProperty("height").GetInt32());
                var clusters = InkClusters(picture, top, height, Surface, minGap: Scale(12, dpi));
                if (clusters.Count == 0) continue; // an empty label
                Assert.True(clusters[0].From >= Scale(10, dpi), $"'{item.GetProperty("text").GetString()}': text starts at {clusters[0].From}");
                if (clusters.Count < 2) continue;
                withShortcut++;
                Assert.Equal(2, clusters.Count);
                Assert.True(clusters[1].From - clusters[0].To >= Scale(22, dpi), $"'{item.GetProperty("text").GetString()}': gap {clusters[1].From - clusters[0].To} px");
                var peak = 0;
                for (var yy = top + 3; yy < top + height - 3; yy++)
                    for (var x = clusters[1].From; x <= clusters[1].To; x++) peak = Math.Max(peak, picture.GetPixel(x, yy).R);
                Assert.InRange(peak, Muted.R - 30, Muted.R + 12);
            }
            if (id == "file") Assert.True(withShortcut >= 2, $"the File menu shows shortcuts ({withShortcut} found)");
        }
    }
}

// pdf.js "»" menu and its buttons follow the same style (computed styles).
public class PdfJsMenuTests
{
    [Trait("Req", "F18")]
    [Fact(Timeout = 180_000)]
    public async Task The_secondary_toolbar_is_a_rounded_menu_with_tall_buttons()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        await page.EvaluateAsync("() => document.getElementById('secondaryToolbarToggleButton').click()");
        await page.WaitForTimeoutAsync(500);

        const string Hex = @"(c) => { const m = c.match(/\d+(\.\d+)?/g).map(Number); return '#' + m.slice(0, 3).map(v => Math.round(v).toString(16).padStart(2, '0')).join(''); }";
        var style = await page.EvaluateAsync<JsonElement>($@"() => {{
            const hex = {Hex};
            const s = getComputedStyle(document.getElementById('secondaryToolbar'));
            return {{ background: hex(s.backgroundColor), border: hex(s.borderTopColor), borderDevicePx: parseFloat(s.borderTopWidth) * window.devicePixelRatio, radius: s.borderTopLeftRadius }};
        }}");
        Assert.Equal("#2b2d31", style.GetProperty("background").GetString());
        Assert.Equal("#3f4249", style.GetProperty("border").GetString());
        Assert.InRange(style.GetProperty("borderDevicePx").GetDouble(), 0.75, 1.5);
        Assert.Equal("8px", style.GetProperty("radius").GetString());

        var button = page.Locator("#secondaryToolbar .toolbarButton:visible").First;
        var box = await button.BoundingBoxAsync();
        Assert.True(box!.Height >= 29.5, $"button height {box.Height}");
        var radius = await button.EvaluateAsync<double>("e => parseFloat(getComputedStyle(e).borderTopLeftRadius)");
        Assert.True(radius >= 4, $"button radius {radius}");

        await button.HoverAsync();
        await page.WaitForTimeoutAsync(400);
        var hover = await button.EvaluateAsync<string>($@"e => {{ const hex = {Hex}; return hex(getComputedStyle(e).backgroundColor); }}");
        Assert.Equal("#3a3d43", hover);
    }

    [Trait("Req", "S6")]
    [Fact(Timeout = 180_000)] // E-PJ-09 (extension): what the menu style relies on still exists
    public async Task E_PJ_09_the_menu_structure_pdfjs_provides_is_still_there()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        Assert.True(await page.EvaluateAsync<bool>("() => document.querySelector('#secondaryToolbarButtonContainer.menuContainer') !== null"));
        Assert.True(await page.EvaluateAsync<bool>("() => document.querySelector('#secondaryToolbar .toolbarButton.labeled') !== null"));
        Assert.True(await page.EvaluateAsync<bool>("() => document.querySelector('.popupMenu') !== null || [...document.styleSheets].some(s => { try { return [...s.cssRules].some(r => r.cssText.includes('.popupMenu')); } catch { return false; } })"));
        Assert.True(await page.EvaluateAsync<bool>("() => document.getElementById('scaleSelect') !== null"));
        Assert.True(await page.EvaluateAsync<bool>("() => document.querySelector('.horizontalToolbarSeparator') !== null"));
    }
}
