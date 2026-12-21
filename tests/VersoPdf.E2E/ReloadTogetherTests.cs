using Xunit;

namespace VersoPdf.E2E;

// F30 with the other features: what would be lost by reading the file again is asked about first, as when the tab closes.
public class ReloadTogetherTests
{
    static void Overwrite(string path, string fixture)
    {
        File.Copy(Paths.Fixture(fixture), path, overwrite: true);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
    }

    [Trait("Req", "F30")]
    [Fact(Timeout = 240_000)] // E-F30-06: areas marked for redaction (F28) are asked about: No keeps them; Reload drops them and the marking
    public async Task E_F30_06_marked_areas_are_asked_about_first()
    {
        using var files = new TempFiles();
        var path = files.Pdf("a.pdf", "pages-plain.pdf");
        await using var app = await AppHost.LaunchAsync([path]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        await RedactionTests.StartAsync(app, page);
        await RedactionTests.DragAsync(page, 1, 50, 50, 200, 150);
        await RedactionTests.WaitMarksAsync(app, 1);
        Overwrite(path, "simple-text.pdf");

        await app.AnswerNextPromptAsync("No");
        await app.CommandAsync("reload");
        var s = await app.WaitForStateAsync(x => S9.Prompts(x, "reloadDiscards") == 1, "asked");
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        s = await app.GetStateAsync();
        Assert.Equal(1, S9.Tab(s).GetProperty("marks").GetInt32());
        Assert.Equal(5, S9.NumPages(s));

        await app.AnswerNextPromptAsync("Yes");
        await app.CommandAsync("reload");
        s = await app.WaitForStateAsync(x => S9.NumPages(x) == 1 && S9.TabState(x) == "Ready", "read again");
        Assert.Equal(0, S9.Tab(s).GetProperty("marks").GetInt32());
        Assert.False(S9.Tab(s).GetProperty("redactMode").GetBoolean());
    }

    [Trait("Req", "F30")]
    [Fact(Timeout = 240_000)] // E-F30-07: text being typed in a paragraph (F24) is asked about first
    public async Task E_F30_07_text_being_typed_is_asked_about_first()
    {
        await using var env = await PagesEnv.OpenAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        await TextPdf.ModeAsync(env.App);
        await TextPdf.TypeOverAsync(env.App, env.Page, "Page one", _ => "Edited one");
        Overwrite(env.DocPath, "simple-text.pdf");

        await env.App.AnswerNextPromptAsync("No");
        await env.App.CommandAsync("reload");
        await env.App.WaitForStateAsync(x => S9.Prompts(x, "reloadDiscards") == 1, "asked");
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        var s = await env.App.GetStateAsync();
        Assert.Equal(5, S9.NumPages(s));
        Assert.True(S9.Tab(s).GetProperty("dirty").GetBoolean());
    }
}

// F31 with the ribbon and F30: a preview can be saved at once, and F5 makes it again from its web page.
public class PreviewTogetherTests
{
    static async Task<(AppHost App, string Html)> PreviewAsync(TempFiles files, string body)
    {
        var html = Path.Combine(files.Dir, "page.html");
        File.WriteAllText(html, body, System.Text.Encoding.UTF8);
        var app = await AppHost.LaunchAsync([]);
        await app.WaitForStateAsync(x => x.GetProperty("windowCount").GetInt32() == 1, "window");
        app.StartClient(html);
        await app.WaitForTabAsync("Ready");
        return (app, html);
    }

    static Task<string> TextAsync(Microsoft.Playwright.IPage page) => page.EvaluateAsync<string>(
        "async () => (await (await PDFViewerApplication.pdfDocument.getPage(1)).getTextContent()).items.map(i => i.str).join(' ')");

