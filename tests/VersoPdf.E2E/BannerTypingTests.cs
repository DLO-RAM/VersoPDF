using Microsoft.Playwright;
using Xunit;

namespace VersoPdf.E2E;

// F4: a banner takes its room from the page, which is resized; the free text being typed stays open, with its caret.
// The banner shown is pagesLocked, asked for by the page message a refused page gesture sends.
public class BannerTypingTests
{
    static Task ShowBannerAsync(IPage page) =>
        page.EvaluateAsync("() => window.chrome.webview.postMessage({ v: 1, type: 'pagesBlocked', reason: 'password' })");

    static Task HideBannerAsync(AppHost app) => app.CommandAsync("dismissBanner", new { index = 0 });

    static Task<int> HeightAsync(IPage page) => page.EvaluateAsync<int>("() => innerHeight");

    static Task<double> ScaleAsync(IPage page) => page.EvaluateAsync<double>("() => PDFViewerApplication.pdfViewer.currentScale");

    // The page has its new height and pdf.js has dealt with it.
    static async Task WaitResizedAsync(IPage page, int before)
    {
        await page.WaitForFunctionAsync("before => innerHeight !== before", before, new() { Timeout = 10_000 });
        await page.EvaluateAsync("() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(() => setTimeout(r, 100))))");
    }

    // The text of the box in edition that has the caret; null when there is none.
    static Task<string?> TypedAsync(IPage page) => page.EvaluateAsync<string?>(
        "() => { const e = document.activeElement; return e?.isContentEditable && e.closest('.freeTextEditor') && getSelection().focusNode && e.contains(getSelection().focusNode) ? e.innerText.trim() : null; }");

    static async Task<IPage> OpenAsync(AppHost app, string zoom)
    {
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await Edit.WaitPageFreeAsync(app, page);
        await AppHost.WaitFirstCanvasAsync(page);
        await page.EvaluateAsync("zoom => { PDFViewerApplication.pdfViewer.currentScaleValue = zoom; }", zoom);
        return page;
    }

    static async Task AssertSavedAsync(AppHost app, IPage page, string path, string text)
    {
        await page.Keyboard.PressAsync("Escape");
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        Qpdf.Check(path);
        Assert.Equal(text, Qpdf.Text(Assert.Single(Qpdf.Annotations(path, "FreeText")), "/Contents"));
    }

    [Trait("Req", "F4")]
    [Theory(Timeout = 180_000)] // E-F4-05
    [InlineData("appears", "auto", "Typed across a ba")]
    [InlineData("appears", "page-fit", "Typed across a ba")]
    [InlineData("appears", "auto", "")]                      // the box is open, nothing is typed yet
    [InlineData("disappears", "auto", "Typed across a ba")]
    [InlineData("disappears", "page-fit", "Typed across a ba")]
    [InlineData("disappears", "auto", "")]
    public async Task E_F4_05_a_banner_change_leaves_the_text_being_typed_open_with_its_caret(string change, string zoom, string typedBefore)
    {
        const string Whole = "Typed across a banner";
        using var files = new TempFiles();
        var path = files.Pdf("doc.pdf");
        await using var app = await AppHost.LaunchAsync([path]);
        var page = await OpenAsync(app, zoom);
        var height = await HeightAsync(page);
        if (change == "disappears")
        {
            await ShowBannerAsync(page);
            await WaitResizedAsync(page, height);
            height = await HeightAsync(page);
        }

        await Edit.FreeTextAsync(page, typedBefore, commit: false);
        Assert.Equal(typedBefore, await TypedAsync(page));
        if (change == "appears") await ShowBannerAsync(page);
        else await HideBannerAsync(app);
        await WaitResizedAsync(page, height);

        var state = await app.GetStateAsync();
        Assert.Equal(change == "appears" ? "pagesLocked" : "none", S7.Banner(state));
        Assert.Equal(typedBefore, await TypedAsync(page));
        await page.Keyboard.TypeAsync(Whole[typedBefore.Length..]);
        Assert.Equal(Whole, await TypedAsync(page));
        await AssertSavedAsync(app, page, path, Whole);
    }

    [Trait("Req", "F4")]
    [Fact(Timeout = 180_000)] // E-F4-06: without a pause in the typing
    public async Task E_F4_06_no_key_is_lost_while_a_banner_appears_and_disappears()
    {
        using var files = new TempFiles();
        var path = files.Pdf("doc.pdf");
        await using var app = await AppHost.LaunchAsync([path]);
        var page = await OpenAsync(app, "auto");

        async Task BannerComesAndGoesAsync()
        {
            var height = await HeightAsync(page);
            await ShowBannerAsync(page);
            await WaitResizedAsync(page, height);
            height = await HeightAsync(page);
            await HideBannerAsync(app);
            await WaitResizedAsync(page, height);
        }

        await Edit.FreeTextAsync(page, "", commit: false);
        var whole = "";
        var banner = BannerComesAndGoesAsync();
        for (var i = 0; !banner.IsCompleted; i++)                // typed before, during and after each change
        {
            var key = (char)('a' + i % 26);
            await page.Keyboard.TypeAsync(key.ToString(), new() { Delay = 10 });
            whole += key;
        }
        await banner;
        await page.Keyboard.TypeAsync(" end");
        whole += " end";

        Assert.Equal(whole, await TypedAsync(page));
        await AssertSavedAsync(app, page, path, whole);
    }

    [Trait("Req", "F4")]
    [Fact(Timeout = 180_000)] // E-F4-07: the resize is late, not lost
    public async Task E_F4_07_a_fitted_zoom_follows_the_banner_once_the_text_is_closed()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("doc.pdf")]);
        var page = await OpenAsync(app, "page-fit");
        var height = await HeightAsync(page);
        var scale = await ScaleAsync(page);

        await Edit.FreeTextAsync(page, "Typed", commit: false);
        await ShowBannerAsync(page);
        await WaitResizedAsync(page, height);
        Assert.Equal("Typed", await TypedAsync(page));
        Assert.Equal(scale, await ScaleAsync(page));

        await page.Keyboard.PressAsync("Escape");
        await page.WaitForFunctionAsync("before => PDFViewerApplication.pdfViewer.currentScale < before", scale, new() { Timeout = 10_000 });
        var fitted = await ScaleAsync(page);
        await page.EvaluateAsync("() => { PDFViewerApplication.pdfViewer.currentScaleValue = 'page-fit'; }");
        Assert.Equal(fitted, await ScaleAsync(page));
        Assert.Equal("page-fit", await page.EvaluateAsync<string>("() => PDFViewerApplication.pdfViewer.currentScaleValue"));
    }
}
