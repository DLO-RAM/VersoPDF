using Microsoft.Playwright;
using VersoPdf.Facts;
using VersoPdf.Testing;
using Xunit;

namespace VersoPdf.E2E;

// Text editing (F24), rotation (F21), comments (F4), the password copy (F26), the text recognition (F27) and the redaction (F28) in one document: what one has not saved yet is never lost to another.
public class FeaturesTogetherTests
{
    static async Task<PagesEnv> OpenAsync(string fixture = "pages-plain.pdf")
    {
        var env = await PagesEnv.OpenAsync(fixture);
        await S9.WaitPolicyAppliedAsync(env.App);
        return env;
    }

    static async Task SaveAsync(PagesEnv env)
    {
        await env.App.CommandAsync("save");
        await Edit.WaitSavedAsync(env.App);
        await env.App.WaitForStateAsync(x => !S9.Tab(x).GetProperty("workingCopy").GetBoolean() && S9.Tab(x).GetProperty("state").GetString() == "Ready", "saved");
    }

    static async Task TurnAsync(PagesEnv env, int position)
    {
        await env.Panel.CheckAsync(position);
        await env.Panel.ClickManageItemAsync("versoRotateRight");
    }

    // Until the first element of the selector has kept its place for 20 frames.
    static Task StillAsync(PagesEnv env, string selector) => env.Page.EvaluateAsync(@"async selector => {
        const at = () => { const b = document.querySelector(selector)?.getBoundingClientRect(); return b ? b.x + ' ' + b.y + ' ' + b.width : ''; };
        for (let same = 0, last = null; same < 20; last = at()) {
            await new Promise(requestAnimationFrame);
            same = at() && at() === last ? same + 1 : 0;
        }
    }", selector);

    // A highlight with a comment, made as the user does.
    static async Task CommentAsync(PagesEnv env, string text)
    {
        await Edit.WaitPageFreeAsync(env.App, env.Page);
        // The side panel is sliding open: a drag over text that still moves highlights nothing.
        await env.Page.EvaluateAsync(@"async () => {
            const at = () => { const b = document.querySelector('#viewer .textLayer span')?.getBoundingClientRect(); return b ? b.x + ' ' + b.y + ' ' + b.width : ''; };
            for (let same = 0, last = null; same < 20; last = at()) {
                await new Promise(requestAnimationFrame);
                same = at() && at() === last ? same + 1 : 0;
            }
        }");
        // As Edit.HighlightAsync, over the first half of the line: on a small screen with the side panel open, the colours of the tool cover its end.
        await Edit.ClickToolbarAsync(env.Page, "editorHighlightButton");
        var words = (await env.Page.Locator("#viewer .textLayer span").First.BoundingBoxAsync())!;
        await env.Page.Mouse.MoveAsync(words.X + 2, words.Y + words.Height / 2);
        await env.Page.Mouse.DownAsync();
        await env.Page.Mouse.MoveAsync(words.X + words.Width / 2, words.Y + words.Height / 2, new() { Steps = 10 });
        await env.Page.Mouse.UpAsync();
        await env.Page.Locator(".highlightEditor").First.WaitForAsync();
        await Edit.ClickToolbarAsync(env.Page, "editorHighlightButton");
        await Edit.ClickToolbarAsync(env.Page, "editorHighlightButton");
        await env.Page.Locator(".highlightEditor").First.ClickAsync();
        await env.Page.Locator(".editToolbar button[data-l10n-id='pdfjs-editor-add-comment-button']").First.ClickAsync();
        await env.Page.Locator("#commentManagerTextInput").FillAsync(text);
        await env.Page.Locator("#commentManagerSaveButton").ClickAsync();
        await Edit.ClickToolbarAsync(env.Page, "editorHighlightButton");
    }