    [Trait("Req", "F31")]
    [Fact(Timeout = 180_000)] // E-F31-06: the ribbon's Save is on for a preview, which has nothing unsaved, and asks where
    public async Task E_F31_06_a_preview_can_be_saved_from_the_ribbon()
    {
        using var files = new TempFiles();
        var (app, html) = await PreviewAsync(files, "<p>Saved from the ribbon</p>");
        await using var _a = app;
        var s = await app.WaitForStateAsync(x => x.GetProperty("ribbon").GetProperty("items").EnumerateArray().Any(i => i.GetProperty("id").GetString() == "save" && i.GetProperty("enabled").GetBoolean()), "Save on");
        Assert.False(S9.Tab(s).GetProperty("dirty").GetBoolean());
        await app.AnswerNextPromptAsync("Cancel");
        await Ribbon.PressAsync(app, "save");
        s = await app.WaitForStateAsync(x => S9.Prompts(x, "saveFile") == 1, "asked where");
        Assert.Equal("page.pdf", S9.LastPrompt(s, "saveFile").GetProperty("text").GetString());
    }

    [Trait("Req", "F30")]
    [Fact(Timeout = 180_000)] // E-F30-08: F5 on a preview makes it again from its web page, as it is now
    public async Task E_F30_08_f5_makes_a_preview_again_from_its_page()
    {
        using var files = new TempFiles();
        var (app, html) = await PreviewAsync(files, "<p>First version</p>");
        await using var _a = app;
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        Assert.Contains("First version", await TextAsync(page), StringComparison.Ordinal);
        File.WriteAllText(html, "<p>Second version</p>", System.Text.Encoding.UTF8);
        var reloads = S9.Tab(await app.GetStateAsync()).GetProperty("reloads").GetInt32();

        await app.CommandAsync("reload");
        await app.WaitForStateAsync(x => S9.Tab(x).GetProperty("reloads").GetInt32() > reloads && S9.TabState(x) == "Ready", "made again");
        page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        Assert.Contains("Second version", await TextAsync(page), StringComparison.Ordinal);
        var s = await app.GetStateAsync();
        Assert.Equal(html, S9.Tab(s).GetProperty("previewOf").GetString(), ignoreCase: true);
        Assert.Equal(0, S9.Prompts(s, "reloadDiscards"));
    }
}

// F31 with F25 and F26: the copies of a preview are offered in its web page's folder, never VersoPDF's temporary one.
public class PreviewCopiesTests
{
    [Trait("Req", "F31")]
    [Fact(Timeout = 180_000)] // E-F31-10: password copy (F26) and combine (F25) of a preview: their dialogs start in its web page's folder, under its name
    public async Task E_F31_10_copies_of_a_preview_are_offered_in_its_page_folder()
    {
        using var files = new TempFiles();
        var html = Path.Combine(files.Dir, "page.html");
        File.WriteAllText(html, "<p>A page</p>", System.Text.Encoding.UTF8);
        var other = files.Pdf("other.pdf");
        await using var app = await AppHost.LaunchAsync([]);
        await app.WaitForStateAsync(x => x.GetProperty("windowCount").GetInt32() == 1, "window");
        app.StartClient(html);
        await app.WaitForTabAsync("Ready");

        await app.AnswerNextPromptAsync("pw");
        await app.AnswerNextPromptAsync("Cancel");
        await Ribbon.PressAsync(app, "password");
        var s = await app.WaitForStateAsync(x => S9.Prompts(x, "saveFile") == 1, "password copy asked where");
        Assert.Equal(files.Dir.TrimEnd('\\'), S9.LastPrompt(s, "saveFile").GetProperty("folder").GetString()!.TrimEnd('\\'), ignoreCase: true);
        Assert.StartsWith("page", S9.LastPrompt(s, "saveFile").GetProperty("text").GetString(), StringComparison.Ordinal);

        var shown = S9.Tab(s).GetProperty("path").GetString()!;
        await app.AnswerNextPromptAsync(shown + "|" + other);
        await app.AnswerNextPromptAsync("Cancel");
        await Ribbon.PressAsync(app, "combine");
        s = await app.WaitForStateAsync(x => S9.Prompts(x, "saveFile") == 2, "combine asked where");
        Assert.Equal(files.Dir.TrimEnd('\\'), S9.LastPrompt(s, "saveFile").GetProperty("folder").GetString()!.TrimEnd('\\'), ignoreCase: true);
    }
}

// Found in the audit: what the features do to one another's state.
public class AuditTogetherTests
{
    [Trait("Req", "F28")]
    [Fact(Timeout = 240_000)] // E-F28-24: turning a page while areas are marked asks first (the reload would drop them): No keeps them and the page as it is
    public async Task E_F28_24_turning_pages_while_marking_asks_first()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf", "three-pages.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        await RedactionTests.StartAsync(app, page);
        await RedactionTests.DragAsync(page, 1, 50, 50, 200, 150);
        await RedactionTests.WaitMarksAsync(app, 1);
        var reloads = S9.Tab(await app.GetStateAsync()).GetProperty("reloads").GetInt32();

