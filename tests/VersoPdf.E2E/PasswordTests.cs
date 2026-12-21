using System.Text.Json;
using Microsoft.Playwright;
using VersoPdf.Facts;
using Xunit;

namespace VersoPdf.E2E;

// F26: "Password protection…" in pdf.js's "»" menu. Test-mode contract: prompt kind password, text "" or "protected", answer "<new>", or
// "<current>|<new>" for a protected document; the target is the usual saveFile prompt; then passwordCopy, or passwordError with its code.
public class PasswordTests
{
    const string Secret = "Été à Genève 日本";

    static async Task AskAsync(AppHost app)
    {
        await Ribbon.PressAsync(app, "password");
    }

    static string Text(JsonElement state, string kind) => S9.LastPrompt(state, kind).GetProperty("text").GetString()!;
    static string? Code(JsonElement state) => S9.LastPrompt(state, "passwordError").GetProperty("code").GetString();

    static void Protect(string fixture, string target, string user, string owner) =>
        PagesEnv.MakeVariant("--encrypt", user, owner, "256", "--", Paths.Fixture(fixture), target);

    // Opens a protected file and types its password in pdf.js's dialog, as the user does.
    static async Task<(AppHost App, IPage Page)> OpenWithAsync(string path, string password)
    {
        var app = await AppHost.LaunchAsync([path]);
        var page = await app.GetPageAsync();
        await page.Locator("#passwordDialog #password").WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 30_000 });
        await page.Locator("#passwordDialog #password").FillAsync(password);
        await page.Keyboard.PressAsync("Enter");
        await app.WaitForTabAsync("Ready");
        await AppHost.WaitFirstCanvasAsync(page);
        return (app, page);
    }

    [Trait("Req", "F26")]
    [Fact(Timeout = 240_000)] // E-F26-01: what is shown, unsaved value included; the document and the tab stay as they are; the copy opens with the password
    public async Task E_F26_01_a_protected_copy_of_what_is_shown()
    {
        using var files = new TempFiles();
        var doc = files.Pdf("a.pdf", "pages-plain.pdf");
        var target = Path.Combine(files.Dir, "copy.pdf");
        var sha = Qpdf.Sha(doc);
        string log;
        await using (var app = await AppHost.LaunchAsync([doc]))
        {
            await app.WaitForTabAsync("Ready");
            var page = await app.GetPageAsync();
            await AppHost.WaitFirstCanvasAsync(page);
            await new Panel(page).FocusFieldAndTypeAsync("Bob");
            await Edit.WaitDirtyAsync(app, true);
            await app.AnswerNextPromptAsync(Secret);
            await app.AnswerNextPromptAsync(target);
            await AskAsync(app);
            var s = await app.WaitForStateAsync(x => S9.Prompts(x, "passwordCopy") == 1, "copy saved");
            Assert.Equal("", Text(s, "password"));
            Assert.Equal("a (protected).pdf", Text(s, "saveFile"));
            Assert.Contains("copy.pdf", Text(s, "passwordCopy"), StringComparison.Ordinal);
            Assert.True(S9.Tab(s).GetProperty("dirty").GetBoolean());
            Assert.Equal(1, S9.TabCount(s));
            Assert.Equal("Bob", await new Panel(page).FieldValueAsync());
            log = HungPage.Log(app);
        }
        Assert.Equal(sha, Qpdf.Sha(doc));
        Assert.DoesNotContain("Genève", log, StringComparison.Ordinal);
        Assert.Contains("password copy Success: copy.pdf", log, StringComparison.Ordinal);

        var (again, opened) = await OpenWithAsync(target, Secret);
        await using var _a = again;
        Assert.Equal(5, S9.NumPages(await again.GetStateAsync()));
        await opened.EvaluateAsync("PDFViewerApplication.page = 2");
        await opened.Locator(".page[data-page-number='2'] .annotationLayer input").First.WaitForAsync();
        Assert.Equal("Bob", await new Panel(opened).FieldValueAsync());
    }

    [Trait("Req", "F26")]
    [Fact(Timeout = 240_000)] // E-F26-02: a page deleted and not saved is not in the copy
    public async Task E_F26_02_the_copy_has_the_pages_in_the_order_shown()
    {
        await using var env = await PagesEnv.OpenAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        await env.Panel.DeletePageAsync(3);
        await env.Panel.WaitMappingAsync([1, 2, 4, 5]);
        var target = env.Output("copy.pdf");
        await env.App.AnswerNextPromptAsync("pw");
        await env.App.AnswerNextPromptAsync(target);
        await AskAsync(env.App);
        await env.App.WaitForStateAsync(x => S9.Prompts(x, "passwordCopy") == 1, "copy saved");
        var open = env.Output("open.pdf");
        PagesEnv.MakeVariant("--password=pw", "--decrypt", target, open);
        Assert.Equal(["MARKER-P1", "MARKER-P2", "MARKER-P4", "MARKER-P5"], PagesAssert.Markers(PdfFacts.Of(open)));
        await env.Panel.WaitMappingAsync([1, 2, 4, 5]);
    }

    [Trait("Req", "F26")]
    [Fact(Timeout = 240_000)] // E-F26-03: a wrong current password is asked again before any target; the right one gives a copy without a password
    public async Task E_F26_03_the_password_is_removed_with_the_current_one()
    {
        using var files = new TempFiles();
        var doc = Path.Combine(files.Dir, "locked.pdf");
        Protect("three-pages.pdf", doc, Secret, Secret);
        var sha = Qpdf.Sha(doc);
        var target = Path.Combine(files.Dir, "free.pdf");
        var (app, page) = await OpenWithAsync(doc, Secret);
        await using var _a = app;
        await app.AnswerNextPromptAsync("wrong|");
        await app.AnswerNextPromptAsync(Secret + "|");
        await app.AnswerNextPromptAsync(target);
        await AskAsync(app);
        var s = await app.WaitForStateAsync(x => S9.Prompts(x, "passwordCopy") == 1, "copy saved");
        Assert.Equal("protected", Text(s, "password"));
        Assert.Equal(2, S9.Prompts(s, "password"));
        Assert.Equal("WrongPassword", Code(s));
        Assert.Equal(1, S9.Prompts(s, "saveFile"));
        Assert.Equal("locked (no password).pdf", Text(s, "saveFile"));
        Assert.Equal(3, PdfFacts.Of(target).Pages);
        Assert.Contains("not encrypted", PdfFacts.Of(target).Encryption);
        Assert.Equal(sha, Qpdf.Sha(doc));
    }

    [Trait("Req", "F26")]
    [Fact(Timeout = 240_000)] // E-F26-04: refusals write nothing: restrictions, the open document as the target, a signature not confirmed, Cancel
    public async Task E_F26_04_refusals_write_nothing()
    {
        using var files = new TempFiles();
        var restricted = Path.Combine(files.Dir, "restricted.pdf");
        Protect("three-pages.pdf", restricted, "", "author");
        var signed = files.Pdf("signed.pdf", "signed-fake.pdf");
        var before = new[] { restricted, signed }.Select(Qpdf.Sha).ToArray();
        await using var app = await AppHost.LaunchAsync([restricted, signed]);
        await app.WaitForTabAsync("Ready", 2);
        async Task<IPage> TabAsync(int i)
        {
            await app.CommandAsync("activateTab", new { index = i });
            var page = await app.GetPageByOriginAsync(S9.Tab(await app.GetStateAsync(), i).GetProperty("origin").GetString()!);
            await AppHost.WaitFirstCanvasAsync(page);
            return page;
        }

        await TabAsync(0); // the ribbon acts on the tab shown
        await AskAsync(app);
        var s = await app.WaitForStateAsync(x => S9.Prompts(x, "passwordError") == 1, "restrictions refused");
        Assert.Equal("RestrictionsOnly", Code(s));
        Assert.Equal(0, S9.Prompts(s, "password"));

        var page = await TabAsync(1);
        await app.AnswerNextPromptAsync("No");
        await AskAsync(app);
        await app.WaitForStateAsync(x => S9.Prompts(x, "passwordSigned") == 1, "signature said first");
        await app.AnswerNextPromptAsync("Yes");
        await app.AnswerNextPromptAsync("pw");
        await app.AnswerNextPromptAsync(signed);
        await AskAsync(app);
        s = await app.WaitForStateAsync(x => S9.Prompts(x, "passwordError") == 2, "the document itself as the target");
        Assert.Equal("TargetIsSource", Code(s));
        Assert.Equal(1, S9.Prompts(s, "password"));
        await app.AnswerNextPromptAsync("Yes");
        await AskAsync(app); // then no answer: Cancel
        await app.WaitForStateAsync(x => S9.Prompts(x, "password") == 2, "cancelled");
        Assert.Equal(0, S9.Prompts(await app.GetStateAsync(), "passwordCopy"));
        Assert.Equal(before, new[] { restricted, signed }.Select(Qpdf.Sha).ToArray());
        Assert.Equal(2, Directory.GetFiles(files.Dir).Length);
    }

    [Trait("Req", "S6")]
    [Fact(Timeout = 180_000)] // E-PJ-21: usage no. 28, our item in the "»" menu, and the call that closes the menu. The menu is hidden by the ribbon (F29): the item still asks
    public async Task E_PJ_21_the_secondary_menu_holds_the_password_item()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        Assert.Equal("Password protection…", await page.Locator("#versoPassword").TextContentAsync());
        await page.EvaluateAsync("() => document.getElementById('versoPassword').click()");
        await app.WaitForStateAsync(x => S9.Prompts(x, "password") == 1, "dialog asked");
        Assert.False(await page.Locator("#secondaryToolbar").IsVisibleAsync());
    }
}
