using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using VersoPdf.Facts;
using Xunit;

namespace VersoPdf.E2E;

// Page guards (E-F21-19..23, E-PJ-15). Test-mode contract: Step9Helpers.cs plus:
//   getState.tabs[i].pagesPolicyApplied / pagesBusy, page attributes data-verso-busy and data-verso-policy, pagesTools {none, password}, banner pagesLocked.
public class PagesGuardE2ETests
{
    // A PDF of `pages` empty pages, hand-built: big enough that qpdf takes a moment, small enough for pdf.js to load as a working copy.
    static byte[] BigPdf(int pages)
    {
        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        void Obj(string body)
        {
            offsets.Add(sb.Length);
            sb.Append(offsets.Count).Append(" 0 obj\n").Append(body).Append("\nendobj\n");
        }
        Obj("<< /Type /Catalog /Pages 2 0 R >>");
        Obj("<< /Type /Pages /Kids [" + string.Join(" ", Enumerable.Range(0, pages).Select(i => $"{4 + i} 0 R")) + $"] /Count {pages} >>");
        Obj("<< /Length 0 >>\nstream\nendstream");
        for (var i = 0; i < pages; i++) Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> /Contents 3 0 R >>");
        var xref = sb.Length;
        sb.Append("xref\n0 ").Append(offsets.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append(o.ToString("D10", System.Globalization.CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(offsets.Count + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    static async Task AddFileAsync(PagesEnv env, int afterPage)
    {
        await env.Page.EvaluateAsync($"PDFViewerApplication.page = {afterPage}");
        await env.Page.Locator("#viewsManagerAddFileButton").ClickAsync(new() { Force = true, Timeout = 10_000 });
    }

    // Runs `body` (a JS function body returning a value) in the very turn in which the page first reports the busy state of a page operation.
    static async Task<JsonElement> InBusyWindowAsync(IPage page, string body)
    {
        var handle = await page.WaitForFunctionAsync(
            "() => { if (document.documentElement.dataset.versoBusy !== 'true') return false; " + body + " }",
            null, new() { PollingInterval = 5, Timeout = 60_000 });
        return await handle.JsonValueAsync<JsonElement>();
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 300_000)] // E-F21-19: while an insertion runs the page refuses the annotation tools
    public async Task E_F21_19_while_an_insertion_runs_the_page_is_busy_and_refuses_the_annotation_tools()
    {
        await using var env = await PagesEnv.OpenAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        var big = env.Output("big.pdf");
        File.WriteAllBytes(big, BigPdf(6000));
        await env.App.AnswerNextPromptAsync(big);
        await AddFileAsync(env, 2);
        var seen = await InBusyWindowAsync(env.Page,
            "document.getElementById('editorFreeTextButton').click(); return { mode: PDFViewerApplication.pdfViewer.annotationEditorMode, busy: document.documentElement.dataset.versoBusy };");
        Assert.NotEqual(3, seen.GetProperty("mode").GetInt32());                                  // the FreeText tool did not start
        await env.App.WaitForStateAsync(s => S9.NumPages(s) == 6005 && S9.Tab(s).GetProperty("workingCopy").GetBoolean(), "the insertion completed", 120_000);
        Assert.False(S9.Tab(await env.App.GetStateAsync()).GetProperty("pagesBusy").GetBoolean());    // released: the tab was reloaded with the working copy
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 300_000)] // E-F21-20: a change that slips in after the order was taken is not lost silently
    public async Task E_F21_20_a_change_after_the_order_was_taken_asks_before_the_insertion_replaces_the_page()
    {
        await using var env = await PagesEnv.OpenAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        await env.Page.EvaluateAsync("PDFViewerApplication.page = 2");
        await env.Page.WaitForSelectorAsync(".page[data-page-number='2'] .annotationLayer input", new() { State = WaitForSelectorState.Attached, Timeout = 20_000 });
        var big = env.Output("big.pdf");
        File.WriteAllBytes(big, BigPdf(6000));
        await env.App.AnswerNextPromptAsync(big);
        await env.App.AnswerNextPromptAsync("No");                                                 // the ConfirmDiscard that must come
        await AddFileAsync(env, 2);
        // the field value is changed by script, which the busy lock cannot see: the "modified" message arrives after the order
        await InBusyWindowAsync(env.Page, "return { busy: true };");
        await env.Page.EvaluateAsync("async () => { await new Promise(r => setTimeout(r, 60)); const el = document.querySelector(\".page[data-page-number='2'] .annotationLayer input\");" +
            "el.value = 'Bob'; el.dispatchEvent(new Event('input', { bubbles: true })); el.dispatchEvent(new Event('change', { bubbles: true })); }");
        var s = await env.App.WaitForStateAsync(x => S9.Prompts(x, "confirmDiscard") == 1, "ConfirmDiscard asked before the insertion replaces the page", 120_000);
        s = await env.App.WaitForStateAsync(x => !S9.Tab(x).GetProperty("pagesBusy").GetBoolean(), "the page is released");
        Assert.Equal(5, S9.NumPages(s));                                                          // No: nothing inserted
        Assert.False(S9.Tab(s).GetProperty("workingCopy").GetBoolean());
        Assert.True(S9.Tab(s).GetProperty("dirty").GetBoolean());                                 // the tab stays modified: the user's change is kept
        Assert.Equal("Bob", await env.Panel.FieldValueAsync());
        Assert.Equal("false", await env.Page.EvaluateAsync<string>("() => document.documentElement.dataset.versoBusy"));
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 300_000)] // E-F21-23: a pasted page counts as a page of the document (export selection and save)
    public async Task E_F21_23_a_pasted_page_is_exported_and_saved_in_the_displayed_order()
    {
        await using var env = await PagesEnv.OpenAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        await env.Panel.CopyAndPasteAsync(3, 5);                                                  // page 3 copied after the last page: 6 pages displayed
        await env.Panel.WaitMappingAsync([1, 2, 3, 4, 5, 3]);
        Assert.Equal(6, await env.Panel.ThumbCountAsync());
        await Edit.WaitDirtyAsync(env.App, true);

        foreach (var n in await env.Panel.CheckedPositionsAsync()) await env.Panel.CheckAsync(n);
        await env.Panel.CheckAsync(6);                                                            // the pasted page
        var extract = env.Output("pasted.pdf");
        await env.App.AnswerNextPromptAsync(extract);
        await env.Panel.ClickManageItemAsync("viewsManagerStatusActionExport");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!File.Exists(extract) && sw.Elapsed < TimeSpan.FromSeconds(30)) await Task.Delay(200, TestContext.Current.CancellationToken);
        var exported = PdfFacts.Of(extract);
        Assert.Equal(["MARKER-P3"], PagesAssert.Markers(exported));                               // the pasted page is in the extract

        var reloads = await env.ReloadsAsync();
        await env.App.CommandAsync("save");
        await Edit.WaitSavedAsync(env.App);
        await env.Panel.WaitReloadedAsync(env.App, 0, reloads);
        var saved = PdfFacts.Of(env.DocPath);
        Assert.Equal(["MARKER-P1", "MARKER-P2", "MARKER-P3", "MARKER-P4", "MARKER-P5", "MARKER-P3"], PagesAssert.Markers(saved));
        Assert.Equal(0, saved.CheckExitCode);
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 300_000)] // E-F21-21: a signed document asks before an insertion, and the host refuses a forged request
    public async Task E_F21_21_inserting_into_a_signed_document_needs_the_acknowledgement()
    {
        await using var env = await PagesEnv.OpenAsync("three-pages.pdf", transformDoc: doc =>
        {
            var signed = Paths.Fixture("signed-fake.pdf");
            PagesEnv.MakeVariant(signed, "--pages", signed, Paths.Fixture("three-pages.pdf"), "1-2", "--", doc + ".signed");
            File.Move(doc + ".signed", doc, overwrite: true);
        });
        await S9.WaitToolsAsync(env.App, "full", "none");
        var other = env.Files.Pdf("other-copy.pdf", "pages-other.pdf");

        await env.App.AnswerNextPromptAsync("No");                                                 // the question of the page gesture
        await AddFileAsync(env, 1);
        var s = await env.App.WaitForStateAsync(x => S9.Prompts(x, "signedPages") == 1, "signedPages asked by the + gesture");
        Assert.Equal(0, S9.Prompts(s, "openFile"));
        Assert.Equal(3, S9.NumPages(s));

        // a forged page that skips the guard: the host decides on its own
        await env.App.AnswerNextPromptAsync(other);
        await env.Page.EvaluateAsync("() => window.chrome.webview.postMessage({ v: 1, type: 'insertRequest', after: 1 })");
        s = await env.App.WaitForStateAsync(x => Edit.HasPrompt(x, "insertFailed", "signed"), "insertFailed (signed)");
        Assert.Equal(3, S9.NumPages(s));
        Assert.False(S9.Tab(s).GetProperty("workingCopy").GetBoolean());
        Assert.False(S9.Tab(s).GetProperty("dirty").GetBoolean());
    }
}

