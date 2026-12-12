using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using VersoPdf.Facts;
using Xunit;

namespace VersoPdf.E2E;

// Repaired files, Ctrl+S during a reload, pagesSaveDiscard, the busy rules (Undo bar, Sign,
// export and flatten), lazy tab activation (200 ms rule), a slow session path, and the serialized settings writer.
// Contract used (F21): ConfirmContinue kinds `pagesRepaired` and `pagesSaveDiscard` (answers "Yes"/"No"), banner `pagesRepaired`,
// `getState.tabs[i].pending / pagesBusy`, page attribute data-verso-busy.
public class PagesRepairAndBusyE2ETests
{
    // `pages` empty pages, hand-built; withField adds a text field "f" on page 1 (a modification that can be made by script).
    static byte[] BigPdf(int pages, bool withField = false)
    {
        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        void Obj(string body)
        {
            offsets.Add(sb.Length);
            sb.Append(offsets.Count).Append(" 0 obj\n").Append(body).Append("\nendobj\n");
        }
        var first = 6;
        Obj(withField ? "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R] /DA (/Helv 12 Tf 0 g) /DR << /Font << /Helv 4 0 R >> >> >> >>" : "<< /Type /Catalog /Pages 2 0 R >>");
        Obj("<< /Type /Pages /Kids [" + string.Join(" ", Enumerable.Range(0, pages).Select(i => $"{first + i} 0 R")) + $"] /Count {pages} >>");
        Obj("<< /Length 0 >>\nstream\nendstream");
        Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        Obj(withField ? $"<< /Type /Annot /Subtype /Widget /FT /Tx /T (f) /V (start) /Rect [10 10 90 30] /F 4 /DA (/Helv 12 Tf 0 g) /P {first} 0 R >>" : "<< >>");
        for (var i = 0; i < pages; i++)
            Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> /Contents 3 0 R{(withField && i == 0 ? " /Annots [5 0 R]" : "")} >>");
        var xref = sb.Length;
        sb.Append("xref\n0 ").Append(offsets.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append(o.ToString("D10", System.Globalization.CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(offsets.Count + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    // One byte after the header line: every xref offset is off by one, qpdf repairs the file with exit code 3, pdf.js opens it.
    static void Damage(string path)
    {
        var good = File.ReadAllBytes(path);
        var bytes = new byte[good.Length + 1];
        Array.Copy(good, 0, bytes, 0, 9);
        bytes[9] = (byte)'\n';
        Array.Copy(good, 9, bytes, 10, good.Length - 9);
        File.WriteAllBytes(path, bytes);
    }

    static async Task<JsonElement> InBusyWindowAsync(IPage page, string body)
    {
        var handle = await page.WaitForFunctionAsync(
            "() => { if (document.documentElement.dataset.versoBusy !== 'true') return false; " + body + " }",
            null, new() { PollingInterval = 5, Timeout = 60_000 });
        return await handle.JsonValueAsync<JsonElement>();
    }

    static async Task AddFileAsync(PagesEnv env, int afterPage)
    {
        await env.Page.EvaluateAsync($"PDFViewerApplication.page = {afterPage}");
        await env.Page.Locator("#viewsManagerAddFileButton").ClickAsync(new() { Force = true, Timeout = 10_000 });
    }

    static int Npages(string pdf) => int.Parse(PdfFacts.Run(PdfFacts.QpdfExe, "--show-npages", pdf).Out.Trim(), System.Globalization.CultureInfo.InvariantCulture);

    [Trait("Req", "F21")]
    [Fact(Timeout = 300_000)] // F21: a pages save on the same file never replaces the original by a repaired version
    public async Task E_F21_24_a_damaged_file_is_never_overwritten_by_a_repaired_pages_save_and_save_as_is_offered()
    {
        await using var env = await PagesEnv.OpenAsync(transformDoc: Damage);
        Assert.Equal(3, PdfFacts.Run(PdfFacts.QpdfExe, "--check", env.DocPath).Code);            // the premise: qpdf repairs it (exit 3)
        await S9.WaitToolsAsync(env.App, "full", "none");
        await env.Panel.DeletePageAsync(3);
        await env.Panel.WaitMappingAsync([1, 2, 4, 5]);
        await Edit.WaitDirtyAsync(env.App, true);
        var sha = Qpdf.Sha(env.DocPath);

        await env.App.AnswerNextPromptAsync("No");                                                 // do not save the result as a new file
        await env.App.CommandAsync("save");
        var s = await env.App.WaitForStateAsync(x => S9.Prompts(x, "pagesRepaired") == 1, "pagesRepaired asked");
        await env.App.WaitForStateAsync(x => x.GetProperty("pendingSaves").GetInt32() == 0, "save finished");
        Assert.Equal(sha, Qpdf.Sha(env.DocPath));                                                  // the original is byte-identical
        Assert.True(S9.Tab(await env.App.GetStateAsync()).GetProperty("dirty").GetBoolean());     // and the tab keeps its changes

        var target = env.Output("repaired-copy.pdf");
        await env.App.AnswerNextPromptAsync("Yes");                                                // Save As...
        await env.App.AnswerNextPromptAsync(target);
        await env.App.CommandAsync("save");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!File.Exists(target) && sw.Elapsed < TimeSpan.FromSeconds(30)) await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(4, Npages(target));
        Assert.Equal(sha, Qpdf.Sha(env.DocPath));
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 300_000)] // F21: an export from a damaged file succeeds and says that the result was repaired
    public async Task E_F21_25_exporting_from_a_damaged_file_works_and_shows_the_repaired_banner()
    {
        await using var env = await PagesEnv.OpenAsync(transformDoc: Damage);
        await S9.WaitToolsAsync(env.App, "full", "none");
        await env.Panel.CheckAsync(1);
        await env.Panel.CheckAsync(2);
        var target = env.Output("extract.pdf");
        await env.App.AnswerNextPromptAsync(target);
        await env.Panel.ClickManageItemAsync("viewsManagerStatusActionExport");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!File.Exists(target) && sw.Elapsed < TimeSpan.FromSeconds(30)) await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(2, Npages(target));
        await env.App.WaitForStateAsync(x => S9.Banner(x) == "pagesRepaired", "the pagesRepaired banner");
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 300_000)] // F5: Ctrl+S while the tab reloads after an insertion waits for Ready and saves the inserted pages
    public async Task E_F21_26_save_during_the_reload_after_an_insertion_saves_once_the_tab_is_ready()
    {
        await using var env = await PagesEnv.OpenAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        var big = env.Output("big.pdf");
        File.WriteAllBytes(big, BigPdf(3000));
        await env.App.AnswerNextPromptAsync(big);
        await AddFileAsync(env, 2);
        await env.App.WaitForStateAsync(x => S9.Tab(x).GetProperty("workingCopy").GetBoolean() && S9.TabState(x) != "Ready", "the insertion is reloading", 120_000);
        await env.App.CommandAsync("save");                                                        // Ctrl+S during the reload
        await env.App.WaitForStateAsync(x => !S9.Tab(x).GetProperty("workingCopy").GetBoolean() && S9.TabState(x) == "Ready" && x.GetProperty("pendingSaves").GetInt32() == 0, "saved", 120_000);
        Assert.Equal(3005, Npages(env.DocPath));
        Assert.Equal(0, S9.Prompts(await env.App.GetStateAsync(), "saveError"));
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 300_000)] // F21: a change that slips in after the order was taken asks pagesSaveDiscard before the pages are written
    public async Task E_F21_27_a_change_after_the_order_of_a_pages_save_asks_pagesSaveDiscard()
    {
        await using var env = await PagesEnv.OpenAsync(transformDoc: doc => File.WriteAllBytes(doc, BigPdf(4000, withField: true)));
        await S9.WaitToolsAsync(env.App, "full", "none");
        await env.Panel.DeletePageAsync(3);
        await env.Panel.WaitMappingAsync([.. Enumerable.Range(1, 4000).Where(n => n != 3)]);
        await Edit.WaitDirtyAsync(env.App, true);
        await env.Page.EvaluateAsync("PDFViewerApplication.page = 1");
        await env.Page.WaitForSelectorAsync(".page[data-page-number='1'] .annotationLayer input", new() { State = WaitForSelectorState.Attached, Timeout = 20_000 });
        var sha = Qpdf.Sha(env.DocPath);
        await env.App.AnswerNextPromptAsync("No");
        await env.App.CommandAsync("save");
        await InBusyWindowAsync(env.Page, "return { busy: true };");
        await env.Page.EvaluateAsync("async () => { await new Promise(r => setTimeout(r, 60)); const el = document.querySelector(\".page[data-page-number='1'] .annotationLayer input\");" +
            "el.value = 'late'; el.dispatchEvent(new Event('input', { bubbles: true })); el.dispatchEvent(new Event('change', { bubbles: true })); }");
        var s = await env.App.WaitForStateAsync(x => S9.Prompts(x, "pagesSaveDiscard") == 1, "pagesSaveDiscard asked before writing", 120_000);
        Assert.Equal(0, S9.Prompts(s, "confirmDiscard"));                                          // the insertion keeps confirmDiscard, a pages save has its own kind
        s = await env.App.WaitForStateAsync(x => !S9.Tab(x).GetProperty("pagesBusy").GetBoolean() && x.GetProperty("pendingSaves").GetInt32() == 0, "released");
        Assert.Equal(sha, Qpdf.Sha(env.DocPath));                                                  // No: nothing written
        Assert.True(S9.Tab(s).GetProperty("dirty").GetBoolean());
        Assert.Equal("false", await env.Page.EvaluateAsync<string>("() => document.documentElement.dataset.versoBusy"));
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 300_000)] // F21: while the page is busy the pdf.js Undo bar and Sign are refused
    public async Task E_F21_28_while_busy_the_undo_bar_and_sign_are_refused()
    {
        await using var env = await PagesEnv.OpenAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        await env.App.AnswerNextPromptAsync(S9.MakeSignaturePng(env.Dir, "sig.png"));
        await env.App.CommandAsync("addSignature");
        await env.App.WaitForStateAsync(s => s.GetProperty("signatures").GetArrayLength() == 1, "signature listed");
        await env.Panel.DeletePageAsync(3);                                                        // the Undo bar is now offered
        await env.Panel.WaitMappingAsync([1, 2, 4, 5]);
        var big = env.Output("big.pdf");
        File.WriteAllBytes(big, BigPdf(6000));
        await env.App.AnswerNextPromptAsync(big);
        await AddFileAsync(env, 2);
        var seen = await InBusyWindowAsync(env.Page,
            "const undo = document.getElementById('viewsManagerStatusUndoButton'); if (undo) undo.click();" +
            "const m = PDFViewerApplication.pdfDocument?.pagesMapper?.getMapping?.(); return { mapping: m ? Array.from(m) : null };");
        Assert.Equal([1, 2, 4, 5], seen.GetProperty("mapping").EnumerateArray().Select(e => e.GetInt32()).ToArray());   // the click did not restore page 3
        await env.App.CommandAsync("insertSignature", new { index = 0 });                          // Sign during the insertion's qpdf phase
        await env.App.WaitForStateAsync(s => S9.NumPages(s) == 6004 && S9.Tab(s).GetProperty("workingCopy").GetBoolean(), "the insertion completed", 120_000);
        await env.Page.WaitForTimeoutAsync(1000);                                                  // a late insertion would have shown up by now
        Assert.Equal(0, await env.Panel.StampEditorsAsync());                                      // no signature was inserted
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 300_000)] // F21: an export releases the busy state right after the order; the annotation tool works afterwards
    public async Task E_F21_29_after_an_export_the_page_is_not_busy_and_the_annotation_tool_works()
    {
        await using var env = await PagesEnv.OpenAsync(transformDoc: doc => File.WriteAllBytes(doc, BigPdf(3000, withField: true)));
        await S9.WaitToolsAsync(env.App, "full", "none");
        await env.Page.EvaluateAsync("() => { for (const c of [...document.querySelectorAll('#thumbnailsView .thumbnail > input[type=checkbox]')].slice(0, 1500)) c.click(); }");
        var target = env.Output("extract.pdf");
        await env.App.AnswerNextPromptAsync(target);
        await env.Panel.ClickManageItemAsync("viewsManagerStatusActionExport");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!File.Exists(target) && sw.Elapsed < TimeSpan.FromSeconds(60)) await Task.Delay(200, TestContext.Current.CancellationToken);
        await env.App.WaitForStateAsync(s => !S9.Tab(s).GetProperty("pagesBusy").GetBoolean() && s.GetProperty("pendingSaves").GetInt32() == 0, "not busy after the export");
        Assert.Equal("false", await env.Page.EvaluateAsync<string>("() => document.documentElement.dataset.versoBusy"));
        await env.Page.Locator("#editorFreeTextButton").ClickAsync(new() { Force = true, Timeout = 10_000 });
        await env.Page.WaitForTimeoutAsync(500);
        Assert.Equal(3, await env.Panel.EditorModeAsync());                                        // FreeText tool started: nothing holds the page
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 300_000)] // F21: a flatten of changed pages also releases the busy state
    public async Task E_F21_30_after_a_flatten_of_changed_pages_the_page_is_not_busy()
    {
        await using var env = await PagesEnv.OpenAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        await env.Panel.DeletePageAsync(3);
        await env.Panel.WaitMappingAsync([1, 2, 4, 5]);
        var target = env.Output("flat.pdf");
        await env.App.AnswerNextPromptAsync(target);
        await env.App.CommandAsync("flatten");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!File.Exists(target) && sw.Elapsed < TimeSpan.FromSeconds(60)) await Task.Delay(200, TestContext.Current.CancellationToken);
        await env.App.WaitForStateAsync(s => !S9.Tab(s).GetProperty("pagesBusy").GetBoolean(), "not busy after the flatten");
        Assert.Equal("false", await env.Page.EvaluateAsync<string>("() => document.documentElement.dataset.versoBusy"));
    }
}

