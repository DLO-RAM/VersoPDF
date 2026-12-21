using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Playwright;
using VersoPdf.Facts;
using VersoPdf.Testing;
using Xunit;

namespace VersoPdf.E2E;

// F28: "Redact" in pdf.js's "»" menu. Test-mode contract: banner "redact" (buttons redactCopy, redactStop, then redactCancel while the copy is made),
// prompt kinds redactedCopy ("SaveCopy", "AllPages"; redactedCopyAll when every page is a picture already), redactSaveMarked, redactCloseMarked,
// redactSaveFirst, redactTryAll, redactLost, redactError with its code; state.tabs[i].{redactMode, marks, marksPending, redacting}. The judge is the saved file.
public class RedactionTests
{
    static async Task<(AppHost App, IPage Page)> OpenAsync(params string[] paths)
    {
        var app = await AppHost.LaunchAsync(paths);
        await app.WaitForTabAsync("Ready", paths.Length);
        return (app, await TabAsync(app, 0));
    }

    static async Task<IPage> TabAsync(AppHost app, int index)
    {
        await app.CommandAsync("activateTab", new { index });
        var page = await app.GetPageByOriginAsync(S9.Tab(await app.GetStateAsync(), index).GetProperty("origin").GetString()!);
        await AppHost.WaitFirstCanvasAsync(page);
        return page;
    }

    internal static async Task StartAsync(AppHost app, IPage page, string zoom = "page-fit")
    {
        await page.EvaluateAsync("z => { PDFViewerApplication.pdfViewer.currentScaleValue = z; }", zoom);
        await Ribbon.PressAsync(app, "redact");
        var s = await app.WaitForStateAsync(x => S9.Tab(x, S9.Active(x)).GetProperty("redactMode").GetBoolean(), "marking");
        Assert.Equal("redact", S9.Banner(s, S9.Active(s)));
        // The banner takes some of the view's height: pdf.js fits the page again and goes back to where it was.
        await page.EvaluateAsync("""
            async () => {
              const { pdfViewer } = PDFViewerApplication, at = () => [pdfViewer.container.clientHeight, pdfViewer.container.scrollTop, pdfViewer.currentScale].join();
              for (let same = 0, last = at(); same < 10; last = at()) {
                await new Promise(r => setTimeout(r, 50));
                same = at() === last ? same + 1 : 0;
              }
            }
            """);
    }

    // Where a point of a page is on the screen; x, y: points from the top left corner of the page as shown.
    static async Task<(float X, float Y)> PointAsync(IPage page, int number, double x, double y)
    {
        var p = await page.EvaluateAsync<double[]>("""
            async ([n, x, y]) => {
              const view = PDFViewerApplication.pdfViewer.getPageView(n - 1), container = PDFViewerApplication.pdfViewer.container;
              PDFViewerApplication.page = n;
              while (view.renderingState !== 3) {
                await new Promise(r => setTimeout(r, 100));
                if (PDFViewerApplication.page !== n) PDFViewerApplication.page = n; // the banner that appears resizes the view, which goes back to where it was
              }
              const at = () => {
                const r = view.div.getBoundingClientRect(), k = view.div.clientWidth / (view.viewport.width / view.viewport.scale) ;
                return [r.left + view.div.clientLeft + x * k, r.top + view.div.clientTop + y * k];
              };
              const c = container.getBoundingClientRect(), [px, py] = at();
              if (py < c.top + 20 || py > c.bottom - 20) container.scrollTop += py - (c.top + c.bottom) / 2;
              if (px < c.left + 20 || px > c.right - 20) container.scrollLeft += px - (c.left + c.right) / 2;
              await new Promise(r => setTimeout(r, 100));
              return at();
            }
            """, new double[] { number, x, y });
        return ((float)p[0], (float)p[1]);
    }

    // A real drag over an area of the page as shown (points from its top left corner).
    internal static async Task DragAsync(IPage page, int number, double x0, double y0, double x1, double y1, bool release = true)
    {
        var (fromX, fromY) = await PointAsync(page, number, x0, y0);
        var k = await page.EvaluateAsync<double>("n => { const v = PDFViewerApplication.pdfViewer.getPageView(n - 1); return v.div.clientWidth / (v.viewport.width / v.viewport.scale); }", number);
        await page.Mouse.MoveAsync(fromX, fromY);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(fromX + (float)((x1 - x0) * k), fromY + (float)((y1 - y0) * k), new() { Steps = 5 });
        if (release) await page.Mouse.UpAsync();
    }

    internal static Task<JsonElement> WaitMarksAsync(AppHost app, int count, int tab = 0) =>
        app.WaitForStateAsync(x => S9.Tab(x, tab).GetProperty("marks").GetInt32() == count, $"{count} marks");