// An open-password document (E-F21-22, E-PJ-15). The password is typed in pdf.js's own dialog.
public class PasswordPagesE2ETests
{
    static async Task<(AppHost App, TempFiles Files, string Root, IPage Page)> OpenLockedAsync()
    {
        var files = new TempFiles();
        var root = S9.NewRoot();
        var doc = files.Pdf("locked.pdf", "pages-plain.pdf");
        var plain = doc + ".plain";
        File.Move(doc, plain);
        PagesEnv.MakeVariant("--encrypt", "userpw", "ownerpw", "256", "--", plain, doc);
        var app = await AppHost.LaunchAsync([doc], dataRoot: root, prepareDataRoot: r =>
            S9.WriteSettings(r, new JsonObject { ["restoreSession"] = false, ["preferences"] = new JsonObject { ["sidebarView"] = 1 } }));
        var page = await app.GetPageAsync();
        return (app, files, root, page);
    }

    static async Task EnterPasswordAsync(AppHost app, IPage page)
    {
        await page.WaitForSelectorAsync("#passwordDialog[open]", new() { State = WaitForSelectorState.Attached, Timeout = 30_000 });
        await page.Locator("#password").FillAsync("userpw");
        await page.Locator("#passwordSubmit").ClickAsync();
        await app.WaitForTabAsync("Ready");
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 240_000)] // E-F21-22
    public async Task E_F21_22_an_open_password_document_has_no_page_tools_and_says_why()
    {
        var (app, files, root, page) = await OpenLockedAsync();
        using var _f = files;
        await using var _a = app;
        try
        {
            await EnterPasswordAsync(app, page);
            await S9.WaitToolsAsync(app, "none", "password");
            await S9.WaitPolicyAppliedAsync(app);
            var panel = await Panel.OfAsync(app, 0);
            await panel.DragAsync(3, 1, mustSucceed: false);                                      // a refused gesture shows the banner
            await panel.AssertMappingUnchangedAsync();                                            // no gesture goes through
            await app.WaitForStateAsync(x => S9.Banner(x) == "pagesLocked", "the pagesLocked banner (reason password)");
            await panel.CheckAsync(2);
            Assert.False(await panel.IsCheckedAsync(2));
            Assert.False(await panel.TryClickManageItemAsync("viewsManagerStatusActionExport"));   // not even the export menu
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }

    [Trait("Req", "S6")]
    [Fact(Timeout = 240_000)] // E-PJ-15: canary for internal usage no. 22
    public async Task E_PJ_15_pdfjs_opens_its_password_dialog_for_an_open_password_document()
    {
        var (app, files, root, page) = await OpenLockedAsync();
        using var _f = files;
        await using var _a = app;
        try
        {
            await page.WaitForSelectorAsync("#passwordDialog[open]", new() { State = WaitForSelectorState.Attached, Timeout = 30_000 });
            Assert.True(await page.EvaluateAsync<bool>("() => document.getElementById('passwordDialog').open === true"));
            Assert.True(await page.Locator("#password").CountAsync() == 1 && await page.Locator("#passwordSubmit").CountAsync() == 1);
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }
}
