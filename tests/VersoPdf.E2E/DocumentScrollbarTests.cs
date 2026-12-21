using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Xunit;

namespace VersoPdf.E2E;

// F23: in "page" scroll mode, a document scrollbar on the right of the viewer spans the whole document (top = first page,
// bottom = last page), always visible; dragging its thumb names the target page in a bubble and goes there on release; a click on the
// track turns one page. The other scroll modes keep pdf.js's scrollbar. Page contract: #versoDocBar (role scrollbar, aria-valuemin/max/now,
// aria-orientation), its thumb #versoDocBarThumb, the bubble #versoDocBarBubble. Every test launches its own app (parallel-safe).
public class DocumentScrollbarE2ETests
{
    // Geometry and state of the bar, in CSS pixels of the page; null before the bar exists.
    const string BarState = @"() => {
        const bar = document.getElementById('versoDocBar');
        const c = document.getElementById('viewerContainer');
        if (!bar) return null;
        const thumb = document.getElementById('versoDocBarThumb');
        const bubble = document.getElementById('versoDocBarBubble');
        const b = bar.getBoundingClientRect(), t = thumb.getBoundingClientRect(), r = c.getBoundingClientRect(), u = bubble.getBoundingClientRect();
        return {
            visible: getComputedStyle(bar).display !== 'none' && b.width > 0 && b.height > 0,
            barTop: b.top, barBottom: b.bottom, barLeft: b.left, barRight: b.right,
            thumbTop: t.top, thumbBottom: t.bottom,
            containerTop: r.top, containerBottom: r.bottom, containerLeft: r.left, containerRight: r.right,
            gutter: c.offsetWidth - c.clientWidth, gutterStyle: getComputedStyle(c).scrollbarGutter,
            overflow: c.scrollHeight - c.clientHeight, scrollTop: c.scrollTop, scrollHeight: c.scrollHeight, clientHeight: c.clientHeight,
            role: bar.getAttribute('role'), orientation: bar.getAttribute('aria-orientation'),
            min: Number(bar.getAttribute('aria-valuemin')), max: Number(bar.getAttribute('aria-valuemax')), now: Number(bar.getAttribute('aria-valuenow')),
            bubbleVisible: getComputedStyle(bubble).display !== 'none', bubbleText: bubble.textContent,
            bubbleTop: u.top, bubbleBottom: u.bottom, bubbleRight: u.right,
            page: PDFViewerApplication.page,
            shown: [...c.querySelectorAll('.page[data-page-number]')].map(p => Number(p.dataset.pageNumber)),
        };
    }";

    static Task<AppHost> LaunchAsync(string pdf, int scrollMode = 3) =>
        AppHost.LaunchAsync([pdf], prepareDataRoot: dir =>
            File.WriteAllText(Path.Combine(dir, "settings.json"), $"{{\"preferences\":{{\"scrollMode\":{scrollMode},\"defaultZoom\":\"page-fit\"}}}}"));

    static string Doc(TempFiles files, int pages, string catalogEntries = "")
    {
        var pdf = Path.Combine(files.Dir, $"doc-{pages}.pdf");
        File.WriteAllBytes(pdf, Step7Files.Pages(pages, catalogEntries));
        return pdf;
    }

    static async Task<IPage> ReadyAsync(AppHost app, int scrollMode)
    {
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        await page.WaitForFunctionAsync($"() => PDFViewerApplication.pdfViewer.scrollMode === {scrollMode}");
        return page;
    }

    static async Task<JsonElement> BarAsync(IPage page) => await page.EvaluateAsync<JsonElement>(BarState);

    // Waits until `condition` (an expression on s, the bar state) holds; a function, never an expression string (CSP, S2).
    static async Task<JsonElement> WaitBarAsync(IPage page, string condition, int timeoutMs = 15_000)
    {
        try
        {
            await page.WaitForFunctionAsync($"() => {{ const s = ({BarState})(); return !!s && ({condition}); }}", null, new() { Timeout = timeoutMs });
        }
        catch (TimeoutException)
        {
            Assert.Fail($"bar never satisfied {condition}; last state: {await BarAsync(page)}");
        }
        return await BarAsync(page);
    }

    // float: the unit of Playwright's mouse.
    static float D(JsonElement s, string name) => (float)s.GetProperty(name).GetDouble();

    static string Js(double v) => v.ToString(CultureInfo.InvariantCulture);

    static void Near(double expected, double actual, double tolerance, string what) =>
        Assert.True(Math.Abs(expected - actual) <= tolerance, $"{what}: expected {expected:0.##} ± {tolerance}, got {actual:0.##}");

    static async Task GoToAsync(IPage page, int number)
    {
        await page.EvaluateAsync($"() => {{ PDFViewerApplication.page = {number}; }}");
        await page.WaitForFunctionAsync($"() => PDFViewerApplication.page === {number}");
    }

    [Trait("Req", "F23")]
    [Fact(Timeout = 240_000)] // E-F23-01
    public async Task E_F23_01_in_page_mode_the_bar_spans_the_whole_document_even_when_the_page_fits()
    {
        using var files = new TempFiles();
        await using var app = await LaunchAsync(Doc(files, 800));
        var page = await ReadyAsync(app, 3);

        var s = await WaitBarAsync(page, "s.visible && s.max === 800 && s.now === 1");
        Assert.True(D(s, "overflow") <= 16, $"the page should fit at page-fit (overflow {D(s, "overflow")})");
        Assert.Equal("scrollbar", s.GetProperty("role").GetString());
        Assert.Equal("vertical", s.GetProperty("orientation").GetString());
        Assert.Equal(1, D(s, "min"));
        // On the right edge of the viewer, over its whole height, in place of the container's own scrollbar (one scrollbar only).
        Near(D(s, "containerRight"), D(s, "barRight"), 1, "bar right edge");
        Near(D(s, "containerTop"), D(s, "barTop"), 1, "bar top");
        Near(D(s, "containerBottom"), D(s, "barBottom"), 1, "bar bottom");
        Assert.Equal("stable", s.GetProperty("gutterStyle").GetString());
        if (D(s, "gutter") > 0) Assert.True(D(s, "barRight") - D(s, "barLeft") >= D(s, "gutter") - 0.5, "the bar must cover the native scrollbar gutter");
        // Page 1: thumb at the top; 800 pages: the thumb stays big enough to grab.
        Near(D(s, "barTop"), D(s, "thumbTop"), 1, "thumb top on page 1");
        var thumb = D(s, "thumbBottom") - D(s, "thumbTop");
        Assert.True(thumb >= 20, $"thumb height {thumb} px is not usable");
        var track = D(s, "barBottom") - D(s, "barTop");
        Assert.True(thumb <= track / 4, $"thumb height {thumb} px out of proportion for 800 pages (track {track})");

        await GoToAsync(page, 400);
        s = await WaitBarAsync(page, "s.now === 400");
        Near(D(s, "barTop") + (track - thumb) * 399 / 799, D(s, "thumbTop"), 1.5, "thumb top on page 400");

        await GoToAsync(page, 800);
        s = await WaitBarAsync(page, "s.now === 800");
        Near(D(s, "barBottom"), D(s, "thumbBottom"), 1, "thumb bottom on the last page");
    }

    [Trait("Req", "F23")]
    [Fact(Timeout = 240_000)] // E-F23-02
    public async Task E_F23_02_on_a_page_taller_than_the_view_the_thumb_shows_the_position_inside_the_page()
    {
        using var files = new TempFiles();
        await using var app = await LaunchAsync(Doc(files, 6));
        var page = await ReadyAsync(app, 3);
        await WaitBarAsync(page, "s.visible && s.max === 6");
        await page.EvaluateAsync("() => { PDFViewerApplication.pdfViewer.currentScaleValue = '2'; }");
        await page.WaitForFunctionAsync("() => Math.round(PDFViewerApplication.pdfViewer.currentScale * 100) === 200");
        await GoToAsync(page, 3);
        await page.EvaluateAsync("() => { document.getElementById('viewerContainer').scrollTop = 0; }");

        // Position = page - 1 + scrollTop / scrollHeight pages, over a range of n - (view / page) pages (F23).
        async Task CheckAsync(string what)
        {
            await page.WaitForTimeoutAsync(300); // one animation frame at least after the scroll
            var s = await BarAsync(page);
            Assert.Equal(3, s.GetProperty("page").GetInt32());
            var track = D(s, "barBottom") - D(s, "barTop");
            var thumb = D(s, "thumbBottom") - D(s, "thumbTop");
            var len = D(s, "clientHeight") / D(s, "scrollHeight");
            var pos = 2 + D(s, "scrollTop") / D(s, "scrollHeight");
            Near(Math.Max(28, track * len / 6), thumb, 1, what + ": thumb height");
            Near(D(s, "barTop") + (track - thumb) * pos / (6 - len), D(s, "thumbTop"), 1.5, what + ": thumb top");
        }
        await CheckAsync("top of page 3");
        var top = (await BarAsync(page)).GetProperty("thumbTop").GetDouble();

        await page.EvaluateAsync("() => { const c = document.getElementById('viewerContainer'); c.scrollTop = (c.scrollHeight - c.clientHeight) / 2; }");
        await CheckAsync("middle of page 3");
        var middle = (await BarAsync(page)).GetProperty("thumbTop").GetDouble();
        Assert.True(middle > top + 2, "the thumb must move down while page 3 scrolls");

        await GoToAsync(page, 6);
        await page.EvaluateAsync("() => { const c = document.getElementById('viewerContainer'); c.scrollTop = c.scrollHeight; }");
        await WaitBarAsync(page, "s.now === 6 && s.scrollTop > 0");
        await page.WaitForTimeoutAsync(300);
        var end = await BarAsync(page);
        Near(D(end, "barBottom"), D(end, "thumbBottom"), 1, "thumb bottom at the bottom of the last page");
    }

    [Trait("Req", "F23")]
    [Fact(Timeout = 240_000)] // E-F23-03
    public async Task E_F23_03_other_scroll_modes_keep_pdfjs_scrollbar_and_switching_modes_shows_or_hides_the_bar()
    {
        using var files = new TempFiles();
        await using var app = await LaunchAsync(Doc(files, 12), scrollMode: 0);
        var page = await ReadyAsync(app, 0);
        await page.WaitForTimeoutAsync(500);
        var s = await BarAsync(page);
        Assert.True(s.ValueKind == JsonValueKind.Null || !s.GetProperty("visible").GetBoolean(), "no document bar in vertical mode");
        Assert.Equal("auto", await page.EvaluateAsync<string>("() => getComputedStyle(document.getElementById('viewerContainer')).scrollbarGutter"));

        foreach (var (mode, shown) in new[] { (3, true), (2, false), (3, true), (1, false), (3, true), (0, false) })
        {
            await page.EvaluateAsync($"() => PDFViewerApplication.eventBus.dispatch('switchscrollmode', {{ source: null, mode: {mode} }})");
            await page.WaitForFunctionAsync($"() => PDFViewerApplication.pdfViewer.scrollMode === {mode}");
            s = shown
                ? await WaitBarAsync(page, "s.visible && s.max === 12 && s.gutterStyle === 'stable'")
                : await WaitBarAsync(page, "!s.visible && s.gutterStyle === 'auto'");
            if (shown) Near(D(s, "containerRight"), D(s, "barRight"), 1, $"bar right edge in mode {mode}");
        }
    }

    [Trait("Req", "F23")]
    [Fact(Timeout = 240_000)] // E-F23-04
    public async Task E_F23_04_dragging_the_thumb_names_the_target_page_and_goes_there_on_release_only()
    {
        using var files = new TempFiles();
        await using var app = await LaunchAsync(Doc(files, 800));
        var page = await ReadyAsync(app, 3);
        var s = await WaitBarAsync(page, "s.visible && s.max === 800 && s.now === 1");
        var x = (D(s, "barLeft") + D(s, "barRight")) / 2;
        var y = (D(s, "thumbTop") + D(s, "thumbBottom")) / 2;
        var middle = (D(s, "barTop") + D(s, "barBottom")) / 2;

        await page.Mouse.MoveAsync(x, y);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(x, middle, new() { Steps = 12 });
        s = await WaitBarAsync(page, "s.bubbleVisible && /^\\d+ \\/ 800$/.test(s.bubbleText)");
        var target = int.Parse(Regex.Match(s.GetProperty("bubbleText").GetString()!, @"^(\d+) / 800$").Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.InRange(target, 396, 406); // the middle of the document
        Assert.Equal(target, (int)D(s, "now"));
        // Nothing is shown on the way: still page 1, alone in the container.
        Assert.Equal(1, s.GetProperty("page").GetInt32());
        Assert.Equal([1], s.GetProperty("shown").EnumerateArray().Select(e => e.GetInt32()).ToArray());
        // The bubble is beside the thumb, left of the bar.
        Assert.True(D(s, "bubbleRight") <= D(s, "barLeft"), "the bubble must be left of the bar");
        var thumbMiddle = (D(s, "thumbTop") + D(s, "thumbBottom")) / 2;
        Assert.True(D(s, "bubbleTop") <= thumbMiddle && thumbMiddle <= D(s, "bubbleBottom"), "the bubble must face the thumb");
        Near(middle, thumbMiddle, 2, "thumb follows the pointer");

        await page.Mouse.UpAsync();
        s = await WaitBarAsync(page, $"s.page === {target} && !s.bubbleVisible && s.now === {target}");
        Near(middle, (D(s, "thumbTop") + D(s, "thumbBottom")) / 2, 3, "thumb after release");
    }

    [Trait("Req", "F23")]
    [Fact(Timeout = 240_000)] // E-F23-05
    public async Task E_F23_05_a_click_on_the_track_turns_one_page_and_holding_it_repeats_up_to_the_pointer()
    {
        using var files = new TempFiles();
        await using var app = await LaunchAsync(Doc(files, 20));
        var page = await ReadyAsync(app, 3);
        var s = await WaitBarAsync(page, "s.visible && s.max === 20 && s.now === 1");
        var x = (D(s, "barLeft") + D(s, "barRight")) / 2;

        await page.Mouse.ClickAsync(x, D(s, "thumbBottom") + 4); // below the thumb: next page
        s = await WaitBarAsync(page, "s.page === 2 && s.now === 2");
        await page.WaitForTimeoutAsync(700);
        Assert.Equal(2, (await BarAsync(page)).GetProperty("page").GetInt32()); // one page, no more

        s = await BarAsync(page);
        await page.Mouse.ClickAsync(x, D(s, "thumbTop") - 4); // above the thumb: previous page
        s = await WaitBarAsync(page, "s.page === 1 && s.now === 1");

        var y = (D(s, "barTop") + D(s, "barBottom")) / 2;
        await page.Mouse.MoveAsync(x, y);
        await page.Mouse.DownAsync();
        try
        {
            s = await WaitBarAsync(page, $"s.thumbTop <= {Js(y)} && {Js(y)} <= s.thumbBottom", 20_000);
            await page.WaitForTimeoutAsync(800);
            s = await BarAsync(page);
            Assert.True(D(s, "thumbTop") <= y && y <= D(s, "thumbBottom"), "the repeat must stop with the thumb under the pointer");
            Assert.InRange(s.GetProperty("page").GetInt32(), 10, 11);
        }
        finally
        {
            await page.Mouse.UpAsync();
        }
    }

    [Trait("Req", "F23")]
    [Fact(Timeout = 240_000)] // E-F23-06
    public async Task E_F23_06_the_bar_follows_zoom_side_panel_and_view_size()
    {
        using var files = new TempFiles();
        await using var app = await LaunchAsync(Doc(files, 6));
        var page = await ReadyAsync(app, 3);
        var s = await WaitBarAsync(page, "s.visible && s.max === 6");
        var track = D(s, "barBottom") - D(s, "barTop");
        Near(track / 6, D(s, "thumbBottom") - D(s, "thumbTop"), 1.5, "one page of six fits: a sixth of the track");

        await page.EvaluateAsync("() => { PDFViewerApplication.pdfViewer.currentScaleValue = '4'; }");
        s = await WaitBarAsync(page, $"s.thumbBottom - s.thumbTop < {Js(track / 12)}");
        Assert.True(D(s, "overflow") > 16, "at 400 % the page is taller than the view");

        await Ribbon.PressAsync(app, "pages");
        await page.WaitForFunctionAsync("() => document.getElementById('outerContainer').classList.contains('viewsManagerOpen')");
        await page.WaitForTimeoutAsync(800); // pdf.js's side panel transition
        s = await BarAsync(page);
        Assert.True(s.GetProperty("visible").GetBoolean());
        Near(D(s, "containerRight"), D(s, "barRight"), 1, "bar right edge with the side panel open");
        Near(D(s, "containerBottom"), D(s, "barBottom"), 1, "bar bottom with the side panel open");

        var view = await page.EvaluateAsync<int[]>("() => [innerWidth, innerHeight]");
        await page.SetViewportSizeAsync(Math.Max(view[0] - 200, 500), Math.Max(view[1] - 150, 400));
        // The bar's box follows by CSS; the thumb is recomputed: its height is the view's share of the six pages on the new track.
        s = await WaitBarAsync(page, $"Math.abs(s.barBottom - s.containerBottom) <= 1 && s.containerBottom < {Js(D(s, "containerBottom") - 100)}"
            + " && Math.abs((s.thumbBottom - s.thumbTop) - Math.max(28, (s.barBottom - s.barTop) * s.clientHeight / s.scrollHeight / 6)) <= 1.5");
        Near(D(s, "containerRight"), D(s, "barRight"), 1, "bar right edge after the resize");
    }

    [Trait("Req", "F23")]
    [Fact(Timeout = 240_000)] // E-F23-07: F21 deletes a page; the bar spans the new count
    public async Task E_F23_07_the_bar_follows_a_change_of_the_page_count()
    {
        await using var env = await PagesEnv.OpenAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        var page = env.Page;
        await page.EvaluateAsync("() => PDFViewerApplication.eventBus.dispatch('switchscrollmode', { source: null, mode: 3 })");
        await WaitBarAsync(page, "s.visible && s.max === 5");

        await env.Panel.DeletePageAsync(3);
        await env.Panel.WaitMappingAsync([1, 2, 4, 5]);
        await WaitBarAsync(page, "s.visible && s.max === 4");
        await GoToAsync(page, 4);
        await WaitBarAsync(page, "s.now === 4");
        // The bottom of the last page (taller than the view at this zoom, or not): the thumb at the bottom of the track.
        await page.EvaluateAsync("() => { const c = document.getElementById('viewerContainer'); c.scrollTop = c.scrollHeight; }");
        await WaitBarAsync(page, "s.now === 4 && Math.abs(s.barBottom - s.thumbBottom) <= 1");
    }

    [Trait("Req", "F23")]
    [Fact(Timeout = 240_000)] // E-F23-08: F17 unchanged over the page; over the bar the wheel acts as over the page
    public async Task E_F23_08_the_wheel_turns_pages_over_the_page_and_over_the_bar()
    {
        using var files = new TempFiles();
        await using var app = await LaunchAsync(Doc(files, 6));
        var page = await ReadyAsync(app, 3);
        var s = await WaitBarAsync(page, "s.visible && s.max === 6");
        var box = await page.Locator("#viewerContainer").BoundingBoxAsync();
        await page.Mouse.MoveAsync(box!.X + box.Width / 2, box.Y + box.Height / 2);
        await page.Mouse.WheelAsync(0, 100);
        await WaitBarAsync(page, "s.page === 2 && s.now === 2");

        await page.Mouse.MoveAsync((D(s, "barLeft") + D(s, "barRight")) / 2, (D(s, "barTop") + D(s, "barBottom")) / 2);
        await page.WaitForTimeoutAsync(300);
        await page.Mouse.WheelAsync(0, 100);
        await WaitBarAsync(page, "s.page === 3 && s.now === 3");
        await page.WaitForTimeoutAsync(300);
        await page.Mouse.WheelAsync(0, -100);
        await WaitBarAsync(page, "s.page === 2 && s.now === 2");

        await page.EvaluateAsync("() => { PDFViewerApplication.pdfViewer.currentScaleValue = '2'; }");
        await page.WaitForFunctionAsync("() => Math.round(PDFViewerApplication.pdfViewer.currentScale * 100) === 200");
        await page.EvaluateAsync("() => { document.getElementById('viewerContainer').scrollTop = 0; }");
        await page.WaitForTimeoutAsync(1200); // the edge accumulator of F17 resets after 1 s
        await page.Mouse.WheelAsync(0, 100);
        s = await WaitBarAsync(page, "s.scrollTop > 20");
        Assert.Equal(2, s.GetProperty("page").GetInt32()); // a tall page scrolls before it turns, over the bar too
    }

    [Trait("Req", "F23")]
    [Fact(Timeout = 240_000)] // E-F23-09: Graphite colours (F18)
    public async Task E_F23_09_the_bar_and_its_bubble_use_the_graphite_colours()
    {
        using var files = new TempFiles();
        await using var app = await LaunchAsync(Doc(files, 30));
        var page = await ReadyAsync(app, 3);
        var s = await WaitBarAsync(page, "s.visible && s.max === 30");
        async Task<string> ColorAsync(string id, string property) =>
            await page.EvaluateAsync<string>("([id, p]) => getComputedStyle(document.getElementById(id))[p]", new object[] { id, property });
        Assert.Equal("rgb(28, 29, 32)", await ColorAsync("versoDocBar", "backgroundColor"));          // Side
        Assert.Equal("rgb(107, 111, 120)", await ColorAsync("versoDocBarThumb", "backgroundColor"));  // FieldBorder

        var x = (D(s, "barLeft") + D(s, "barRight")) / 2;
        var y = (D(s, "thumbTop") + D(s, "thumbBottom")) / 2;
        await page.Mouse.MoveAsync(x, y);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(x, y + 60, new() { Steps = 4 });
        await WaitBarAsync(page, "s.bubbleVisible");
        Assert.Equal("rgb(154, 157, 164)", await ColorAsync("versoDocBarThumb", "backgroundColor"));  // Muted, while dragged
        Assert.Equal("rgb(43, 45, 49)", await ColorAsync("versoDocBarBubble", "backgroundColor"));    // MenuSurface
        Assert.Equal("rgb(226, 227, 229)", await ColorAsync("versoDocBarBubble", "color"));           // Text
        Assert.Equal("rgb(63, 66, 73)", await ColorAsync("versoDocBarBubble", "borderTopColor"));     // MenuBorder
        await page.Mouse.UpAsync();
    }

    [Trait("Req", "F23")]
    [Fact(Timeout = 240_000)] // E-F23-10: a document with page labels: the bubble shows the label pdf.js shows in its page field
    public async Task E_F23_10_the_bubble_shows_the_page_label_pdfjs_shows()
    {
        using var files = new TempFiles();
        // Pages 1-4 numbered i-iv, then 1, 2.
        await using var app = await LaunchAsync(Doc(files, 6, "/PageLabels << /Nums [0 << /S /r >> 4 << /S /D >>] >> "));
        var page = await ReadyAsync(app, 3);
        await page.WaitForFunctionAsync("() => document.getElementById('pageNumber').value === 'i'");
        var s = await WaitBarAsync(page, "s.visible && s.max === 6 && s.now === 1");
        var x = (D(s, "barLeft") + D(s, "barRight")) / 2;
        var y = (D(s, "thumbTop") + D(s, "thumbBottom")) / 2;
        var free = D(s, "barBottom") - D(s, "barTop") - (D(s, "thumbBottom") - D(s, "thumbTop"));

        await page.Mouse.MoveAsync(x, y);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(x, y + free * 2 / 5, new() { Steps = 6 }); // two pages of five down: page 3
        s = await WaitBarAsync(page, "s.bubbleVisible && s.bubbleText === 'iii (3 / 6)'");
        await page.Mouse.UpAsync();
        await WaitBarAsync(page, "s.page === 3");
        Assert.Equal("iii", await page.EvaluateAsync<string>("() => document.getElementById('pageNumber').value"));
    }
}