    [Trait("Req", "F5")]
    [Trait("Req", "F24")]
    [Fact(Timeout = 240_000)] // E-F24-26: text typed and not applied, then a rotation from the pages panel: both are in the file
    public async Task E_F24_26_text_being_typed_survives_a_rotation()
    {
        await using var env = await OpenAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        await TextPdf.ModeAsync(env.App);
        await TextPdf.TypeOverAsync(env.App, env.Page, "Page one", _ => "Edited one MARKER-P1");
        await env.Panel.CheckAsync(4); // applies the text, and only that
        await env.Panel.WaitReloadedAsync(env.App, 0, 0);
        await S9.WaitToolsAsync(env.App, "full", "none");
        await TurnAsync(env, 4);
        await env.Panel.WaitReloadedAsync(env.App, 0, 1);
        await SaveAsync(env);
        var after = PdfFacts.Of(env.DocPath);
        Assert.Contains("Edited one", after.PageTexts[0], StringComparison.Ordinal);
        Assert.Equal([0, 90, 0, 90, 0], after.Rotate);
    }

    [Trait("Req", "F5")]
    [Trait("Req", "F26")]
    [Fact(Timeout = 240_000)] // E-F26-05: the copy has the text typed and not applied
    public async Task E_F26_05_text_being_typed_is_in_the_password_copy()
    {
        await using var env = await OpenAsync();
        await TextPdf.ModeAsync(env.App);
        await TextPdf.TypeOverAsync(env.App, env.Page, "Page one", _ => "Edited one MARKER-P1");
        var target = env.Output("copy.pdf");
        await env.App.AnswerNextPromptAsync("pw");
        await env.App.AnswerNextPromptAsync(target);
        await Ribbon.PressAsync(env.App, "password");
        await env.App.WaitForStateAsync(x => S9.Prompts(x, "passwordCopy") == 1, "copy saved");
        var open = env.Output("open.pdf");
        PagesEnv.MakeVariant("--password=pw", "--decrypt", target, open);
        Assert.Contains("Edited one", PdfFacts.Of(open).PageTexts[0], StringComparison.Ordinal);
    }

    [Trait("Req", "F4")]
    [Trait("Req", "F21")]
    [Fact(Timeout = 240_000)] // E-F21-37: a document with a comment, turned and not saved: the comment can be read, not changed; it is in the file after the save
    public async Task E_F21_37_a_comment_waits_for_the_save_of_a_rotation()
    {
        await using var env = await OpenAsync("simple-text.pdf");
        await CommentAsync(env, "Keep me");
        await Edit.SaveCleanAsync(env.App);
        await S9.WaitToolsAsync(env.App, "select", "annotated");
        var reloads = await env.ReloadsAsync();
        await TurnAsync(env, 1);
        await env.Panel.WaitReloadedAsync(env.App, 0, reloads);

        // The page is still sliding after the reload (side panel): a hover where the highlight was opens nothing.
        await StillAsync(env, ".highlightAnnotation");
        await env.Page.Locator(".highlightAnnotation").First.HoverAsync(new() { Force = true });
        await env.Page.Locator(".popupAnnotation:visible .popup", new() { HasText = "Keep me" }).WaitForAsync();
        Assert.Equal(0, await env.Page.Locator("#commentPopup, .annotationCommentButton:visible").CountAsync());
        await Ribbon.PressAsync(env.App, "highlight"); // the tool that would change it waits
        await env.Page.WaitForTimeoutAsync(500);
        Assert.Equal(0, await env.Panel.EditorModeAsync());
        await SaveAsync(env);
        var after = PdfFacts.Of(env.DocPath);
        Assert.Equal(90, after.Rotate[0]);
        Assert.Contains(after.Annotations, a => a is { Subtype: "Highlight", Contents: "Keep me" });
    }

