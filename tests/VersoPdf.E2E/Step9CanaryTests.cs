using Microsoft.Playwright;
using Xunit;

namespace VersoPdf.E2E;

// Canaries for the pdf.js internals no. 17 to 21 (E-PJ-10..14): they break when a pdf.js update changes what bridge.js relies on.
public class PagesCanaryE2ETests
{
    [Trait("Req", "S6")]
    [Fact(Timeout = 180_000)] // E-PJ-10: usage no. 17, PDFDocumentProxy.pagesMapper
    public async Task E_PJ_10_pagesMapper_gives_the_source_page_of_every_position_and_nothing_before_a_change()
    {
        await using var env = await PagesEnv.OpenAsync("three-pages.pdf");
        Assert.Null(await env.Panel.MappingAsync());                                             // no change: null or undefined
        await env.Panel.DragAsync(2, 1);
        await env.Panel.WaitMappingAsync([2, 1, 3]);
        Assert.Equal(3, await env.Page.EvaluateAsync<int>("() => PDFViewerApplication.pdfDocument.pagesMapper.pagesNumber"));
        await env.Panel.CheckAsync(3);
        await env.Panel.ClickManageItemAsync("viewsManagerStatusActionCopy");
        await env.Page.Locator("#thumbnailsView .thumbnailPasteButton").Nth(3).ClickAsync(new() { Force = true, Timeout = 10_000 });
        await env.Panel.WaitMappingAsync([2, 1, 3, 3]);
        Assert.Equal(4, await env.Page.EvaluateAsync<int>("() => PDFViewerApplication.pdfDocument.pagesMapper.pagesNumber"));
    }

    [Trait("Req", "S6")]
    [Fact(Timeout = 180_000)] // E-PJ-11: usage no. 18, the eventBus event "pagesedited"
    public async Task E_PJ_11_pagesedited_reports_a_delete_then_its_cancellation()
    {
        await using var env = await PagesEnv.OpenAsync("three-pages.pdf");
        await env.Page.EvaluateAsync("() => { window.__pe = []; PDFViewerApplication.eventBus.on('pagesedited', e => window.__pe.push(e.type)); }");
        await env.Panel.DeletePageAsync(2);
        await env.Page.WaitForFunctionAsync("() => window.__pe.includes('delete')");
        await env.Page.Locator("#viewsManagerStatusUndoButton").ClickAsync(new() { Force = true, Timeout = 10_000 });
        await env.Page.WaitForFunctionAsync("() => window.__pe.includes('cancelDelete')");
        var events = await env.Page.EvaluateAsync<string[]>("() => window.__pe");
        Assert.True(Array.IndexOf(events, "delete") < Array.IndexOf(events, "cancelDelete"), string.Join(",", events));
    }

    [Trait("Req", "S6")]
    [Fact(Timeout = 180_000)] // E-PJ-12: usage no. 19, the DOM of the page panel and the 5 px drag threshold
    public async Task E_PJ_12_the_panel_elements_exist_and_pdfjs_starts_its_drag_at_6_px()
    {
        await using var env = await PagesEnv.OpenAsync("three-pages.pdf");
        foreach (var selector in new[]
        {
            "#viewsManager", "#thumbnailsView", ".thumbnail[page-number] > input[type=checkbox]", ".thumbnailImageContainer", "#viewsManagerStatusActionButton",
            "#viewsManagerStatusActionCopy", "#viewsManagerStatusActionDelete", "#viewsManagerStatusActionCut", "#viewsManagerStatusActionExport", "#viewsManagerAddFileButton",
        })
            Assert.True(await env.Page.Locator(selector).CountAsync() > 0, selector + " is missing from the page panel");

        var box = await env.Page.Locator("#thumbnailsView .thumbnail[page-number='1'] .thumbnailImageContainer").BoundingBoxAsync();
        Assert.NotNull(box);
        var x = box!.X + box.Width / 2;
        var y = box.Y + box.Height / 2;
        await env.Page.Mouse.MoveAsync(x, y);
        await env.Page.Mouse.DownAsync();
        await env.Page.Mouse.MoveAsync(x + 3, y);                                                 // below the threshold
        Assert.False(await env.Page.EvaluateAsync<bool>("() => document.getElementById('thumbnailsView').classList.contains('isDragging')"));
        await env.Page.Mouse.MoveAsync(x + 6, y);                                                 // 6 px in all: pdf.js starts its drag
        await env.Page.WaitForTimeoutAsync(200);
        var dragging = await env.Page.EvaluateAsync<bool>("() => document.getElementById('thumbnailsView').classList.contains('isDragging')");
        await env.Page.Mouse.UpAsync();
        Assert.True(dragging);

        await env.Panel.CheckAsync(1);
        await env.Panel.ClickManageItemAsync("viewsManagerStatusActionCopy");                     // copying makes the paste buttons appear
        Assert.True(await env.Page.Locator(".thumbnailPasteButton").CountAsync() > 0, ".thumbnailPasteButton");
    }

    [Trait("Req", "S6")]
    [Fact(Timeout = 180_000)] // E-PJ-13: usage no. 20, an editor is a value of annotationStorage with serialize; a field value is not
    public async Task E_PJ_13_editors_have_serialize_and_field_values_do_not()
    {
        await using var env = await PagesEnv.OpenAsync();
        const string Values = "() => [...PDFViewerApplication.pdfDocument.annotationStorage]" +
            ".map(([key, value]) => ({ key, serialize: typeof value?.serialize === 'function' }))";
        await env.Panel.FocusFieldAndTypeAsync("Bob");
        Assert.Equal("Bob", await env.Panel.FieldValueAsync());
        var afterField = await env.Page.EvaluateAsync<System.Text.Json.JsonElement>(Values);
        var fieldValues = afterField.EnumerateArray().Where(v => !v.GetProperty("serialize").GetBoolean()).ToList();
        Assert.True(fieldValues.Count > 0, "no field value in the storage: " + afterField);        // the form field is stored under its element id, without serialize
        await env.InsertSignatureUnsavedAsync(S9.MakeSignaturePng(env.Dir, "sig.png"));
        var afterSignature = await env.Page.EvaluateAsync<System.Text.Json.JsonElement>(Values);
        Assert.Contains(afterSignature.EnumerateArray(), v => v.GetProperty("serialize").GetBoolean());   // the editor has serialize, the field value still has not
        Assert.Contains(afterSignature.EnumerateArray(), v => !v.GetProperty("serialize").GetBoolean());
    }

    [Trait("Req", "S6")]
    [Fact(Timeout = 180_000)] // E-PJ-14: usage no. 21, the annotation tool buttons and the form fields of the annotation layer
    public async Task E_PJ_14_the_five_tool_buttons_and_the_form_inputs_exist()
    {
        await using var env = await PagesEnv.OpenAsync("pages-rich.pdf");
        foreach (var id in new[] { "editorFreeTextButton", "editorInkButton", "editorStampButton", "editorHighlightButton", "editorSignatureButton" })
            Assert.True(await env.Page.Locator("#" + id).CountAsync() == 1, id + " is missing");       // editorSignatureButton exists although it is hidden
        await env.Page.EvaluateAsync("PDFViewerApplication.page = 2");
        await env.Page.WaitForSelectorAsync(".page[data-page-number='2'] .annotationLayer input", new() { State = WaitForSelectorState.Attached, Timeout = 20_000 });
    }
}