        await app.AnswerNextPromptAsync("No");
        await Ribbon.PressAsync(app, "turnRight");
        var s = await app.WaitForStateAsync(x => S9.Prompts(x, "redactPagesMarked") == 1, "asked");
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        s = await app.GetStateAsync();
        Assert.Equal(1, S9.Tab(s).GetProperty("marks").GetInt32());
        Assert.Equal(reloads, S9.Tab(s).GetProperty("reloads").GetInt32());

        await app.AnswerNextPromptAsync("Yes");
        await Ribbon.PressAsync(app, "turnRight");
        s = await app.WaitForStateAsync(x => S9.Tab(x).GetProperty("reloads").GetInt32() > reloads && S9.TabState(x) == "Ready", "turned");
        Assert.Equal(0, S9.Tab(s).GetProperty("marks").GetInt32());
        Assert.Equal(0, S9.Prompts(s, "redactLost")); // asked before, not told after
    }

    [Trait("Req", "F28")]
    [Fact(Timeout = 240_000)] // E-F28-25: Change pages, then no file to insert: the pages do not change, so the marks stay
    public async Task E_F28_25_marks_stay_when_the_pages_do_not_change_after_all()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf", "three-pages.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        await RedactionTests.StartAsync(app, page);
        await RedactionTests.DragAsync(page, 1, 50, 50, 200, 150);
        await RedactionTests.WaitMarksAsync(app, 1);

