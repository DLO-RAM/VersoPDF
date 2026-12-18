using Microsoft.Playwright;
using Xunit;

namespace VersoPdf.E2E;

// F30: the F5 key reads the file of the tab again when another program changed it since the tab read or wrote it; unchanged, nothing
// happens. Test-mode command `reload` is the key; E-F30-05 presses the real one.
public class ReloadTests
{
    static async Task<(AppHost App, IPage Page)> OpenAsync(string path)
    {
        var app = await AppHost.LaunchAsync([path]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        return (app, page);
    }

    static void Overwrite(string path, string fixture)
    {
        File.Copy(Paths.Fixture(fixture), path, overwrite: true);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5)); // whatever the file system's clock resolution
    }

    static int Reloads(System.Text.Json.JsonElement state) => S9.Tab(state).GetProperty("reloads").GetInt32();

    [Trait("Req", "F30")]
    [Fact(Timeout = 180_000)] // E-F30-01: a file changed by another program is read again, unmodified; a save after it overwrites nothing silently and asks nothing
    public async Task E_F30_01_a_changed_file_is_read_again_and_saves_without_a_question()
    {
        using var files = new TempFiles();
        var path = files.Pdf("a.pdf", "simple-text.pdf");
        var (app, page) = await OpenAsync(path);
        await using var _a = app;
        Assert.Equal(1, S9.NumPages(await app.GetStateAsync()));
        Overwrite(path, "pages-plain.pdf");

        await app.CommandAsync("reload");
        var s = await app.WaitForStateAsync(x => S9.NumPages(x) == 5 && S9.TabState(x) == "Ready", "read again");
        Assert.False(S9.Tab(s).GetProperty("dirty").GetBoolean());
        Assert.Equal(Qpdf.Sha(path), S9.Tab(s).GetProperty("referenceSha256").GetString());

        page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        await Edit.FreeTextAsync(page, "after the reload");
        await Edit.WaitDirtyAsync(app, true);
        await app.CommandAsync("save");
        await Edit.WaitSavedAsync(app);
        s = await app.GetStateAsync();
        Assert.Equal(0, S9.Prompts(s, "externalChange"));
        Assert.Single(Qpdf.Annotations(path, "FreeText"));
        Assert.Equal(5, Qpdf.Dictionaries(path).Count(d => Qpdf.Str(d, "/Type") == "/Page")); // the version read again, with the new text
    }

    [Trait("Req", "F30")]
    [Fact(Timeout = 180_000)] // E-F30-02: an unchanged file, even with a new date, is not read again: the page is not reloaded
    public async Task E_F30_02_an_unchanged_file_is_left_as_it_is()
    {
        using var files = new TempFiles();
        var path = files.Pdf("a.pdf", "simple-text.pdf");
        var (app, page) = await OpenAsync(path);
        await using var _a = app;
        await page.EvaluateAsync("window.__marker = 42");
        var before = Reloads(await app.GetStateAsync());
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));

        await app.CommandAsync("reload");
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        var s = await app.GetStateAsync();
        Assert.Equal(before, Reloads(s));
        Assert.Equal(42, await page.EvaluateAsync<int>("window.__marker"));
        Assert.Empty(s.GetProperty("prompts").EnumerateArray());
    }

    [Trait("Req", "F30")]
    [Fact(Timeout = 180_000)] // E-F30-03: with unsaved changes the user chooses: No keeps them and the shown version; Reload drops them
    public async Task E_F30_03_unsaved_changes_are_asked_about_first()
    {
        using var files = new TempFiles();
        var path = files.Pdf("a.pdf", "simple-text.pdf");
        var (app, page) = await OpenAsync(path);
        await using var _a = app;
        await Edit.FreeTextAsync(page, "not saved");
        await Edit.WaitDirtyAsync(app, true);
        Overwrite(path, "pages-plain.pdf");

        await app.AnswerNextPromptAsync("No");
        await app.CommandAsync("reload");
        var s = await app.WaitForStateAsync(x => S9.Prompts(x, "reloadDiscards") == 1, "asked");
        Assert.Contains("a.pdf", S9.LastPrompt(s, "reloadDiscards").GetProperty("text").GetString(), StringComparison.Ordinal);
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        s = await app.GetStateAsync();
        Assert.Equal(1, S9.NumPages(s));
        Assert.True(S9.Tab(s).GetProperty("dirty").GetBoolean());
        Assert.Equal(1, await page.Locator(".freeTextEditor").CountAsync());

        await app.AnswerNextPromptAsync("Yes");
        await app.CommandAsync("reload");
        s = await app.WaitForStateAsync(x => S9.NumPages(x) == 5 && S9.TabState(x) == "Ready", "read again");
        Assert.Equal(2, S9.Prompts(s, "reloadDiscards"));
        Assert.False(S9.Tab(s).GetProperty("dirty").GetBoolean());
    }

    [Trait("Req", "F30")]
    [Theory(Timeout = 180_000)] // E-F30-04: a file gone, incomplete (being written) or no longer a PDF is said, and the tab keeps what it shows
    [InlineData("gone", "error")]
    [InlineData("incomplete", "reloadIncomplete")]
    [InlineData("notPdf", "error")]
    public async Task E_F30_04_a_file_that_cannot_be_read_again_changes_nothing(string change, string kind)
    {
        using var files = new TempFiles();
        var path = files.Pdf("a.pdf", "pages-plain.pdf");
        var (app, page) = await OpenAsync(path);
        await using var _a = app;
        await page.EvaluateAsync("window.__marker = 42");
        var before = Reloads(await app.GetStateAsync());
        switch (change)
        {
            case "gone":
                File.Delete(path);
                break;
            case "incomplete":
                var bytes = File.ReadAllBytes(Paths.Fixture("simple-text.pdf"));
                File.WriteAllBytes(path, bytes[..(bytes.Length / 2)]);
                break;
            default:
                File.Copy(Paths.Fixture("not-a-pdf.pdf"), path, overwrite: true);
                break;
        }

        await app.CommandAsync("reload");
        var s = await app.WaitForStateAsync(x => S9.Prompts(x, kind) == 1, "said");
        Assert.Contains("a.pdf", S9.LastPrompt(s, kind).GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Equal(before, Reloads(s));
        Assert.Equal(5, S9.NumPages(s));
        Assert.Equal(42, await page.EvaluateAsync<int>("window.__marker"));
    }

    [Trait("Req", "F30")]
    [Fact(Timeout = 180_000)] // E-F30-10: a change the page has not reported yet (it reports after 250 ms) is asked about too, as at a close (F5)
    public async Task E_F30_10_a_change_not_reported_yet_is_asked_about()
    {
        using var files = new TempFiles();
        var path = files.Pdf("a.pdf", "simple-text.pdf");
        var (app, page) = await OpenAsync(path);
        await using var _a = app;
        Overwrite(path, "pages-plain.pdf");
        await app.AnswerNextPromptAsync("No");
        await Edit.FreeTextAsync(page, "just typed");
        await app.CommandAsync("reload");
        var s = await app.WaitForStateAsync(x => S9.Prompts(x, "reloadDiscards") == 1, "asked");
        s = await app.WaitForStateAsync(x => S9.Tab(x).GetProperty("dirty").GetBoolean(), "the change kept");
        Assert.Equal(0, S9.Tab(s).GetProperty("reloads").GetInt32());
    }

    [Trait("Req", "F30")]
    [Fact(Timeout = 180_000)] // E-F30-11: a free text still being typed when F5 comes is a change too: the user is asked, and it is kept on No
    public async Task E_F30_11_a_free_text_being_typed_is_asked_about()
    {
        using var files = new TempFiles();
        var path = files.Pdf("a.pdf", "simple-text.pdf");
        var (app, page) = await OpenAsync(path);
        await using var _a = app;
        Overwrite(path, "pages-plain.pdf");
        await app.AnswerNextPromptAsync("No");
        await Edit.FreeTextAsync(page, "still typing", commit: false);
        await app.CommandAsync("reload");
        var s = await app.WaitForStateAsync(x => S9.Prompts(x, "reloadDiscards") == 1, "asked");
        Assert.Equal(0, S9.Tab(s).GetProperty("reloads").GetInt32());
    }

    [Trait("Req", "F30")]
    [Fact(Timeout = 240_000)] // E-F30-09: a signed file read again asks again before its signature is invalidated (F21): the consent was for the file read before
    public async Task E_F30_09_a_signed_file_read_again_asks_again()
    {
        static void Signed(string doc, string pages)
        {
            var signed = Paths.Fixture("signed-fake.pdf");
            PagesEnv.MakeVariant(signed, "--pages", signed, Paths.Fixture("three-pages.pdf"), pages, "--", doc + ".signed");
            File.Move(doc + ".signed", doc, overwrite: true);
        }
        await using var env = await PagesEnv.OpenAsync("three-pages.pdf", transformDoc: doc => Signed(doc, "1-2"));
        await S9.WaitToolsAsync(env.App, "full", "none");
        await env.App.AnswerNextPromptAsync("Yes");    // the question of the page gesture: invalidate the signature
        await env.App.AnswerNextPromptAsync("Cancel"); // then no file to insert
        await env.Page.Locator("#viewsManagerAddFileButton").ClickAsync(new() { Force = true });
        await env.App.WaitForStateAsync(x => S9.Tab(x).GetProperty("signedPagesAcknowledged").GetBoolean(), "consent given");

        Signed(env.DocPath, "1-3");
        File.SetLastWriteTimeUtc(env.DocPath, DateTime.UtcNow.AddSeconds(5));
        await env.App.CommandAsync("reload");
        var s = await env.App.WaitForStateAsync(x => S9.NumPages(x) == 4 && S9.TabState(x) == "Ready", "read again");
        Assert.False(S9.Tab(s).GetProperty("signedPagesAcknowledged").GetBoolean());
    }

    [Trait("Req", "F30")]
    [Fact(Timeout = 120_000, DisableParallelization = true)] // E-F30-05: the real F5 key, the focus in the page: needs the foreground, so only with VERSOPDF_E2E_VISIBLE=1
    public async Task E_F30_05_the_real_f5_key_reads_a_changed_file_again()
    {
        if (!AppHost.Visible) Assert.Skip("set VERSOPDF_E2E_VISIBLE=1: real keys need a foreground window");
        using var files = new TempFiles();
        var path = files.Pdf("a.pdf", "simple-text.pdf");
        var (app, page) = await OpenAsync(path);
        await using var _a = app;
        if (!NativeInput.Focus(app.Process)) Assert.Skip("cannot take the foreground");
        await page.Locator("#viewer .page").First.ClickAsync();
        Overwrite(path, "pages-plain.pdf");
        Assert.True(NativeInput.Key(app.Process, 0x74)); // F5
        await app.WaitForStateAsync(x => S9.NumPages(x) == 5 && S9.TabState(x) == "Ready", "read again");
    }
}