    [Trait("Req", "F24")]
    [Fact(Timeout = 240_000)] // E-F24-25: the text of a page that was turned is refused, with its reason; on the other pages it is edited as before
    public async Task E_F24_25_the_text_of_a_turned_page_is_refused_and_the_others_are_edited()
    {
        await using var env = await OpenAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        var reloads = await env.ReloadsAsync();
        await TurnAsync(env, 3);
        await env.Panel.WaitReloadedAsync(env.App, 0, reloads);
        await SaveAsync(env);
        await env.Page.EvaluateAsync("PDFViewerApplication.page = 3");
        await env.Page.Locator("#viewer .page[data-page-number='3'] .textLayer span:not(.markedContent)").First.WaitForAsync();
        await TextPdf.ModeAsync(env.App);
        await env.Page.Locator("#viewer .page[data-page-number='3'] .textLayer span:not(.markedContent)").First.ClickAsync(new() { Force = true });
        await env.App.WaitForStateAsync(x => S9.Tab(x).GetProperty("textNotice").GetString() == "rotated", "refused as rotated");
        Assert.False(S9.Tab(await env.App.GetStateAsync()).GetProperty("textEditing").GetBoolean());

        await env.Page.EvaluateAsync("PDFViewerApplication.page = 1");
        await TextPdf.TypeOverAsync(env.App, env.Page, "Page one", _ => "Edited one");
        await SaveAsync(env);
        var after = PdfFacts.Of(env.DocPath);
        Assert.Contains("Edited one", after.PageTexts[0], StringComparison.Ordinal);
        Assert.Equal([0, 90, 90, 0, 0], after.Rotate);
    }

    [Trait("Req", "F6")]
    [Trait("Req", "F4")]
    [Fact(Timeout = 240_000)] // E-F6-05: a comment made here, then flattened: said first, and its text is nowhere in the copy
    public async Task E_F6_05_a_flattened_copy_does_not_hide_a_comment_made_here()
    {
        await using var env = await OpenAsync("simple-text.pdf");
        await CommentAsync(env, "HIDDENCOMMENT");
        await Edit.WaitDirtyAsync(env.App, true);
        var target = env.Output("flat.pdf");
        await env.App.AnswerNextPromptAsync(target);
        await env.App.AnswerNextPromptAsync("Continue");
        await env.App.CommandAsync("flatten");
        var s = await env.App.WaitForStateAsync(x => S9.Prompts(x, "flattenWarning") == 1 && x.GetProperty("pendingSaves").GetInt32() == 0 && File.Exists(target), "flattened");
        Assert.Contains("(1 ", S9.LastPrompt(s, "flattenWarning").GetProperty("text").GetString(), StringComparison.Ordinal);
        var after = PdfFacts.Of(target);
        Assert.False(after.BytesContain("HIDDENCOMMENT"));
        Assert.Empty(after.Annotations);
    }

    static readonly string[] s_letter = ["The annual report of the fund", "was sent to the clients in March"];

    // pages-plain.pdf with a scan after its last page.
    static async Task<PagesEnv> OpenWithScanAsync() => await PagesEnv.OpenAsync(transformDoc: path =>
    {
        var dir = Path.GetDirectoryName(path)!;
        var scan = Path.Combine(dir, "scan.pdf");
        File.WriteAllBytes(scan, Scans.Make(dir, new ScanPage(s_letter)).Scan);
        var both = Path.Combine(dir, "both.pdf");
        PagesEnv.MakeVariant(path, "--pages", ".", scan, "--", both);
        File.Move(both, path, overwrite: true);
    });

