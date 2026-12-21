using Microsoft.Playwright;
using VersoPdf.Facts;
using Xunit;

namespace VersoPdf.E2E;

// F4: comments, typed in pdf.js's own box, attached to a highlight.
public class CommentTests
{
    const string Comment = "Check this figure — à vérifier";

    static async Task<(AppHost App, IPage Page, string Path)> OpenAsync(TempFiles files, string fixture = "simple-text.pdf")
    {
        var path = files.Pdf("a.pdf", fixture);
        var app = await AppHost.LaunchAsync([path]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        await Edit.WaitPageFreeAsync(app, page);
        return (app, page, path);
    }

    static ILocator Box(IPage page) => page.Locator("#commentManagerTextInput");

    // A highlight or a drawing, its "Add comment" button, and the text typed in the box, which stays open.
    static async Task TypeAsync(IPage page, string text, bool ink = false)
    {
        if (ink) await Edit.InkAsync(page);
        else await Edit.HighlightAsync(page);
        await Edit.ClickToolbarAsync(page, ink ? "editorInkButton" : "editorHighlightButton");
        await page.Locator(ink ? ".inkEditor" : ".highlightEditor").First.ClickAsync(new() { Force = true });
        await page.Locator(".editToolbar button[data-l10n-id='pdfjs-editor-add-comment-button']").First.ClickAsync();
        await Box(page).WaitForAsync(new() { State = WaitForSelectorState.Visible });
        await Box(page).ClickAsync();
        await page.Keyboard.TypeAsync(text);
    }

    static async Task CommentAsync(IPage page, string text, bool ink = false)
    {
        await TypeAsync(page, text, ink);
        await page.Locator("#commentManagerSaveButton").ClickAsync();
        await Box(page).WaitForAsync(new() { State = WaitForSelectorState.Hidden });
        await Edit.ClickToolbarAsync(page, ink ? "editorInkButton" : "editorHighlightButton");
    }

    // What a reader sees of the comment of the annotation at `selector`: its popup, shown by the pointer.
    static async Task<string> ReadAsync(IPage page, string selector)
    {
        await page.Locator(selector).First.HoverAsync(new() { Force = true });
        var popup = page.Locator(".popupAnnotation:visible .popup").First;
        await popup.WaitForAsync(new() { State = WaitForSelectorState.Visible });
        return string.Join(' ', (await popup.InnerTextAsync()).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    // The box of a comment already made: the tool of its annotation, the annotation, its comment button.
    static async Task OpenAgainAsync(IPage page)
    {
        await Edit.ClickToolbarAsync(page, "editorHighlightButton");
        await page.Locator(".highlightEditor").First.ClickAsync(new() { Force = true });
        await page.Locator(".highlightEditor .annotationCommentButton").First.ClickAsync();
        await page.Locator("#commentPopup .commentPopupText").WaitForAsync(new() { State = WaitForSelectorState.Visible });
    }

    [Trait("Req", "F4")]
    [Fact(Timeout = 180_000)] // E-F4-08: in the file as other readers expect it, and read again after the document is opened again
    public async Task E_F4_08_a_comment_is_saved_with_its_annotation_and_read_again()
    {
        using var files = new TempFiles();
        var (app, page, path) = await OpenAsync(files);
        await using (var _a = app)
        {
            await CommentAsync(page, Comment);
            await Edit.WaitDirtyAsync(app, true);
            await Edit.SaveCleanAsync(app);
        }
        var highlight = Assert.Single(Qpdf.Annotations(path, "Highlight"));
        Assert.Equal(Comment, Qpdf.Text(highlight, "/Contents"));
        Assert.Single(Qpdf.Annotations(path, "Popup"));
        Qpdf.Check(path);

        await using var again = await AppHost.LaunchAsync([path]);
        await again.WaitForTabAsync("Ready");
        var opened = await again.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(opened);
        await Edit.WaitPageFreeAsync(again, opened);
        Assert.EndsWith(Comment, await ReadAsync(opened, ".highlightAnnotation"), StringComparison.Ordinal);
        Assert.False(S9.Tab(await again.GetStateAsync()).GetProperty("dirty").GetBoolean()); // reading the comments changes nothing
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-21: a save while a comment is being typed writes it; the typing alone already counts as a change
    public async Task E_F5_21_a_comment_being_typed_is_in_the_save()
    {
        using var files = new TempFiles();
        var (app, page, path) = await OpenAsync(files);
        await using var _a = app;
        await CommentAsync(page, "First");
        await Edit.SaveCleanAsync(app);
        await Edit.WaitPageFreeAsync(app, page);
        await OpenAgainAsync(page);
        await page.Locator("#commentPopup .commentPopupEdit").ClickAsync();
        await Box(page).WaitForAsync(new() { State = WaitForSelectorState.Visible });
        await Box(page).ClickAsync();
        await page.Keyboard.PressAsync("Control+A");
        await page.Keyboard.TypeAsync("Second");
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        Assert.Equal("Second", Qpdf.Text(Assert.Single(Qpdf.Annotations(path, "Highlight")), "/Contents"));
        Assert.False(await page.EvaluateAsync<bool>("() => document.getElementById('commentManagerDialog').open"));
    }

    [Trait("Req", "F14")]
    [Fact(Timeout = 180_000)] // E-F14-05: the text of a deleted comment is nowhere in the saved file
    public async Task E_F14_05_a_deleted_comment_leaves_nothing_in_the_file()
    {
        using var files = new TempFiles();
        var (app, page, path) = await OpenAsync(files);
        await using var _a = app;
        await CommentAsync(page, "SECRETCOMMENT");
        await Edit.SaveCleanAsync(app);
        Assert.True(PdfFacts.Of(path).BytesContain("SECRETCOMMENT"));
        await Edit.WaitPageFreeAsync(app, page);
        await OpenAgainAsync(page);
        await page.Locator("#commentPopup .commentPopupDelete").ClickAsync();
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        var after = PdfFacts.Of(path);
        Assert.False(after.BytesContain("SECRETCOMMENT"));
        Assert.Contains(after.Annotations, a => a.Subtype == "Highlight");
        Assert.DoesNotContain(after.Annotations, a => a.Subtype == "Popup");
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-22: the place of the comment follows the zoom, which is no change of the document
    public async Task E_F5_22_zooming_after_a_saved_comment_is_not_a_change()
    {
        using var files = new TempFiles();
        var (app, page, _) = await OpenAsync(files);
        await using var _a = app;
        await CommentAsync(page, Comment, ink: true); // a drawing: its rectangle is padded according to the zoom, and the comment's follows it
        await Edit.SaveCleanAsync(app);
        foreach (var scale in new[] { "2", "0.6", "1.37" })
        {
            await page.EvaluateAsync("s => { PDFViewerApplication.pdfViewer.currentScaleValue = s; }", scale);
            await page.WaitForTimeoutAsync(400);
            await page.Mouse.MoveAsync(5, 300);
            await page.EvaluateAsync("() => document.dispatchEvent(new KeyboardEvent('keyup', { bubbles: true }))"); // the page compares after any gesture
            await page.WaitForTimeoutAsync(500);
        }
        Assert.False(S9.Tab(await app.GetStateAsync()).GetProperty("dirty").GetBoolean());
    }

    // A page reviewed by two people, as Acrobat and Foxit write it: a highlight with a question, a reply to it, a sticky note.
    static byte[] Reviewed()
    {
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 500] /Resources << >> /Annots [4 0 R 5 0 R 7 0 R 8 0 R 9 0 R 10 0 R] >>",
            "<< /Type /Annot /Subtype /Highlight /Rect [58 432 300 460] /QuadPoints [58 460 300 460 58 432 300 432] /C [1 1 0] /T (Anna Keller) /M (D:20261210101500+01'00') /Contents (Is this net of fees?) /Popup 5 0 R /AP << /N 6 0 R >> /F 4 >>",
            "<< /Type /Annot /Subtype /Popup /Rect [400 380 580 460] /Parent 4 0 R /Open false >>",
            "<< /Type /XObject /Subtype /Form /BBox [58 432 300 460] /Length 28 >>\nstream\n1 1 0 rg 58 432 242 28 re f  \nendstream",
            "<< /Type /Annot /Subtype /Text /Rect [320 432 338 450] /IRT 4 0 R /RT /R /T (Ben Morel) /M (D:20261211090000+01'00') /Contents (Yes, net.) /Popup 8 0 R /F 28 >>",
            "<< /Type /Annot /Subtype /Popup /Rect [400 280 580 360] /Parent 7 0 R /Open false >>",
            "<< /Type /Annot /Subtype /Text /Name /Comment /Rect [60 300 80 320] /C [1 0.8 0] /T (Anna Keller) /M (D:20261212101500+01'00') /Contents (Add the benchmark here.) /Popup 10 0 R /F 28 >>",
            "<< /Type /Annot /Subtype /Popup /Rect [400 180 580 260] /Parent 9 0 R /Open false >>",
        ];
        var pdf = new System.Text.StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(System.Globalization.CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append(System.Globalization.CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) pdf.Append(System.Globalization.CultureInfo.InvariantCulture, $"{o:D10} 00000 n \n");
        pdf.Append(System.Globalization.CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return System.Text.Encoding.Latin1.GetBytes(pdf.ToString());
    }

    [Trait("Req", "F4")]
    [Fact(Timeout = 180_000)] // E-F4-09: who wrote what stays visible: author and text of a comment, of the reply to it and of a sticky note
    public async Task E_F4_09_the_comments_of_other_people_are_shown_with_their_author()
    {
        using var files = new TempFiles();
        var path = Path.Combine(files.Dir, "reviewed.pdf");
        File.WriteAllBytes(path, Reviewed());
        await using var app = await AppHost.LaunchAsync([path]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        await Edit.WaitPageFreeAsync(app, page);
        await page.Locator(".textAnnotation").First.WaitForAsync(new() { State = WaitForSelectorState.Attached });
        foreach (var (selector, author, text) in new[]
        {
            (".highlightAnnotation", "Anna Keller", "Is this net of fees?"), (".textAnnotation >> nth=0", "Ben Morel", "Yes, net."), (".textAnnotation >> nth=1", "Anna Keller", "Add the benchmark here."),
        })
        {
            var shown = await ReadAsync(page, selector);
            Assert.StartsWith(author, shown, StringComparison.Ordinal);
            Assert.EndsWith(text, shown, StringComparison.Ordinal);
            await page.Mouse.MoveAsync(5, 600);
            await page.Locator(".popupAnnotation:visible").First.WaitForAsync(new() { State = WaitForSelectorState.Hidden });
        }
        Assert.False(await page.Locator("#editorCommentButton").IsVisibleAsync()); // pdf.js's list leaves out the authors and the notes
        Assert.False(S9.Tab(await app.GetStateAsync()).GetProperty("dirty").GetBoolean());
    }

    [Trait("Req", "F4")]
    [Theory(Timeout = 180_000)] // E-F4-10: on a drawing and on an image too
    [InlineData("Ink", "editorInkButton", ".inkEditor")]
    [InlineData("Stamp", "editorStampButton", ".stampEditor")]
    public async Task E_F4_10_a_drawing_and_an_image_take_a_comment(string subtype, string tool, string editor)
    {
        using var files = new TempFiles();
        var (app, page, path) = await OpenAsync(files);
        await using var _a = app;
        if (subtype == "Ink") await Edit.InkAsync(page);
        else await Edit.PasteImageAsync(page, 200, 100);
        await page.EvaluateAsync("m => PDFViewerApplication.eventBus.dispatch('switchannotationeditormode', { source: null, mode: m })", subtype == "Ink" ? 15 : 13);
        await page.WaitForTimeoutAsync(300);
        Assert.Equal(1, await page.Locator("#" + tool).CountAsync());
        await page.Locator(editor).First.ClickAsync(new() { Force = true });
        await page.Locator(".editToolbar button[data-l10n-id='pdfjs-editor-add-comment-button']").First.ClickAsync();
        await Box(page).FillAsync(Comment);
        await page.Locator("#commentManagerSaveButton").ClickAsync();
        await Edit.SaveCleanAsync(app);
        Assert.Equal(Comment, Qpdf.Text(Assert.Single(Qpdf.Annotations(path, subtype)), "/Contents"));
    }

    [Trait("Req", "F18")]
    [Fact(Timeout = 180_000)] // E-F18-07: every text of the box can be read on its background (contrast of at least 4.5, WCAG AA)
    public async Task E_F18_07_the_comment_box_is_legible_in_the_dark_theme()
    {
        using var files = new TempFiles();
        var (app, page, _) = await OpenAsync(files);
        await using var _a = app;
        await CommentAsync(page, Comment);
        await OpenAgainAsync(page);
        var contrasts = await page.EvaluateAsync<double[]>(@"() => {
            const ctx = Object.assign(document.createElement('canvas'), { width: 1, height: 1 }).getContext('2d', { willReadFrequently: true });
            const over = (...colors) => { ctx.fillStyle = '#fff'; ctx.fillRect(0, 0, 1, 1); for (const c of colors) { ctx.fillStyle = c; ctx.fillRect(0, 0, 1, 1); } return [...ctx.getImageData(0, 0, 1, 1).data].slice(0, 3); };
            const light = rgb => { const [r, g, b] = rgb.map(v => v / 255).map(v => v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4); return 0.2126 * r + 0.7152 * g + 0.0722 * b; };
            const back = getComputedStyle(document.getElementById('commentPopup')).backgroundColor;
            return ['.commentPopupTime', '.commentPopupText'].map(s => {
                const [a, b] = [light(over(back, getComputedStyle(document.querySelector('#commentPopup ' + s)).color)), light(over(back))].sort((x, y) => y - x);
                return (a + 0.05) / (b + 0.05);
            });
        }");
        Assert.All(contrasts, c => Assert.True(c >= 4.5, $"contrast {c:0.0}"));
    }

    [Trait("Req", "S6")]
    [Fact(Timeout = 180_000)] // E-PJ-22: usage no. 29
    public async Task E_PJ_22_the_comment_parts_bridge_uses_exist()
    {
        using var files = new TempFiles();
        var (app, page, _) = await OpenAsync(files);
        await using var _a = app;
        Assert.True(await page.EvaluateAsync<bool>("() => PDFViewerApplicationOptions.get('enableComment')"));
        Assert.True(await page.EvaluateAsync<bool>("() => typeof pdfjsLib.AnnotationLayer === 'function'"));
        Assert.True(await page.EvaluateAsync<bool>("() => document.getElementById('commentManagerSaveButton').disabled"));
        await TypeAsync(page, "x");
        Assert.True(await page.EvaluateAsync<bool>("() => document.getElementById('commentManagerDialog').open && !document.getElementById('commentManagerSaveButton').disabled"));
        await page.Locator("#commentManagerSaveButton").ClickAsync();
        var popup = await page.EvaluateAsync<System.Text.Json.JsonElement>("() => [...PDFViewerApplication.pdfDocument.annotationStorage.serializable.map.values()].find(v => v.popup).popup");
        Assert.Equal("x", popup.GetProperty("contents").GetString());
        Assert.Equal(4, popup.GetProperty("rect").GetArrayLength());
    }
}