// F23 with double pages ("page" scroll mode + odd spreads): the two pages shown count as two in the document.
public class DocumentScrollbarSpreadE2ETests
{
    [Trait("Req", "F23")]
    [Fact(Timeout = 240_000)] // E-F23-11
    public async Task E_F23_11_with_double_pages_the_thumb_spans_the_two_pages_shown()
    {
        using var files = new TempFiles();
        var pdf = Path.Combine(files.Dir, "six.pdf");
        File.WriteAllBytes(pdf, Step7Files.Pages(6));
        await using var app = await AppHost.LaunchAsync([pdf], prepareDataRoot: dir =>
            File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"preferences\":{\"scrollMode\":3,\"spreadMode\":1,\"defaultZoom\":\"page-fit\"}}"));
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        await page.WaitForFunctionAsync("() => PDFViewerApplication.pdfViewer.scrollMode === 3 && PDFViewerApplication.pdfViewer.spreadMode === 1");

        await page.WaitForFunctionAsync($"() => {{ const s = ({Probe})(); return !!s && s.visible && s.max === 6 && s.shown.join() === '1,2'; }}", null, new() { Timeout = 15_000 });
        await page.WaitForTimeoutAsync(300); // one frame after the spread is shown
        var s = await page.EvaluateAsync<JsonElement>(Probe);
        var track = D(s, "barBottom") - D(s, "barTop");
        var thumb = D(s, "thumbBottom") - D(s, "thumbTop");
        Assert.True(Math.Abs(track / 3 - thumb) <= 1.5, $"two pages of six: a third of the track ({track / 3:0.#}), got {thumb:0.#}");
        Assert.True(Math.Abs(D(s, "barTop") - D(s, "thumbTop")) <= 1, "thumb at the top on pages 1-2");