    static async Task RecogniseAsync(PagesEnv env, string undo)
    {
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "OCR");
        Assert.SkipUnless(Directory.Exists(installed) && Directory.EnumerateDirectories(installed, "en-*").Any(), "Windows has no English text recognition on this PC");
        await Ribbon.PressAsync(env.App, "ocr");
        var s = await env.App.WaitForStateAsync(x => S9.Banner(x) == "pagesUnsaved" && S9.TabState(x) == "Ready" && S9.Tab(x).GetProperty("bannerText").GetString()!.StartsWith("Text recognised", StringComparison.Ordinal), "recognised", 60_000);
        Assert.Equal(["save", undo], S9.Tab(s).GetProperty("bannerButtons").EnumerateArray().Select(b => b.GetString()));
        await AppHost.WaitFirstCanvasAsync(env.Page);
    }

    static ILocator Words(PagesEnv env, int page) => env.Page.Locator($"#viewer .page[data-page-number='{page}'] .textLayer span[role=presentation]", new() { HasText = "annual" });

    [Trait("Req", "F5")]
    [Trait("Req", "F24")]
    [Trait("Req", "F27")]
    [Fact(Timeout = 240_000)] // E-F27-11: text typed and not applied, then a rotation, then the recognition, nothing saved in between: all are in the file
    public async Task E_F27_11_text_typed_and_a_rotation_are_kept_by_the_recognition()
    {
        await using var env = await OpenWithScanAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        await TurnAsync(env, 6);
        await env.Panel.WaitReloadedAsync(env.App, 0, 0);
        await S9.WaitPolicyAppliedAsync(env.App);
        await env.Page.EvaluateAsync("PDFViewerApplication.page = 1"); // the turned page is the one shown
        await TextPdf.ModeAsync(env.App);
        await TextPdf.TypeOverAsync(env.App, env.Page, "Page one", _ => "Edited one MARKER-P1");
        await RecogniseAsync(env, "undoPages");
        Assert.False(S9.Tab(await env.App.GetStateAsync()).GetProperty("textMode").GetBoolean());
        await SaveAsync(env);
        var after = PdfFacts.Of(env.DocPath);
        Assert.Contains("Edited one", after.PageTexts[0], StringComparison.Ordinal);
        Assert.Equal([0, 90, 0, 0, 0, 90], after.Rotate);
        Assert.Equal(string.Join(" ", s_letter), string.Join(" ", Scans.Words(env.DocPath, 6).Select(w => w.Text)));
        Assert.Equal(0, after.CheckExitCode);
    }

    [Trait("Req", "F4")]
    [Trait("Req", "F24")]
    [Trait("Req", "F26")]
    [Trait("Req", "F27")]
    [Fact(Timeout = 240_000)] // E-F27-12: recognised words take a highlight and a comment, are not edited as text, and are in a password copy and a flattened one
    public async Task E_F27_12_recognised_text_works_with_the_other_tools()
    {
        await using var env = await OpenWithScanAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        await RecogniseAsync(env, "removeOcr");
        var target = env.Output("copy.pdf");
        await env.App.AnswerNextPromptAsync("pw");
        await env.App.AnswerNextPromptAsync(target);
        await Ribbon.PressAsync(env.App, "password");
        await env.App.WaitForStateAsync(x => S9.Prompts(x, "passwordCopy") == 1, "copy saved");
        var open = env.Output("open.pdf");
        PagesEnv.MakeVariant("--password=pw", "--decrypt", target, open);
        Assert.Equal("The", Scans.Words(open, 6)[0].Text);

        await SaveAsync(env);
        await env.Page.EvaluateAsync("PDFViewerApplication.page = 6");
        await Words(env, 6).First.WaitForAsync();
        await TextPdf.ModeAsync(env.App);
        await Words(env, 6).First.ClickAsync(new() { Force = true });
        await env.App.WaitForStateAsync(x => S9.Tab(x).GetProperty("textNotice").GetString() == "scanned", "refused as scanned");
        Assert.False(S9.Tab(await env.App.GetStateAsync()).GetProperty("textEditing").GetBoolean());
        await env.App.CommandAsync("bannerAction", new { index = 0, action = "textDone" });

        await Edit.ClickToolbarAsync(env.Page, "editorHighlightButton");
        await Words(env, 6).First.WaitForAsync();
        // The page is drawn again once the banner has gone: the line is read when it has stopped moving.
        await env.Page.EvaluateAsync(@"async () => {
            const at = () => { const b = [...document.querySelectorAll('.page[data-page-number=""6""] .textLayer span[role=presentation]')].find(e => e.textContent.includes('annual'))?.getBoundingClientRect(); return b ? b.x + ' ' + b.y + ' ' + b.width : ''; };
            for (let same = 0, last = null; same < 30; last = at()) {
                await new Promise(requestAnimationFrame);
                same = at() && at() === last ? same + 1 : 0;
            }
        }");
        var line = (await Words(env, 6).First.BoundingBoxAsync())!;
        await env.Page.Mouse.MoveAsync(line.X + 2, line.Y + line.Height / 2);
        await env.Page.Mouse.DownAsync();
        await env.Page.Mouse.MoveAsync(line.X + line.Width - 2, line.Y + line.Height / 2, new() { Steps = 8 });
        await env.Page.Mouse.UpAsync();
        await env.Page.Locator(".page[data-page-number='6'] .highlightEditor").WaitForAsync();
        await Edit.ClickToolbarAsync(env.Page, "editorHighlightButton");
        await Edit.WaitDirtyAsync(env.App, true);
        var flat = env.Output("flat.pdf");
        await env.App.AnswerNextPromptAsync(flat);
        await env.App.CommandAsync("flatten");
        await env.App.WaitForStateAsync(x => x.GetProperty("pendingSaves").GetInt32() == 0 && File.Exists(flat), "flattened");
        Assert.Equal(string.Join(" ", s_letter), string.Join(" ", Scans.Words(flat, 6).Select(w => w.Text)));
        await Edit.SaveCleanAsync(env.App);
        var after = PdfFacts.Of(env.DocPath);
        Assert.Contains(after.Annotations, a => a is { Page: 6, Subtype: "Highlight" });
        Assert.Equal("The", Scans.Words(env.DocPath, 6)[0].Text);
    }

    // The area of some words of a page, as a user would drag over them: points from the top left corner.
    static async Task<double[]> AreaAsync(IPage page, int number, string text) => await page.EvaluateAsync<double[]>("""
        async ([number, text]) => {
          const p = await PDFViewerApplication.pdfDocument.getPage(number), view = p.getViewport({ scale: 1 });
          const item = (await p.getTextContent()).items.find(i => i.str.includes(text)), at = item.str.indexOf(text), [size, , , , x, y] = item.transform;
          const from = x + item.width * at / item.str.length, to = x + item.width * (at + text.length) / item.str.length;
          return [from - 1, view.height - y - size, to + 1, view.height - y + size * 0.4];
        }
        """, new object[] { number, text });

    static async Task MarkAsync(AppHost app, IPage page, int number, string text, int marks)
    {
        var a = await AreaAsync(page, number, text);
        await RedactionTests.DragAsync(page, number, a[0], a[1], a[2], a[3]);
        await RedactionTests.WaitMarksAsync(app, marks);
    }

    static IReadOnlyList<string> Found(string path, params string[] words) => Secrets.Found(PdfFacts.QpdfExe, File.ReadAllBytes(path), words);

    [Trait("Req", "F5")]
    [Trait("Req", "F24")]
    [Trait("Req", "F26")]
    [Trait("Req", "F28")]
    [Fact(Timeout = 240_000)] // E-F28-21: text typed and not applied, nothing saved: it is applied, can be blacked out, and neither it nor what it replaced is in the copy
    public async Task E_F28_21_text_being_typed_can_be_blacked_out()
    {
        await using var env = await OpenAsync();
        var sha = Qpdf.Sha(env.DocPath);
        await S9.WaitToolsAsync(env.App, "full", "none");
        await TextPdf.ModeAsync(env.App);
        await TextPdf.TypeOverAsync(env.App, env.Page, "Page one", _ => "Paid to John Smith MARKER-P1");
        await RedactionTests.StartAsync(env.App, env.Page);
        var s = await env.App.GetStateAsync();
        Assert.False(S9.Tab(s).GetProperty("textMode").GetBoolean());
        await env.App.CommandAsync("editText"); // not while something is marked
        await MarkAsync(env.App, env.Page, 1, "John Smith", 1);
        Assert.False(S9.Tab(await env.App.GetStateAsync()).GetProperty("textMode").GetBoolean());

        await env.App.AnswerNextPromptAsync("No");
        await Ribbon.PressAsync(env.App, "password");
        s = await env.App.WaitForStateAsync(x => S9.Prompts(x, "redactSaveMarked") == 1, "asked before a password copy");
        Assert.Equal(0, S9.Prompts(s, "password"));
        await env.App.AnswerNextPromptAsync("No");
        await Ribbon.PressAsync(env.App, "combine");
        s = await env.App.WaitForStateAsync(x => S9.Prompts(x, "redactSaveMarked") == 2, "asked before combining");
        Assert.Equal(0, S9.Prompts(s, "combineFiles"));

        var target = env.Output("redacted.pdf");
        s = await RedactionTests.SaveCopyAsync(env.App, target);
        Assert.Equal(0, S9.Prompts(s, "redactSaveFirst"));
        Assert.Empty(Found(target, "Smith", "Page one", "MARKER-P1"));
        Assert.Contains("MARKER-P2", PdfFacts.Of(target).PageTexts[1], StringComparison.Ordinal);
        Assert.Equal(sha, Qpdf.Sha(env.DocPath));
        Assert.True(S9.Tab(s).GetProperty("workingCopy").GetBoolean());
        await env.App.CommandAsync("activateTab", new { index = 0 });
        await SaveAsync(env);
        Assert.Contains("John Smith", PdfFacts.Of(env.DocPath).PageTexts[0], StringComparison.Ordinal);
    }

    [Trait("Req", "F27")]
    [Trait("Req", "F28")]
    [Fact(Timeout = 240_000)] // E-F28-22: the recognised words of a scan go with the page; recognised again in the copy, only what is still seen comes back
    public async Task E_F28_22_a_recognised_scan_can_be_blacked_out_and_the_copy_searched_again()
    {
        await using var env = await OpenWithScanAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        await RecogniseAsync(env, "removeOcr");
        await RedactionTests.StartAsync(env.App, env.Page);
        await MarkAsync(env.App, env.Page, 6, s_letter[1], 1); // a whole line: half a letter left beside the black would be read in one way or another
        var target = env.Output("redacted.pdf");
        await RedactionTests.SaveCopyAsync(env.App, target);
        Assert.Empty(Scans.Words(target, 6));
        Assert.Empty(Found(target, "/VersoOcr"));

        await env.App.CommandAsync("activateTab", new { index = 1 });
        var copy = await env.App.GetPageByOriginAsync(S9.Tab(await env.App.GetStateAsync(), 1).GetProperty("origin").GetString()!);
        await AppHost.WaitFirstCanvasAsync(copy);
        await Ribbon.PressAsync(env.App, "ocr");
        await env.App.WaitForStateAsync(x => S9.TabCount(x) == 2 && S9.Tab(x, 1).GetProperty("workingCopy").GetBoolean() && S9.TabState(x, 1) == "Ready", "recognised", 60_000);
        await env.App.CommandAsync("save");
        await env.App.WaitForStateAsync(x => x.GetProperty("pendingSaves").GetInt32() == 0 && !S9.Tab(x, 1).GetProperty("workingCopy").GetBoolean(), "saved");
        Assert.Equal(s_letter[0], string.Join(" ", Scans.Words(target, 6).Select(w => w.Text)));
    }

    [Trait("Req", "F4")]
    [Trait("Req", "F28")]
    [Fact(Timeout = 240_000)] // E-F28-23: a comment made here on a marked page is nowhere in the copy, its highlight is in the picture
    public async Task E_F28_23_a_comment_of_a_marked_page_is_gone()
    {
        await using var env = await OpenAsync("simple-text.pdf");
        await CommentAsync(env, "HIDDENCOMMENT");
        await Edit.SaveCleanAsync(env.App);
        Assert.Equal(["HIDDENCOMMENT"], Found(env.DocPath, "HIDDENCOMMENT"));
        await RedactionTests.StartAsync(env.App, env.Page);
        await RedactionTests.DragAsync(env.Page, 1, 300, 500, 400, 600);
        await RedactionTests.WaitMarksAsync(env.App, 1);
        var target = env.Output("redacted.pdf");
        await RedactionTests.SaveCopyAsync(env.App, target);
        Assert.Empty(Found(target, "HIDDENCOMMENT", "/Highlight", "/Annots"));
        Assert.Equal(["/DeviceRGB"], Found(target, "/DeviceRGB", "/DeviceGray")); // the colour of the highlight
    }
}