        await app.AnswerNextPromptAsync("Yes");    // change the pages
        await app.AnswerNextPromptAsync("Cancel"); // then no file
        await Ribbon.PressAsync(app, "insert");
        var s = await app.WaitForStateAsync(x => S9.Prompts(x, "openFile") == 1, "no file chosen");
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        s = await app.GetStateAsync();
        Assert.Equal(1, S9.Prompts(s, "redactPagesMarked"));
        Assert.Equal(1, S9.Tab(s).GetProperty("marks").GetInt32());
        Assert.True(S9.Tab(s).GetProperty("redactMode").GetBoolean());
    }

    [Trait("Req", "F31")]
    [Fact(Timeout = 180_000)] // E-F31-11: F5 on a preview whose temporary folder was purged (after 24 h) makes it again
    public async Task E_F31_11_f5_on_a_purged_preview_makes_it_again()
    {
        using var files = new TempFiles();
        var html = Path.Combine(files.Dir, "page.html");
        File.WriteAllText(html, "<p>Before the purge</p>", System.Text.Encoding.UTF8);
        await using var app = await AppHost.LaunchAsync([html]);
        var s = await app.WaitForTabAsync("Ready");
        var shown = S9.Tab(s).GetProperty("path").GetString()!;
        Directory.Delete(Path.GetDirectoryName(shown)!, recursive: true);
        File.WriteAllText(html, "<p>After the purge</p>", System.Text.Encoding.UTF8);
        var reloads = S9.Tab(s).GetProperty("reloads").GetInt32();

        await app.CommandAsync("reload");
        s = await app.WaitForStateAsync(x => S9.Tab(x).GetProperty("reloads").GetInt32() > reloads && S9.TabState(x) == "Ready", "made again");
        Assert.Equal(0, S9.Prompts(s, "error"));
        Assert.True(File.Exists(shown));
        Assert.Equal(html, S9.Tab(s).GetProperty("previewOf").GetString(), ignoreCase: true);
    }

    [Trait("Req", "F31")]
    [Fact(Timeout = 240_000)] // E-F31-13: a preview whose temporary folder was purged is still saved and flattened where the user says
    public async Task E_F31_13_a_purged_preview_is_still_saved_and_flattened()
    {
        using var files = new TempFiles();
        var html = Path.Combine(files.Dir, "page.html");
        File.WriteAllText(html, "<p>Saved after the purge</p>", System.Text.Encoding.UTF8);
        await using var app = await AppHost.LaunchAsync([html]);
        var s = await app.WaitForTabAsync("Ready");
        Directory.Delete(Path.GetDirectoryName(S9.Tab(s).GetProperty("path").GetString()!)!, recursive: true);

        var flat = Path.Combine(files.Dir, "flat.pdf");
        await app.AnswerNextPromptAsync(flat);
        await Ribbon.PressAsync(app, "flatten");
        await app.WaitForStateAsync(_ => File.Exists(flat), "flattened", 60_000);

        var saved = Path.Combine(files.Dir, "page.pdf");
        await app.AnswerNextPromptAsync(saved);
        await app.CommandAsync("save");
        s = await app.WaitForStateAsync(x => File.Exists(saved) && S9.Tab(x).GetProperty("path").GetString() == saved, "saved", 60_000);
        Assert.Equal(0, S9.Prompts(s, "error"));
        Assert.True(LooksLikeWholePdf(File.ReadAllBytes(saved)));
        Assert.True(LooksLikeWholePdf(File.ReadAllBytes(flat)));
    }

    [Trait("Req", "F31")]
    [Fact(Timeout = 180_000)] // E-F31-15: a web page opened from a mail uses no file beside it, nor in its "<name>_files" folder: the mail client's temporary folder holds the other attachments (F5)
    public async Task E_F31_15_a_page_from_a_mail_uses_no_file_beside_it()
    {
        using var files = new TempFiles();
        var folder = Path.Combine(files.Dir, "INetCache", "Content.Outlook", "NC42EYAM");
        Directory.CreateDirectory(Path.Combine(folder, "page_files"));
        File.WriteAllBytes(Path.Combine(folder, "image001.png"), s_png);
        File.WriteAllBytes(Path.Combine(folder, "page_files", "dot.png"), s_png);
        var html = Path.Combine(folder, "page.html");
        File.WriteAllText(html, "<!DOCTYPE html><html><body><p>From a mail</p><img src=\"image001.png\" width=\"40\" height=\"40\"><img src=\"page_files/dot.png\" width=\"40\" height=\"40\"></body></html>", System.Text.Encoding.UTF8);
        await using var app = await AppHost.LaunchAsync([html]);
        var s = await app.WaitForTabAsync("Ready");
        Assert.Equal(html, S9.Tab(s).GetProperty("previewOf").GetString(), ignoreCase: true);
        Assert.Equal(0, RedDots(S9.Tab(s).GetProperty("path").GetString()!));
    }

    // A 4×4 red PNG, and how many of it a PDF holds.
    static readonly byte[] s_png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAQAAAAECAIAAAAmkwkpAAAAEklEQVR4nGP4z8DAwMDAwMAAAPkBAf8Gg5kAAAAASUVORK5CYII=");

    static int RedDots(string pdf) => Qpdf.Dictionaries(pdf).Count(d => Qpdf.Str(d, "/Subtype") == "/Image" && d.TryGetProperty("/Width", out var w) && w.GetInt32() == 4 && d.TryGetProperty("/Height", out var h) && h.GetInt32() == 4);

    static bool LooksLikeWholePdf(byte[] pdf) => System.Text.Encoding.ASCII.GetString(pdf, 0, 5) == "%PDF-" && System.Text.Encoding.ASCII.GetString(pdf, Math.Max(0, pdf.Length - 1024), Math.Min(1024, pdf.Length)).Contains("%%EOF", StringComparison.Ordinal);
}