        await page.Mouse.ClickAsync((D(s, "barLeft") + D(s, "barRight")) / 2, D(s, "thumbBottom") + 4); // next spread: pages 3-4
        await page.WaitForFunctionAsync($"() => {{ const s = ({Probe})(); return s.shown.join() === '3,4'; }}", null, new() { Timeout = 15_000 });
        await page.WaitForTimeoutAsync(300);
        s = await page.EvaluateAsync<JsonElement>(Probe);
        var expected = D(s, "barTop") + (track - thumb) * 2 / 4; // pages 1-2 before the view, over a range of 6 - 2 pages
        Assert.True(Math.Abs(expected - D(s, "thumbTop")) <= 1.5, $"thumb top on pages 3-4: expected {expected:0.#}, got {D(s, "thumbTop"):0.#}");

        await page.EvaluateAsync("() => { PDFViewerApplication.page = 6; }");
        await page.WaitForFunctionAsync($"() => {{ const s = ({Probe})(); return s.shown.join() === '5,6' && Math.abs(s.barBottom - s.thumbBottom) <= 1; }}", null, new() { Timeout = 15_000 });
    }

    const string Probe = @"() => {
        const bar = document.getElementById('versoDocBar');
        if (!bar) return null;
        const b = bar.getBoundingClientRect(), t = document.getElementById('versoDocBarThumb').getBoundingClientRect();
        return {
            visible: getComputedStyle(bar).display !== 'none' && b.width > 0,
            barTop: b.top, barBottom: b.bottom, barLeft: b.left, barRight: b.right, thumbTop: t.top, thumbBottom: t.bottom,
            max: Number(bar.getAttribute('aria-valuemax')),
            shown: [...document.querySelectorAll('#viewer .page[data-page-number]')].map(p => Number(p.dataset.pageNumber)),
        };
    }";

    static float D(JsonElement s, string name) => (float)s.GetProperty(name).GetDouble();
}

