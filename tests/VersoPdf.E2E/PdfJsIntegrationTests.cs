using Xunit;

namespace VersoPdf.E2E;

// Canaries of the bridge.js internals (step-2 ones: no. 1-3) and the language (L10N). Break if pdf.js internals used by bridge.js change.
public class PdfJsIntegrationTests
{
    static async Task<(AppHost app, Microsoft.Playwright.IPage page)> OpenAsync()
    {
        var app = await AppHost.LaunchAsync([Paths.Fixture("simple-text.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        return (app, page);
    }

    [Trait("Req", "S6")]
    [Fact(Timeout = 120_000)] // E-PJ-01
    public async Task E_PJ_01_initializedPromise_resolves()
    {
        var (app, page) = await OpenAsync();
        await using var _ = app;
        Assert.True(await page.EvaluateAsync<bool>("async () => { await PDFViewerApplication.initializedPromise; return true; }"));
    }

    [Trait("Req", "S6")]
    [Fact(Timeout = 120_000)] // E-PJ-02
    public async Task E_PJ_02_pdfDocument_exposes_the_public_proxy_api()
    {
        var (app, page) = await OpenAsync();
        await using var _ = app;
        Assert.Equal("function,function,object,1", await page.EvaluateAsync<string>(
            "[typeof PDFViewerApplication.pdfDocument.saveDocument, typeof PDFViewerApplication.pdfDocument.getData, typeof PDFViewerApplication.pdfDocument.annotationStorage, PDFViewerApplication.pdfDocument.numPages].join()"));
    }

    [Trait("Req", "S6")]
    [Fact(Timeout = 120_000)] // E-PJ-03: eventBus API, and documentloaded/pagesloaded were seen (host got `loaded` with numPages + fingerprint)
    public async Task E_PJ_03_eventBus_works_and_document_events_reached_the_host()
    {
        var (app, page) = await OpenAsync();
        await using var _ = app;
        Assert.Equal("ping", await page.EvaluateAsync<string>(
            "async () => new Promise(r => { const b = PDFViewerApplication.eventBus; b.on('versopdf-canary', e => r(e.v)); b.dispatch('versopdf-canary', { v: 'ping' }); })"));
        var tab = (await app.GetStateAsync()).GetProperty("tabs")[0];
        Assert.Equal(1, tab.GetProperty("numPages").GetInt32());
        Assert.Equal(await page.EvaluateAsync<string>("PDFViewerApplication.pdfDocument.fingerprints[0]"), tab.GetProperty("fingerprint").GetString());
    }

    [Trait("Req", "L10N")]
    [Fact(Timeout = 120_000)] // E-L10N-01 (English is the only shipped language)
    public async Task E_L10N_01_forced_locale_reaches_navigator_and_pdfjs()
    {
        var (app, page) = await OpenAsync();
        await using var _ = app;
        Assert.Equal("en-US", await page.EvaluateAsync<string>("navigator.language"));
        Assert.Equal("en-us", await page.EvaluateAsync<string>("PDFViewerApplication.l10n.getLanguage()"));
        Assert.Equal("Find in Document", await page.GetAttributeAsync("#viewFindButton", "title"));
    }
}
