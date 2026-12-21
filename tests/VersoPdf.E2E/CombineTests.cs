using System.Text.Json;
using Microsoft.Playwright;
using VersoPdf.Facts;
using Xunit;

namespace VersoPdf.E2E;

// F25: "Combine files…" in pdf.js's "»" menu. Test-mode contract: prompt kind combineFiles, its text is the list as the dialog opens, its answer
// the files to combine (both with | between paths); the target is the usual saveFile prompt.
public class CombineTests
{
    static async Task AskAsync(AppHost app)
    {
        await Ribbon.PressAsync(app, "combine");
    }

    static async Task<(AppHost App, IPage Page)> OpenAsync(params string[] files)
    {
        var app = await AppHost.LaunchAsync(files);
        await app.WaitForTabAsync("Ready", files.Length);
        var origin = S9.Tab(await app.GetStateAsync()).GetProperty("origin").GetString()!;
        await app.CommandAsync("activateTab", new { index = 0 });
        var page = await app.GetPageByOriginAsync(origin);
        await AppHost.WaitFirstCanvasAsync(page);
        return (app, page);
    }

    static string Text(JsonElement state, string kind) => S9.LastPrompt(state, kind).GetProperty("text").GetString()!;

    [Trait("Req", "F25")]
    [Fact(Timeout = 180_000)] // E-F25-01: the order chosen, a new file that opens in a tab, the sources unchanged
    public async Task E_F25_01_the_files_are_combined_in_order_into_a_new_file_that_opens()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf", "pages-plain.pdf");
        var b = files.Pdf("b.pdf", "pages-other.pdf");
        var before = new[] { a, b }.Select(Qpdf.Sha).ToArray();
        var target = Path.Combine(files.Dir, "result.pdf");
        var (app, page) = await OpenAsync(a);
        await using var _a = app;
        await app.AnswerNextPromptAsync($"{b}|{a}");
        await app.AnswerNextPromptAsync(target);
        await AskAsync(app);
        var s = await app.WaitForStateAsync(x => S9.TabCount(x) == 2 && S9.TabState(x, 1) == "Ready", "the result opened in a tab");
        Assert.Equal(a, Text(s, "combineFiles"), ignoreCase: true); // the document itself is already in the list
        Assert.Equal("b (combined).pdf", Text(s, "saveFile"));
        Assert.Equal(files.Dir, S9.LastPrompt(s, "saveFile").GetProperty("folder").GetString(), ignoreCase: true);
        Assert.Equal(target, S9.TabPaths(s)[1], ignoreCase: true);
        Assert.Equal(1, S9.Active(s));
        Assert.Equal(["MARKER-O1", "MARKER-O2", "MARKER-P1", "MARKER-P2", "MARKER-P3", "MARKER-P4", "MARKER-P5"], PagesAssert.Markers(PdfFacts.Of(target)));
        Assert.Equal(before, new[] { a, b }.Select(Qpdf.Sha).ToArray());
        Assert.False(await page.Locator("#secondaryToolbar").IsVisibleAsync());
        Assert.False(S9.Tab(s).GetProperty("dirty").GetBoolean());
    }

    [Trait("Req", "F25")]
    [Fact(Timeout = 180_000)] // E-F25-02: each refusal is said, writes nothing, and gives the list back as it was
    public async Task E_F25_02_a_refusal_keeps_the_list_and_writes_nothing()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf", "three-pages.pdf");
        var locked = Path.Combine(files.Dir, "locked.pdf");
        PagesEnv.MakeVariant("--encrypt", "secret", "owner", "256", "--", Paths.Fixture("three-pages.pdf"), locked);
        var text = Path.Combine(files.Dir, "not.pdf");
        File.WriteAllText(text, "not a PDF");
        var b = files.Pdf("b.pdf", "pages-other.pdf");
        var target = Path.Combine(files.Dir, "result.pdf");
        var (app, page) = await OpenAsync(a);
        await using var _a = app;

        await app.AnswerNextPromptAsync($"{a}|{text}");
        await AskAsync(app);
        var s = await app.WaitForStateAsync(x => S9.Prompts(x, "combineFiles") == 2, "the list again after a file that is not a PDF");
        Assert.Contains("not.pdf", Text(s, "error"), StringComparison.Ordinal);
        Assert.Equal($"{a}|{text}", Text(s, "combineFiles"), ignoreCase: true);

        await app.AnswerNextPromptAsync($"{a}|{locked}");
        await app.AnswerNextPromptAsync(target);
        await AskAsync(app);
        s = await app.WaitForStateAsync(x => S9.Prompts(x, "combineFiles") == 4, "the list again after a protected file");
        Assert.Contains("locked.pdf", Text(s, "combinePasswordProtected"), StringComparison.Ordinal);
        Assert.False(File.Exists(target));

        // A file that is a source, or open in a tab, is never the target.
        var sha = Qpdf.Sha(b);
        await app.AnswerNextPromptAsync($"{a}|{b}");
        await app.AnswerNextPromptAsync(b);
        await AskAsync(app);
        s = await app.WaitForStateAsync(x => S9.Prompts(x, "combineFiles") == 6, "the list again after a source as the target");
        Assert.Contains("b.pdf", Text(s, "error"), StringComparison.Ordinal);
        Assert.Equal(sha, Qpdf.Sha(b));
        Assert.Equal(1, S9.TabCount(s));
    }

    [Trait("Req", "F25")]
    [Fact(Timeout = 180_000)] // E-F25-03: what the combined file will not have is said first; without a yes, nothing is written
    public async Task E_F25_03_unsaved_changes_and_signatures_are_said_first()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf", "pages-plain.pdf");
        var signed = files.Pdf("signed.pdf", "signed-fake.pdf");
        var target = Path.Combine(files.Dir, "result.pdf");
        var (app, page) = await OpenAsync(a);
        await using var _a = app;
        await new Panel(page).FocusFieldAndTypeAsync("Bob");
        await Edit.WaitDirtyAsync(app, true);

        await app.AnswerNextPromptAsync($"{a}|{signed}");
        await app.AnswerNextPromptAsync("No");
        await AskAsync(app);
        var s = await app.WaitForStateAsync(x => S9.Prompts(x, "combineFiles") == 2, "not confirmed: the list again");
        Assert.Contains("a.pdf", Text(s, "combineUnsaved"), StringComparison.Ordinal);
        Assert.Equal(0, S9.Prompts(s, "saveFile"));

        await app.AnswerNextPromptAsync($"{a}|{signed}");
        await app.AnswerNextPromptAsync("Yes");
        await app.AnswerNextPromptAsync("Yes");
        await app.AnswerNextPromptAsync(target);
        await AskAsync(app);
        s = await app.WaitForStateAsync(x => S9.TabCount(x) == 2 && S9.TabState(x, 1) == "Ready", "combined after two confirmations");
        Assert.Contains("signed.pdf", Text(s, "combineSigned"), StringComparison.Ordinal);
        Assert.Contains(PdfFacts.Of(target).Fields, f => f is { Name: "name", Value: "Alice" }); // as saved on disk
        Assert.True(S9.Tab(s).GetProperty("dirty").GetBoolean());
        Assert.Equal("Bob", await new Panel(page).FieldValueAsync());
    }

    [Trait("Req", "S6")]
    [Fact(Timeout = 180_000)] // E-PJ-20: usage no. 27, our item in the "»" menu, and the call that closes the menu. The menu is hidden by the ribbon (F29): its place in it, not its look
    public async Task E_PJ_20_the_secondary_menu_holds_the_combine_item()
    {
        using var files = new TempFiles();
        var (app, page) = await OpenAsync(files.Pdf("a.pdf"));
        await using var _a = app;
        // After it in the same container (other items of ours may be between them).
        Assert.True(await page.EvaluateAsync<bool>("() => { const [own, last] = ['versoCombine', 'documentProperties'].map(id => document.getElementById(id)); return own.parentElement === last.parentElement && !!(own.compareDocumentPosition(last) & Node.DOCUMENT_POSITION_FOLLOWING); }"));
        Assert.Equal("Combine files…", await page.Locator("#versoCombine").TextContentAsync());
        Assert.Equal("function", await page.EvaluateAsync<string>("() => typeof PDFViewerApplication.secondaryToolbar.close"));
    }
}