// bridge.js internal no. 23 canary: what the document scrollbar reads from pdf.js's page mode (the rest: U-PJ-11).
public class DocumentScrollbarCanaryE2ETests
{
    [Trait("Req", "S6")]
    [Fact(Timeout = 180_000)] // E-PJ-16
    public async Task E_PJ_16_page_mode_holds_only_the_pages_shown_under_the_toolbar()
    {
        using var files = new TempFiles();
        var pdf = Path.Combine(files.Dir, "eight.pdf");
        File.WriteAllBytes(pdf, Step7Files.Pages(8));
        await using var app = await AppHost.LaunchAsync([pdf]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        // The pages as bridge.js reads them (children of #viewer, or of its .spread), and they are the only pages in the container.
        const string Shown = @"() => {
            const c = PDFViewerApplication.pdfViewer.container;
            const viewer = document.getElementById('viewer');
            if (!viewer || !c.contains(viewer)) return 'no #viewer in the container';
            const pages = [...viewer.children].flatMap(e => e.classList.contains('spread') ? [...e.children] : [e]).filter(e => e.classList.contains('page'));
            const all = c.querySelectorAll('.page[data-page-number]');
            if (all.length !== pages.length || pages.some(p => !p.hasAttribute('data-page-number'))) return 'other pages in the container';
            return pages.map(p => Number(p.dataset.pageNumber)).join();
        }";

        await page.EvaluateAsync("() => PDFViewerApplication.eventBus.dispatch('switchscrollmode', { source: null, mode: 3 })");
        await page.WaitForFunctionAsync("() => PDFViewerApplication.pdfViewer.scrollMode === 3");
        Assert.Equal("1", await page.EvaluateAsync<string>(Shown));
        await page.EvaluateAsync("() => { PDFViewerApplication.page = 5; }");
        await page.WaitForFunctionAsync("() => PDFViewerApplication.page === 5");
        Assert.Equal("5", await page.EvaluateAsync<string>(Shown));
        await page.EvaluateAsync("() => PDFViewerApplication.eventBus.dispatch('switchspreadmode', { source: null, mode: 1 })"); // odd spreads
        await page.WaitForFunctionAsync("() => PDFViewerApplication.pdfViewer.spreadMode === 1");
        Assert.Equal("5,6", await page.EvaluateAsync<string>(Shown));

        // The container is a child of #mainContainer, --toolbar-height below its top, and the page labels API is public.
        Assert.True(await page.EvaluateAsync<bool>("() => PDFViewerApplication.pdfViewer.container.parentElement === document.getElementById('mainContainer')"));
        Assert.True(await page.EvaluateAsync<bool>(@"() => {
            const main = document.getElementById('mainContainer').getBoundingClientRect();
            const c = PDFViewerApplication.pdfViewer.container.getBoundingClientRect();
            const h = parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--toolbar-height'));
            return h >= 0 && Math.abs(c.top - main.top - h) <= 1; // 0 since the ribbon (F29)
        }"));
        Assert.Equal("function", await page.EvaluateAsync<string>("() => typeof PDFViewerApplication.pdfDocument.getPageLabels"));
        Assert.False(await page.EvaluateAsync<bool>("() => PDFViewerApplicationOptions.get('disablePageLabels')"));
    }
}