    // The page being drawn, as the banner says; null when it says something else.
    static int? Progress(JsonElement state) =>
        System.Text.RegularExpressions.Regex.Match(S9.Tab(state).GetProperty("bannerText").GetString()!, @"^Making the redacted copy: page (\d+) of \d+$") is { Success: true } m
            ? int.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture) : null;

    // While marking, the ribbon's Redact tab (F29) takes the place of the banner: what it says, its buttons. The ribbon acts on the tab shown.
    static async Task CopyAsync(AppHost app, int tab = 0)
    {
        Assert.Equal(tab, S9.Active(await app.GetStateAsync()));
        await Ribbon.PressAsync(app, "redactSave");
    }

    static Task StopAsync(AppHost app) => app.CommandAsync("ribbon", new { id = "redactStop" });

    static string Said(JsonElement state) => Item(state, "redact").GetProperty("text").GetString()!;

    static JsonElement Item(JsonElement state, string id) => state.GetProperty("ribbon").GetProperty("items").EnumerateArray().First(i => i.GetProperty("id").GetString() == id);

    // Asks for the copy, answers what is asked at its end, and waits for the copy's own tab.
    internal static async Task<JsonElement> SaveCopyAsync(AppHost app, string target, params string[] before)
    {
        foreach (var answer in before) await app.AnswerNextPromptAsync(answer);
        await app.AnswerNextPromptAsync("SaveCopy");
        await app.AnswerNextPromptAsync(target);
        var tabs = S9.TabCount(await app.GetStateAsync());
        await CopyAsync(app);
        var s = await app.WaitForStateAsync(x => S9.TabCount(x) == tabs + 1 && S9.TabState(x, tabs) == "Ready" && !S9.Tab(x).GetProperty("redacting").GetBoolean(), "copy opened", 120_000);
        Assert.Equal(target, S9.TabPaths(s)[tabs]);
        return s;
    }

    static string Text(JsonElement state, string kind = "redactedCopy") => S9.LastPrompt(state, kind).GetProperty("text").GetString()!;

    static string Write(TempFiles files, string name, byte[] pdf)
    {
        var path = Path.Combine(files.Dir, name);
        File.WriteAllBytes(path, pdf);
        return path;
    }

    static IReadOnlyList<string> Found(string path, params string[] words) => Secrets.Found(PdfFacts.QpdfExe, File.ReadAllBytes(path), words);

    // A page as mutool shows it, one grey value a point.
    static (int Width, int Height, byte[] Grey) Picture(string pdf, int page)
    {
        var picture = pdf + ".pgm";
        Assert.Equal(0, PdfFacts.Run(PdfFacts.MutoolExe, "draw", "-q", "-F", "pgm", "-c", "gray", "-r", "72", "-o", picture, pdf, page.ToString(CultureInfo.InvariantCulture)).Code);
        var bytes = File.ReadAllBytes(picture);
        File.Delete(picture);
        var head = Encoding.ASCII.GetString(bytes, 0, 32).Split('\n', ' ');
        int w = int.Parse(head[1], CultureInfo.InvariantCulture), h = int.Parse(head[2], CultureInfo.InvariantCulture);
        return (w, h, bytes[^(w * h)..]);
    }

    // Black inside the area (points from the top left corner), and not around it.
    static void AssertBlack(string pdf, int page, int x0, int y0, int x1, int y1)
    {
        var (w, _, grey) = Picture(pdf, page);
        for (var y = y0 + 2; y < y1 - 2; y++)
        {
            for (var x = x0 + 2; x < x1 - 2; x++) Assert.True(grey[y * w + x] < 30, $"page {page}: ({x}, {y}) is {grey[y * w + x]}");
        }
        foreach (var (x, y) in new[] { (x0 - 4, (y0 + y1) / 2), (x1 + 4, (y0 + y1) / 2), ((x0 + x1) / 2, y0 - 4), ((x0 + x1) / 2, y1 + 4) })
            Assert.True(grey[y * w + x] > 200, $"page {page}: ({x}, {y}) is {grey[y * w + x]}");
    }

    // Pages of text: each line where it says, in points from the bottom left corner, 20 points high.
    static byte[] Document(string[] notes, params (int X, int Y, string Text)[][] pages)
    {
        var pdf = new PdfSource();
        int root = pdf.Reserve(), tree = pdf.Reserve();
        var font = pdf.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        var numbers = pages.Select(_ => pdf.Reserve()).ToList();
        for (var i = 0; i < pages.Length; i++)
        {
            var text = string.Concat(pages[i].Select(l => $"BT /F1 20 Tf {l.X} {l.Y} Td ({l.Text}) Tj ET\n"));
            var note = i < notes.Length && notes[i].Length > 0 ? $"/Annots [<< /Type /Annot /Subtype /Text /Rect [500 700 520 720] /F 4 /Contents ({notes[i]}) >>]" : "";
            pdf.Set(numbers[i], $"<< /Type /Page /Parent {tree} 0 R /Resources << /Font << /F1 {font} 0 R >> >> /Contents {pdf.Stream("", text)} 0 R {note} >>");
        }
        pdf.Set(tree, $"<< /Type /Pages /Kids [{string.Join(" ", numbers.Select(n => n + " 0 R"))}] /Count {pages.Length} /MediaBox [0 0 600 800] >>");
        pdf.Set(root, $"<< /Type /Catalog /Pages {tree} 0 R >>");
        return pdf.Write(root);
    }

    [Trait("Req", "F28")]
    [Fact(Timeout = 240_000)] // E-F28-01: from the menu to the saved copy; the document itself is not touched
    public async Task E_F28_01_what_is_marked_is_gone_from_the_copy_and_the_document_is_unchanged()
    {
        using var files = new TempFiles();
        var path = Write(files, "contract.pdf", Secrets.Make());
        var target = Path.Combine(files.Dir, "for the client.pdf");
        var sha = Qpdf.Sha(path);
        var (app, page) = await OpenAsync(path);
        await using var _a = app;
        await StartAsync(app, page);
        await DragAsync(page, 1, 40, 75, 250, 110);
        var s = await WaitMarksAsync(app, 1);
        Assert.Contains("not blacked out until", Said(s), StringComparison.OrdinalIgnoreCase);
        Assert.All(new[] { "redactSave", "redactStop" }, id => Assert.True(Item(s, id).GetProperty("enabled").GetBoolean(), id));
        Assert.False(S9.Tab(s).GetProperty("dirty").GetBoolean());

        s = await SaveCopyAsync(app, target);
        Assert.Equal("contract (redacted).pdf", S9.LastPrompt(s, "saveFile").GetProperty("text").GetString());
        Assert.Contains("in black: 1.", Text(s), StringComparison.Ordinal);
        Assert.DoesNotContain("Warning", Text(s), StringComparison.Ordinal);
        Assert.Equal(sha, Qpdf.Sha(path));
        Assert.Equal(Secrets.All, Found(path, Secrets.All));
        Assert.Empty(Found(target, "SECRET"));
        Assert.Equal(["KEPT-PAGE2", "KEPT-SENSITIVITY"], Found(target, "KEPT-PAGE2", "KEPT-SENSITIVITY"));
        AssertBlack(target, 1, 40, 75, 250, 110);
        Assert.Equal(0, PdfFacts.Of(target).CheckExitCode);
        // 300 dpi, whatever the zoom on the screen.
        Assert.Contains(Qpdf.Dictionaries(target), d => Qpdf.Str(d, "/Subtype") == "/Image" && d.GetProperty("/Width").GetInt32() == 2500 && d.GetProperty("/Height").GetInt32() == 3333);

        // The marks stay, in case something was forgotten, and no longer hold the tab back.
        Assert.Equal(1, S9.Tab(s).GetProperty("marks").GetInt32());
        Assert.False(S9.Tab(s).GetProperty("marksPending").GetBoolean());
        await app.CommandAsync("closeTab", new { index = 0 });
        s = await app.WaitForStateAsync(x => S9.TabCount(x) == 1, "closed");
        Assert.Equal(0, S9.Prompts(s, "redactCloseMarked"));
    }

    [Trait("Req", "F5")]
    [Trait("Req", "F28")]
    [Fact(Timeout = 180_000)] // E-F28-02: a document only marked is not safe to send: said at each save and at the close
    public async Task E_F28_02_saving_or_closing_a_document_only_marked_asks()
    {
        using var files = new TempFiles();
        var path = files.Pdf("a.pdf", "three-pages.pdf");
        var sha = Qpdf.Sha(path);
        var (app, page) = await OpenAsync(path, files.Pdf("b.pdf"));
        await using var _a = app;
        await StartAsync(app, page);
        await DragAsync(page, 1, 50, 50, 200, 150);
        await WaitMarksAsync(app, 1);
        await app.AnswerNextPromptAsync("No");
        await app.CommandAsync("save");
        var s = await app.WaitForStateAsync(x => S9.Prompts(x, "redactSaveMarked") == 1, "asked at the save");
        Assert.Contains("not blacked out", Text(s, "redactSaveMarked"), StringComparison.Ordinal);
        Assert.Equal(sha, Qpdf.Sha(path));
        await app.AnswerNextPromptAsync("No");
        await app.CommandAsync("closeTab", new { index = 0 });
        s = await app.WaitForStateAsync(x => S9.Prompts(x, "redactCloseMarked") == 1, "asked at the close");
        Assert.Contains("a.pdf", Text(s, "redactCloseMarked"), StringComparison.Ordinal);
        Assert.Equal(2, S9.TabCount(s));
        Assert.Equal(1, S9.Tab(s).GetProperty("marks").GetInt32());

        await app.AnswerNextPromptAsync("No");
        await app.CommandAsync("closeWindow");
        s = await app.WaitForStateAsync(x => S9.Prompts(x, "redactCloseMarked") == 2, "asked at the window's close");
        Assert.Equal(2, S9.TabCount(s));
        await app.AnswerNextPromptAsync("Yes");
        await app.CommandAsync("closeTab", new { index = 0 });
        await app.WaitForStateAsync(x => S9.TabCount(x) == 1, "closed");
    }

    [Trait("Req", "F28")]
    [Fact(Timeout = 180_000)] // E-F28-03: whatever the line ends, the case and the punctuation; in a comment too; "Johnson Smithers" is someone else
    public async Task E_F28_03_the_same_words_elsewhere_are_said_before_the_copy_is_saved()
    {
        using var files = new TempFiles();
        var path = Write(files, "Letter to john smith.pdf", Document(["", "Ask John Smith."],
            [(50, 700, "Paid to John Smith, Geneva")], [(50, 700, "Nothing here")], [(50, 700, "our client JOHN"), (50, 670, "Smith agreed")], [(50, 700, "Johnson Smithers"), (50, 670, "John and Smith"), (50, 640, "John Smithers"), (50, 610, "Littlejohn Smith")]));
        var (app, page) = await OpenAsync(path);
        await using var _a = app;
        await StartAsync(app, page);
        await DragAsync(page, 1, 126, 80, 232, 106); // "John Smith,"
        await WaitMarksAsync(app, 1);
        var s = await SaveCopyAsync(app, Path.Combine(files.Dir, "copy.pdf"));
        Assert.Contains("can still be read on these pages: 2-3.", Text(s), StringComparison.Ordinal);
        Assert.Contains("the name of the file says", Text(s), StringComparison.Ordinal);
    }

    [Trait("Req", "F28")]
    [Theory(Timeout = 180_000)] // E-F28-04: the black is where the user put it, whatever the page's rotation, the one of the view, and the zoom
    [InlineData(0, "page-fit")]
    [InlineData(90, "page-fit")]
    [InlineData(0, "2.5")]
    [InlineData(270, "1.5")]
    public async Task E_F28_04_a_turned_page_is_black_where_it_was_marked(int view, string zoom)
    {
        using var files = new TempFiles();
        var path = Write(files, "turned.pdf", Secrets.Make());
        var target = Path.Combine(files.Dir, "copy.pdf");
        var (app, page) = await OpenAsync(path);
        await using var _a = app;
        await page.EvaluateAsync("r => { PDFViewerApplication.pdfViewer.pagesRotation = r; }", view);
        await StartAsync(app, page, zoom);
        // Page 4 is 800 x 600 as shown (/Rotate 90); its line runs down from (700, 50) to about (700, 180).
        (int X0, int Y0, int X1, int Y1) area = (690, 40, 730, 190);
        var (ax, ay, bx, by) = view switch { 90 => (600 - area.Y1, area.X0, 600 - area.Y0, area.X1), 270 => (area.Y0, 800 - area.X1, area.Y1, 800 - area.X0), _ => area };
        await DragAsync(page, 4, ax, ay, bx, by);
        await WaitMarksAsync(app, 1);
        await SaveCopyAsync(app, target);
        AssertBlack(target, 4, area.X0, area.Y0, area.X1, area.Y1);
        Assert.Empty(Found(target, "KEPT-PAGE4"));
        Assert.Contains("KEPT-PAGE3", PdfFacts.Of(target).PageTexts[2], StringComparison.Ordinal);
    }

    [Trait("Req", "F28")]
    [Fact(Timeout = 180_000)] // E-F28-05
    public async Task E_F28_05_marks_can_be_taken_back()
    {
        using var files = new TempFiles();
        var (app, page) = await OpenAsync(files.Pdf("a.pdf", "three-pages.pdf"));
        await using var _a = app;
        await StartAsync(app, page);
        await DragAsync(page, 1, 50, 50, 200, 150);
        await WaitMarksAsync(app, 1);
        await DragAsync(page, 2, 50, 50, 200, 150);
        await DragAsync(page, 2, 250, 50, 350, 150);
        var s = await WaitMarksAsync(app, 3);
        Assert.StartsWith("3 areas", Said(s), StringComparison.Ordinal);
        await page.Keyboard.PressAsync("Control+z");
        await WaitMarksAsync(app, 2);
        await page.Locator(".page[data-page-number='2'] .versoMark button").ClickAsync();
        await WaitMarksAsync(app, 1);
        Assert.Equal(0, await page.Locator(".page[data-page-number='2'] .versoMark").CountAsync());

        // A click is not a mark, and Escape gives a drag up.
        var (x, y) = await PointAsync(page, 1, 300, 300);
        await page.Mouse.ClickAsync(x, y);
        await DragAsync(page, 1, 300, 300, 400, 400, release: false);
        await page.Locator(".page[data-page-number='1'] .versoMark").Nth(1).WaitForAsync();
        await page.Keyboard.PressAsync("Escape");
        await page.Mouse.UpAsync();
        Assert.Equal(1, await page.Locator(".page[data-page-number='1'] .versoMark").CountAsync());
        await WaitMarksAsync(app, 1);

        // A zoom draws the page again: the mark is still there, at its place.
        await page.EvaluateAsync("() => { PDFViewerApplication.pdfViewer.currentScaleValue = '2'; }");
        await page.WaitForFunctionAsync("""
            () => {
              const page = document.querySelector(".page[data-page-number='1']"), mark = page.querySelector(".versoMark"), view = PDFViewerApplication.pdfViewer.getPageView(0);
              if (!mark || view.renderingState !== 3) return false;
              const m = mark.getBoundingClientRect(), p = page.getBoundingClientRect(), k = page.clientWidth / (view.viewport.width / view.viewport.scale);
              return Math.abs((m.left - p.left) / k - 50) < 8 && Math.abs((m.width) / k - 150) < 5;
            }
            """);
        await StopAsync(app);
        await app.WaitForStateAsync(v => !S9.Tab(v).GetProperty("redactMode").GetBoolean() && S9.Banner(v) == "none" && S9.Tab(v).GetProperty("marks").GetInt32() == 0, "stopped");
        Assert.Equal(0, await page.Locator(".versoMark").CountAsync());
    }

    [Trait("Req", "F28")]
    [Fact(Timeout = 240_000)] // E-F28-06
    public async Task E_F28_06_every_page_can_be_made_a_picture()
    {
        using var files = new TempFiles();
        var path = Write(files, "contract.pdf", Secrets.Make());
        var target = Path.Combine(files.Dir, "pictures.pdf");
        var (app, page) = await OpenAsync(path);
        await using var _a = app;
        await StartAsync(app, page);
        await DragAsync(page, 2, 40, 75, 200, 110);
        await WaitMarksAsync(app, 1);
        var s = await SaveCopyAsync(app, target, "AllPages");
        Assert.Contains("Every page is now a picture", Text(s, "redactedCopyAll"), StringComparison.Ordinal);
        Assert.Empty(Found(target, "SECRET", "KEPT-PAGE", "KEPT-VALUE", "KEPT-COMMENT", "/Font"));
        Assert.All(PdfFacts.Of(target).PageTexts, t => Assert.Equal("", t.Trim()));
        AssertBlack(target, 2, 40, 75, 200, 110);
        var (_, _, grey) = Picture(target, 3);
        Assert.Contains(grey, g => g < 100); // still its picture
    }

    [Trait("Req", "F28")]
    [Fact(Timeout = 240_000)] // E-F28-07: see I-F28-07
    public async Task E_F28_07_a_page_that_shares_the_marked_page_s_content_is_a_picture_too_and_it_is_said()
    {
        using var files = new TempFiles();
        var path = Write(files, "cut.pdf", Secrets.Make(sharedContent: true));
        var target = Path.Combine(files.Dir, "copy.pdf");
        var (app, page) = await OpenAsync(path);
        await using var _a = app;
        await StartAsync(app, page);
        await DragAsync(page, 1, 40, 75, 250, 110);
        await WaitMarksAsync(app, 1);
        var s = await SaveCopyAsync(app, target);
        Assert.Contains("share their content with a page you marked: 5.", Text(s), StringComparison.Ordinal);
        Assert.Empty(Found(target, "SECRET"));
    }

    [Trait("Req", "F5")]
    [Trait("Req", "F28")]
    [Fact(Timeout = 240_000)] // E-F28-08: comments are part of the picture, as printed
    public async Task E_F28_08_unsaved_changes_are_saved_first_and_are_in_the_picture()
    {
        using var files = new TempFiles();
        var blank = Document([], [(50, 60, "At the bottom")]);
        var path = Write(files, "a.pdf", blank);
        var target = Path.Combine(files.Dir, "copy.pdf");
        var (app, page) = await OpenAsync(path);
        await using var _a = app;
        await Edit.FreeTextAsync(page, "XXXXXXXXXXXXXXXX");
        await app.WaitForStateAsync(x => S9.Tab(x).GetProperty("dirty").GetBoolean(), "modified");
        await StartAsync(app, page);
        await DragAsync(page, 1, 400, 600, 500, 700);
        await WaitMarksAsync(app, 1);
        var sha = Qpdf.Sha(path);
        await CopyAsync(app);
        await app.WaitForStateAsync(x => S9.Prompts(x, "redactSaveFirst") == 1, "asked");
        Assert.Equal(sha, Qpdf.Sha(path)); // no answer: nothing
        var s = await SaveCopyAsync(app, target, "Yes");
        Assert.NotEqual(sha, Qpdf.Sha(path));
        Assert.False(S9.Tab(s).GetProperty("dirty").GetBoolean());
        // Where the text was added: nothing in the page itself, the text in its picture.
        var rect = Assert.Single(Qpdf.Annotations(path, "FreeText")).GetProperty("/Rect").EnumerateArray().Select(v => (int)v.GetDouble()).ToArray();
        int Dark(string pdf) => Picture(pdf, 1) is var (w, h, grey) ? grey.Where((g, i) => g < 160 && i % w > rect[0] && i % w < rect[2] && i / w > h - rect[3] && i / w < h - rect[1]).Count() : 0;
        Assert.Equal(0, Dark(Write(files, "as it was.pdf", blank)));
        Assert.Empty(Qpdf.Annotations(target, "FreeText"));
        Assert.InRange(Dark(target), 20, 5000);
    }

    [Trait("Req", "F28")]
    [Trait("Req", "S6")]
    [Fact(Timeout = 300_000)] // E-F28-09, E-PJ-24: in a hidden tab too, which gets no animation frame; cancelled, then made
    public async Task E_PJ_24_E_F28_09_a_long_copy_shows_its_progress_and_can_be_cancelled()
    {
        using var files = new TempFiles();
        var path = Write(files, "long.pdf", Document([], [.. Enumerable.Range(1, 30).Select(i => new[] { (50, 700, "Page number " + i) })]));
        var target = Path.Combine(files.Dir, "copy.pdf");
        var (app, page) = await OpenAsync(path);
        await using var _a = app;
        Assert.Equal("documentProperties", await page.EvaluateAsync<string>("document.getElementById('versoRedact').nextElementSibling.id"));
        await StartAsync(app, page);
        await DragAsync(page, 1, 40, 75, 200, 110);
        await WaitMarksAsync(app, 1);
        // pdf.js keeps the last pages drawn only: page 1 is drawn anew when it comes back, with its mark.
        await page.EvaluateAsync("""
            async () => {
              const { pdfViewer } = PDFViewerApplication;
              for (let n = 2; n < 20; n++) {
                PDFViewerApplication.page = n;
                while (pdfViewer.getPageView(n - 1).renderingState !== 3) await new Promise(r => setTimeout(r, 50));
              }
            }
            """);
        await page.WaitForFunctionAsync("() => PDFViewerApplication.pdfViewer.getPageView(0).renderingState === 0 && !document.querySelector(\".page[data-page-number='1'] .versoMark\")");
        await page.EvaluateAsync("PDFViewerApplication.page = 1");
        await page.Locator(".page[data-page-number='1'] .versoMark").WaitForAsync();

        await page.EvaluateAsync("window.requestAnimationFrame = () => 0");
        await app.AnswerNextPromptAsync("AllPages");
        await CopyAsync(app);
        var s = await app.WaitForStateAsync(x => Progress(x) is >= 3 and <= 30, "progress", 60_000);
        Assert.Equal(["redactCancel"], S9.Tab(s).GetProperty("bannerButtons").EnumerateArray().Select(b => b.GetString()));
        await app.CommandAsync("bannerAction", new { index = 0, action = "redactCancel" });
        s = await app.WaitForStateAsync(x => !S9.Tab(x).GetProperty("redacting").GetBoolean(), "cancelled", 5_000);
        Assert.Equal(1, S9.TabCount(s));
        Assert.Equal(0, S9.Prompts(s, "redactedCopyAll")); // it did not go on to its end
        Assert.True(S9.Tab(s).GetProperty("marksPending").GetBoolean());
        s = await app.WaitForStateAsync(x => Item(x, "redactSave").GetProperty("enabled").GetBoolean(), "marking again");
        Assert.True(Item(s, "redactStop").GetProperty("enabled").GetBoolean());
        Assert.False(File.Exists(target));

        await SaveCopyAsync(app, target, "AllPages");
        Assert.Empty(Found(target, "Page number", "/Font"));
        Assert.Equal(30, PdfFacts.Of(target).Pages);
    }

    [Trait("Req", "F28")]
    [Fact(Timeout = 180_000)] // E-F28-10: the gestures of the page are the marking's only, and its own again afterwards
    public async Task E_F28_10_links_and_text_do_not_answer_while_marking()
    {
        using var files = new TempFiles();
        var (app, page) = await OpenAsync(Write(files, "a.pdf", Secrets.Make()));
        await using var _a = app;
        await StartAsync(app, page);
        var (x, y) = await PointAsync(page, 3, 75, 590); // the link to page 1
        await page.Locator(".page[data-page-number='3'] .linkAnnotation a").First.WaitForAsync();
        await page.Mouse.ClickAsync(x, y);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.Equal(3, await page.EvaluateAsync<int>("PDFViewerApplication.page"));
        await DragAsync(page, 3, 45, 75, 200, 110);
        await WaitMarksAsync(app, 1);
        Assert.Equal("", await page.EvaluateAsync<string>("getSelection().toString()"));
        await StopAsync(app);
        await app.WaitForStateAsync(v => !S9.Tab(v).GetProperty("redactMode").GetBoolean(), "stopped");
        (x, y) = await PointAsync(page, 3, 75, 590);
        await page.Mouse.ClickAsync(x, y);
        await page.WaitForFunctionAsync("() => PDFViewerApplication.page === 1");
    }

    [Trait("Req", "F28")]
    [Fact(Timeout = 180_000)] // E-F28-11: a scan or a photograph, which would be ten times larger kept exactly
    public async Task E_F28_11_a_scan_is_black_where_it_was_marked()
    {
        using var files = new TempFiles();
        var pdf = new PdfSource();
        int root = pdf.Reserve(), tree = pdf.Reserve(), only = pdf.Reserve();
        var noise = new byte[900 * 1200 * 3];
        new Random(1).NextBytes(noise);
        for (var i = 0; i < noise.Length; i++) noise[i] |= 0x80; // light: the black shows
        pdf.Set(root, $"<< /Type /Catalog /Pages {tree} 0 R >>");
        pdf.Set(tree, $"<< /Type /Pages /Kids [{only} 0 R] /Count 1 /MediaBox [0 0 600 800] >>");
        pdf.Set(only, $"<< /Type /Page /Parent {tree} 0 R /Resources << /XObject << /Scan {pdf.Stream("/Type /XObject /Subtype /Image /Width 900 /Height 1200 /BitsPerComponent 8 /ColorSpace /DeviceRGB", noise)} 0 R >> >> /Contents {pdf.Stream("", "600 0 0 800 0 0 cm /Scan Do")} 0 R >>");
        var target = Path.Combine(files.Dir, "copy.pdf");
        var (app, page) = await OpenAsync(Write(files, "scan.pdf", pdf.Write(root)));
        await using var _a = app;
        await StartAsync(app, page);
        await DragAsync(page, 1, 100, 100, 300, 200);
        await WaitMarksAsync(app, 1);
        await SaveCopyAsync(app, target);
        Assert.Equal(["/DCTDecode"], Found(target, "/DCTDecode"));
        Assert.Single(Qpdf.Dictionaries(target), d => Qpdf.Str(d, "/Subtype") == "/Image");
        var (w, _, grey) = Picture(target, 1);
        for (var y = 103; y < 197; y++)
        {
            for (var x = 103; x < 297; x++) Assert.True(grey[y * w + x] < 30, $"({x}, {y}) is {grey[y * w + x]}");
        }
        Assert.True(grey[90 * w + 200] > 120 && grey[210 * w + 200] > 120);
    }

    [Trait("Req", "F28")]
    [Fact(Timeout = 180_000)] // E-F28-12
    public async Task E_F28_12_a_document_with_a_password_is_refused_and_the_original_is_never_the_target()
    {
        using var files = new TempFiles();
        var path = files.Pdf("a.pdf");
        var locked = Path.Combine(files.Dir, "locked.pdf");
        Assert.Equal(0, PdfFacts.Run(PdfFacts.QpdfExe, "--encrypt", "secret", "owner", "256", "--", path, locked).Code);
        var sha = Qpdf.Sha(path);
        var (app, page) = await OpenAsync(path);
        await using var _a = app;
        await StartAsync(app, page);
        await DragAsync(page, 1, 40, 40, 200, 110);
        await WaitMarksAsync(app, 1);
        await app.AnswerNextPromptAsync("SaveCopy");
        await app.AnswerNextPromptAsync(path);
        await CopyAsync(app);
        var s = await app.WaitForStateAsync(x => S9.Prompts(x, "redactError") == 1 && !S9.Tab(x).GetProperty("redacting").GetBoolean(), "refused", 60_000);
        Assert.Equal("TargetIsSource", S9.LastPrompt(s, "redactError").GetProperty("code").GetString());
        Assert.Equal(sha, Qpdf.Sha(path));
        Assert.True(S9.Tab(s).GetProperty("marksPending").GetBoolean());

        await app.AnswerNextPromptAsync(locked);
        await app.CommandAsync("open");
        await app.WaitForStateAsync(x => S9.TabCount(x) == 2, "second tab");
        var second = await app.GetPageByOriginAsync(S9.Tab(await app.GetStateAsync(), 1).GetProperty("origin").GetString()!);
        await second.Locator("#password").FillAsync("secret");
        await second.Locator("#passwordSubmit").ClickAsync();
        await S9.WaitToolsAsync(app, "none", "password", 1);
        await AppHost.WaitFirstCanvasAsync(second);
        await Ribbon.PressAsync(app, "redact");
        s = await app.WaitForStateAsync(x => S9.Prompts(x, "redactError") == 2, "password refused");
        Assert.Equal("password", S9.LastPrompt(s, "redactError").GetProperty("code").GetString());
        Assert.False(S9.Tab(s, 1).GetProperty("redactMode").GetBoolean());
    }

    [Trait("Req", "F5")]
    [Trait("Req", "F28")]
    [Fact(Timeout = 180_000)] // E-F28-13: marks live in the page: when it is loaded again, the user is told they are gone
    public async Task E_F28_13_marks_lost_by_a_reload_are_said()
    {
        using var files = new TempFiles();
        var (app, page) = await OpenAsync(files.Pdf("a.pdf", "three-pages.pdf"));
        await using var _a = app;
        await StartAsync(app, page);
        await DragAsync(page, 1, 50, 50, 200, 150);
        await WaitMarksAsync(app, 1);
        var cdp = await page.Context.NewCDPSessionAsync(page);
        try
        {
            await cdp.SendAsync("Page.crash").WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        catch (Exception e) when (e is PlaywrightException or TimeoutException) { }
        var s = await app.WaitForStateAsync(x => S9.TabState(x) == "Ready" && S9.Tab(x).GetProperty("marks").GetInt32() == 0, "loaded again", 60_000);
        Assert.False(S9.Tab(s).GetProperty("redactMode").GetBoolean());
        Assert.Equal("crashReloaded", S9.Banner(s));
        await app.WaitForStateAsync(x => S9.Prompts(x, "redactLost") == 1, "said");

        // A deleted page is saved: the document is loaded again.
        await app.ReconnectAsync();
        page = await TabAsync(app, 0);
        await StartAsync(app, page);
        await DragAsync(page, 1, 50, 50, 200, 150);
        await WaitMarksAsync(app, 1);
        var panel = await Panel.OfAsync(app, 0);
        await Ribbon.PressAsync(app, "pages");
        await S9.WaitPolicyAppliedAsync(app);
        await page.Locator("#thumbnailsView .thumbnail").Nth(2).WaitForAsync();
        await panel.DeletePageAsync(3);
        await app.WaitForStateAsync(x => S9.Tab(x).GetProperty("pagesAltered").GetBoolean(), "page deleted");
        await app.AnswerNextPromptAsync("Yes"); // saving does not black out: save anyway
        await app.CommandAsync("save");
        s = await app.WaitForStateAsync(x => S9.NumPages(x) == 2 && S9.TabState(x) == "Ready", "saved and loaded again");
        Assert.False(S9.Tab(s).GetProperty("redactMode").GetBoolean());
        s = await app.WaitForStateAsync(x => S9.Prompts(x, "redactLost") == 2, "said");
        Assert.Contains("a.pdf", Text(s, "redactLost"), StringComparison.Ordinal);
    }

    [Trait("Req", "F5")]
    [Trait("Req", "F28")]
    [Fact(Timeout = 240_000)] // E-F28-14: closing does not wait for every page; No lets the copy go on to its end, where the question brings its document back
    public async Task E_F28_14_closing_while_the_copy_is_made_asks()
    {
        using var files = new TempFiles();
        var path = Write(files, "long.pdf", Document([], [.. Enumerable.Range(1, 40).Select(i => new[] { (50, 700, "Page number " + i) })]));
        var (app, page) = await OpenAsync(path, files.Pdf("other.pdf"));
        await using var _a = app;
        await StartAsync(app, page);
        await DragAsync(page, 1, 40, 75, 200, 110);
        await WaitMarksAsync(app, 1);
        await app.AnswerNextPromptAsync("AllPages");
        await CopyAsync(app);
        await app.WaitForStateAsync(x => Progress(x) is >= 3 and <= 40, "progress", 60_000);
        await app.AnswerNextPromptAsync("No");
        await app.CommandAsync("closeTab", new { index = 0 });
        var s = await app.WaitForStateAsync(x => S9.Prompts(x, "redactCloseMarked") == 1, "asked");
        Assert.True(S9.Tab(s).GetProperty("redacting").GetBoolean());
        await app.CommandAsync("activateTab", new { index = 1 });
        s = await app.WaitForStateAsync(x => S9.Prompts(x, "redactedCopyAll") == 1 && !S9.Tab(x).GetProperty("redacting").GetBoolean(), "at its end", 90_000);
        Assert.Equal(0, S9.Active(s));

        await CopyAsync(app);
        await app.WaitForStateAsync(x => S9.Tab(x).GetProperty("redacting").GetBoolean(), "made again", 60_000);
        await app.AnswerNextPromptAsync("Yes");
        await app.CommandAsync("closeTab", new { index = 0 });
        await app.WaitForStateAsync(x => S9.TabCount(x) == 1, "closed", 10_000);
    }

    [Trait("Req", "F28")]
    [Theory(Timeout = 180_000)] // E-F28-15: the copy is read before it is given: one that is not black where it was marked, or still says something, never reaches the disk
    [InlineData("CanvasRenderingContext2D.prototype.putImageData = () => {}")] // the black is not put
    [InlineData("""
        async () => {
          const pages = Object.getPrototypeOf(await PDFViewerApplication.pdfDocument.getPage(1)), read = pages.getTextContent;
          pages.getTextContent = async function () { const t = await read.call(this); if (!t.items.length) t.items.push({ str: "left", transform: [1, 0, 0, 1, 0, 0], width: 9 }); return t; };
        }
        """)]
    [InlineData("""
        async () => {
          const pages = Object.getPrototypeOf(await PDFViewerApplication.pdfDocument.getPage(1)), read = pages.getAnnotations;
          pages.getAnnotations = async function () { return [...await read.call(this), { subtype: "Text" }]; };
        }
        """)]
    public async Task E_F28_15_a_copy_that_still_says_something_is_refused(string fault)
    {
        using var files = new TempFiles();
        var path = Write(files, "a.pdf", Document([], [(50, 700, "Paid to John Smith")], [(50, 700, "Other page")]));
        var target = Path.Combine(files.Dir, "copy.pdf");
        var (app, page) = await OpenAsync(path);
        await using var _a = app;
        await StartAsync(app, page);
        await DragAsync(page, 1, 40, 75, 250, 110);
        await WaitMarksAsync(app, 1);
        await page.EvaluateAsync(fault);
        await app.AnswerNextPromptAsync("Yes"); // every page as a picture: refused as well
        await CopyAsync(app);
        var s = await app.WaitForStateAsync(x => S9.Prompts(x, "redactError") == 1 && !S9.Tab(x).GetProperty("redacting").GetBoolean(), "refused", 60_000);
        Assert.Equal("Failed", S9.LastPrompt(s, "redactError").GetProperty("code").GetString());
        Assert.Equal(1, S9.Prompts(s, "redactTryAll"));
        Assert.Equal(0, S9.Prompts(s, "redactedCopy") + S9.Prompts(s, "redactedCopyAll") + S9.Prompts(s, "saveFile"));
        Assert.Equal([path], Directory.GetFiles(files.Dir));
        Assert.True(S9.Tab(s).GetProperty("marksPending").GetBoolean());
    }

    [Trait("Req", "F28")]
    [Fact(Timeout = 180_000)] // E-F28-16
    public async Task E_F28_16_the_picture_keeps_its_colours_and_its_lines_exactly()
    {
        using var files = new TempFiles();
        var pdf = new PdfSource();
        int root = pdf.Reserve(), tree = pdf.Reserve(), only = pdf.Reserve();
        pdf.Set(root, $"<< /Type /Catalog /Pages {tree} 0 R >>");
        pdf.Set(tree, $"<< /Type /Pages /Kids [{only} 0 R] /Count 1 /MediaBox [0 0 600 800] >>");
        pdf.Set(only, $"<< /Type /Page /Parent {tree} 0 R /Resources << >> /Contents {pdf.Stream("", "0.2 0.6 0.4 rg 100 600 200 100 re f 1 0 0 rg 300 600 100 100 re f")} 0 R >>");
        var target = Path.Combine(files.Dir, "copy.pdf");
        var (app, page) = await OpenAsync(Write(files, "a.pdf", pdf.Write(root)));
        await using var _a = app;
        await StartAsync(app, page);
        await DragAsync(page, 1, 150, 130, 250, 170);
        await WaitMarksAsync(app, 1);
        await SaveCopyAsync(app, target);
        var picture = target + ".ppm";
        Assert.Equal(0, PdfFacts.Run(PdfFacts.MutoolExe, "draw", "-q", "-F", "ppm", "-c", "rgb", "-r", "72", "-o", picture, target, "1").Code);
        var rgb = File.ReadAllBytes(picture)[^(600 * 800 * 3)..];
        byte[] At(int x, int y) => rgb[((y * 600 + x) * 3)..((y * 600 + x) * 3 + 3)];
        Assert.Equal([51, 153, 102], At(120, 115));
        Assert.Equal([255, 0, 0], At(350, 150));
        Assert.Equal([0, 0, 0], At(200, 150));
        Assert.Equal([255, 255, 255], At(50, 50));
        Assert.Equal(["/DeviceRGB"], Found(target, "/DeviceRGB", "/DeviceGray", "/DCTDecode"));
    }

    [Trait("Req", "F28")]
    [Fact(Timeout = 180_000)] // E-F28-17: the user marked what the screen shows: what only a printer would get is not in the picture, what only the screen gets is
    public async Task E_F28_17_the_picture_shows_what_the_screen_shows()
    {
        using var files = new TempFiles();
        var pdf = new PdfSource();
        int root = pdf.Reserve(), tree = pdf.Reserve(), only = pdf.Reserve();
        int printed = pdf.Add("<< /Type /OCG /Name (for the printer) /Usage << /Print << /PrintState /ON >> /View << /ViewState /OFF >> >> >>");
        int shown = pdf.Add("<< /Type /OCG /Name (for the screen) /Usage << /Print << /PrintState /OFF >> /View << /ViewState /ON >> >> >>");
        int hidden = pdf.Add("<< /Type /OCG /Name (hidden) >>"), turnedOff = pdf.Add("<< /Type /OCG /Name (turned off by the user) >>");
        var font = pdf.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        // Squares of 50 points, 100 points apart; each is said to be there, or not.
        string Square(int i) => $"{50 + 100 * (i % 5)} {700 - 100 * (i / 5)} 50 50 re f\n";
        string Note(int i, int flags) => $"<< /Type /Annot /Subtype /Square /Rect [{50 + 100 * (i % 5)} {700 - 100 * (i / 5)} {100 + 100 * (i % 5)} {750 - 100 * (i / 5)}] /F {flags}"
            + $" /AP << /N {pdf.Stream("/Type /XObject /Subtype /Form /BBox [0 0 50 50]", "0 0 50 50 re f")} 0 R >> >>";
        pdf.Set(only, $"<< /Type /Page /Parent {tree} 0 R /Resources << /Font << /F1 {font} 0 R >> /Properties << /A {printed} 0 R /B {shown} 0 R /C {hidden} 0 R /D {turnedOff} 0 R >> >>"
            + $" /Contents {pdf.Stream("", "/OC /A BDC " + Square(0) + "EMC /OC /B BDC " + Square(1) + "EMC /OC /C BDC " + Square(2) + "EMC /OC /D BDC " + Square(3) + "EMC " + Square(4))} 0 R"
            + $" /Annots [{Note(5, 0)} {Note(6, 4)} {Note(7, 36)} {Note(8, 2)} {Note(9, 6)} << /Type /Annot /Subtype /Widget /FT /Tx /T (name) /V (MMMMMMMM) /F 4 /DA (/F1 20 Tf 0 g) /Rect [50 480 250 520] >>] >>");
        pdf.Set(tree, $"<< /Type /Pages /Kids [{only} 0 R] /Count 1 /MediaBox [0 0 600 800] >>");
        var groups = string.Join(" ", new[] { printed, shown, hidden, turnedOff }.Select(g => g + " 0 R"));
        pdf.Set(root, $"<< /Type /Catalog /Pages {tree} 0 R /AcroForm << /Fields [] /DR << /Font << /F1 {font} 0 R >> >> /DA (/F1 20 Tf 0 g) >>"
            + $" /OCProperties << /OCGs [{groups}] /D << /Order [{groups}] /OFF [{hidden} 0 R] /AS [<< /Event /View /Category [/View] /OCGs [{groups}] >> << /Event /Print /Category [/Print] /OCGs [{groups}] >>] >> >> >>");
        var target = Path.Combine(files.Dir, "copy.pdf");
        var (app, page) = await OpenAsync(Write(files, "a.pdf", pdf.Write(root)));
        await using var _a = app;
        // As the layers panel does it.
        await page.EvaluateAsync("""
            async () => {
              const { pdfViewer } = PDFViewerApplication, layers = await pdfViewer.optionalContentConfigPromise;
              layers.setVisibility([...layers].find(([, l]) => l.name === "turned off by the user")[0], false);
              pdfViewer.optionalContentConfigPromise = Promise.resolve(layers);
            }
            """);
        await StartAsync(app, page);
        await DragAsync(page, 1, 400, 600, 500, 700);
        await WaitMarksAsync(app, 1);
        await SaveCopyAsync(app, target);
        var (w, _, grey) = Picture(target, 1);
        bool Dark(int i) => grey[(75 + 100 * (i / 5)) * w + 75 + 100 * (i % 5)] < 128;
        Assert.Equal([1, 4, 5, 6], Enumerable.Range(0, 10).Where(Dark)); // not 0, 2, 3 (layers), 7 (print only), 8 and 9 (hidden)
        Assert.True(Enumerable.Range(0, 40 * 200).Count(i => grey[(280 + i / 200) * w + 50 + i % 200] < 128) > 50, "the field is empty");
    }

    [Trait("Req", "F28")]
    [Fact(Timeout = 240_000)] // E-F28-18: each of these would give what is marked away, readable
    public async Task E_F28_18_flattening_exporting_and_printing_do_not_pass_for_redactions()
    {
        using var files = new TempFiles();
        var flat = Path.Combine(files.Dir, "flat.pdf");
        var (app, page) = await OpenAsync(files.Pdf("a.pdf", "three-pages.pdf"));
        await using var _a = app;
        await Ribbon.PressAsync(app, "pages");
        await page.Locator("#thumbnailsView .thumbnail").Nth(2).WaitForAsync();
        await StartAsync(app, page);
        await DragAsync(page, 1, 50, 50, 200, 150);
        await WaitMarksAsync(app, 1);
        await app.AnswerNextPromptAsync("No");
        await app.CommandAsync("flatten");
        var s = await app.WaitForStateAsync(x => S9.Prompts(x, "redactSaveMarked") == 1, "asked before flattening");
        Assert.Equal(0, S9.Prompts(s, "saveFile"));

        var panel = await Panel.OfAsync(app, 0);
        await S9.WaitPolicyAppliedAsync(app);
        await panel.CheckAsync(1);
        await app.AnswerNextPromptAsync("No");
        await panel.ClickManageItemAsync("viewsManagerStatusActionExport");
        s = await app.WaitForStateAsync(x => S9.Prompts(x, "redactSaveMarked") == 2, "asked before exporting");
        Assert.Equal(0, S9.Prompts(s, "saveFile"));

        await page.EvaluateAsync("() => { window.printed = 0; window.addEventListener('beforeprint', () => window.printed++); }");
        await page.Keyboard.PressAsync("Control+p");
        await app.WaitForStateAsync(x => S9.Prompts(x, "redactError") == 1, "print refused");
        await page.EvaluateAsync("document.getElementById('printButton').click()");
        s = await app.WaitForStateAsync(x => S9.Prompts(x, "redactError") == 2, "print refused again");
        Assert.Equal("print", S9.LastPrompt(s, "redactError").GetProperty("code").GetString());
        Assert.Equal(0, await page.EvaluateAsync<int>("window.printed"));

        await app.AnswerNextPromptAsync("Yes"); // the user knows
        await app.AnswerNextPromptAsync(flat);
        await app.CommandAsync("flatten");
        await app.WaitForStateAsync(x => x.GetProperty("pendingSaves").GetInt32() == 0 && File.Exists(flat), "flattened");
    }

    [Trait("Req", "F28")]
    [Fact(Timeout = 180_000)] // E-F28-19: a page turned into a picture still shows what was not marked on it
    public async Task E_F28_19_the_same_words_left_on_a_picture_are_said()
    {
        using var files = new TempFiles();
        var path = Write(files, "a.pdf", Document([],
            [(50, 700, "Paid to John Smith"), (50, 500, "Signed John Smith")], [(50, 700, "John"), (50, 300, "nobody"), (50, 100, "Smith")], [(50, 700, "John Smith again")], [(50, 700, "Nothing")]));
        var (app, page) = await OpenAsync(path);
        await using var _a = app;
        await StartAsync(app, page);
        await DragAsync(page, 1, 126, 80, 230, 106);
        await WaitMarksAsync(app, 1);
        var s = await SaveCopyAsync(app, Path.Combine(files.Dir, "some.pdf"));
        Assert.Contains("can still be read on these pages: 1, 3.", Text(s), StringComparison.Ordinal);
        await app.CommandAsync("activateTab", new { index = 0 });
        await app.WaitForStateAsync(x => Item(x, "redactSave").GetProperty("enabled").GetBoolean(), "marking");
        s = await SaveCopyAsync(app, Path.Combine(files.Dir, "all.pdf"), "AllPages");
        Assert.Contains("can still be read on these pages: 1, 3.", Text(s, "redactedCopyAll"), StringComparison.Ordinal);

        // Both marked: page 1 says it no more.
        await app.CommandAsync("activateTab", new { index = 0 });
        await DragAsync(page, 1, 115, 280, 222, 306);
        await WaitMarksAsync(app, 2);
        s = await SaveCopyAsync(app, Path.Combine(files.Dir, "both.pdf"));
        Assert.Contains("can still be read on these pages: 3.", Text(s), StringComparison.Ordinal);
    }
}