public class LazySessionE2ETests
{
    static string[] Make(TempFiles files, params string[] names) => [.. names.Select(n => files.Pdf(n))];

    [Trait("Req", "F20")]
    [Fact(Timeout = 180_000, DisableParallelization = true)] // F20: a pending tab loads after 200 ms of continuous activation only
    public async Task E_F20_11_cycling_quickly_through_pending_tabs_loads_only_the_one_where_you_stop()
    {
        var root = S9.NewRoot();
        using var files = new TempFiles();
        try
        {
            var f = Make(files, "a.pdf", "b.pdf", "c.pdf", "d.pdf", "e.pdf", "f.pdf");
            await using (var first = await AppHost.LaunchAsync(f, dataRoot: root))
            {
                await first.WaitForTabAsync("Ready", f.Length);
                await first.CommandAsync("activateTab", new { index = 0 });
                await S9.CloseGracefullyAsync(first);
            }
            await using var app = await AppHost.LaunchAsync([], dataRoot: root);
            await S9.WaitRestoredAsync(app, 6);
            for (var i = 0; i < 4; i++) await app.CommandAsync("nextTab");                         // Ctrl+Tab four times in a row: tabs 1, 2, 3, then 4
            var s = await app.WaitForStateAsync(x => S9.Active(x) == 4 && S9.TabState(x, 4) == "Ready", "the tab where the cycle stopped is loaded");
            Assert.Equal(["Ready", "Pending", "Pending", "Pending", "Ready", "Pending"], Enumerable.Range(0, 6).Select(i => S9.TabState(s, i)).ToArray());
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }

    [Trait("Req", "F20")]
    [Fact(Timeout = 300_000)] // An unreachable path of the active session tab never freezes the window
    public async Task E_F20_12_an_unreachable_active_session_tab_keeps_the_window_responsive_then_reports_the_open_error()
    {
        var root = S9.NewRoot();
        using var files = new TempFiles();
        try
        {
            var a = files.Pdf("a.pdf");
            const string Unreachable = @"\\192.0.2.1\share\slow.pdf";                              // TEST-NET-1: never answers
            S9.WriteSettings(root, new JsonObject
            {
                ["session"] = new JsonObject { ["files"] = new JsonArray(Unreachable, a), ["active"] = 0 },
            });
            await using var app = await AppHost.LaunchAsync([], dataRoot: root);
            var sawLoading = false;
            var answered = 0;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            JsonElement s = default;
            while (sw.Elapsed < TimeSpan.FromSeconds(150))
            {
                var call = System.Diagnostics.Stopwatch.StartNew();
                s = await app.GetStateAsync();                                                     // a frozen UI thread would stall this call
                Assert.True(call.Elapsed < TimeSpan.FromSeconds(5), "getState took " + call.Elapsed);
                answered++;
                if (S9.TabCount(s) > 0 && S9.TabState(s, 0) == "Loading") sawLoading = true;
                if (S9.Prompts(s, "error") >= 1) break;
                await Task.Delay(200, TestContext.Current.CancellationToken);
            }
            Assert.True(answered >= 3, "the control channel answered " + answered + " times");
            Assert.True(sawLoading, "the tab never showed Loading while the path resolved");
            Assert.True(S9.Prompts(s, "error") >= 1, "no opening error after the wait");
            s = await app.WaitForStateAsync(x => S9.TabCount(x) == 1, "the unreachable tab is gone");
            Assert.Equal(a, S9.TabPaths(s)[0], ignoreCase: true);
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }

    [Trait("Req", "S1")]
    [Fact(Timeout = 180_000)] // Rapid successive changes end in one consistent settings.json with every change
    public async Task E_F20_13_rapid_changes_leave_a_consistent_settings_file_with_all_of_them()
    {
        var root = S9.NewRoot();
        using var files = new TempFiles();
        try
        {
            var f = Make(files, "a.pdf", "b.pdf", "c.pdf", "d.pdf");
            await using (var app = await AppHost.LaunchAsync([f[0]], dataRoot: root))
            {
                await app.WaitForTabAsync("Ready");
                for (var i = 1; i < f.Length; i++)
                {
                    await app.AnswerNextPromptAsync(f[i]);
                    await app.CommandAsync("open");                                                // recent files and session change at each opening
                    // A Ctrl+O while the previous one has not shown its dialog yet does nothing (one dialog at a time): wait for the dialog.
                    await app.WaitForStateAsync(s => S9.Prompts(s, "openFile") == i, $"open dialog {i} shown");
                    await app.CommandAsync("toolsMenu", new { id = "restoreSession" });            // and so does the option: off, on, off, on...
                    await app.CommandAsync("toolsMenu", new { id = "restoreSession" });
                }
                await app.WaitForTabAsync("Ready", 4);
                await S9.CloseGracefullyAsync(app);                                                // the close waits for the pending writes
            }
            var settings = S9.Settings(root)!;                                                    // parses: never a torn file
            Assert.True(settings["restoreSession"] is null || settings["restoreSession"]!.GetValue<bool>());   // ticked an even number of times: on
            var recent = settings["recentFiles"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();
            Assert.Equal([f[3], f[2], f[1], f[0]], recent, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(f, S9.SessionFiles(settings), StringComparer.OrdinalIgnoreCase);
            Assert.NotNull(settings["window"]);                                                    // the placement written at close is there too
            Assert.Empty(Directory.GetFiles(root, "settings.json.*.tmp"));                         // no temporary file left behind
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }
}
