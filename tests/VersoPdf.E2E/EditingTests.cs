using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Xunit;

namespace VersoPdf.E2E;

// Annotations (F4), saving (F5), forms (F8). Files are checked with qpdf on disk after the host wrote them.
// Contract used here (control pipe): commands save / saveAs / closeTab / closeWindow / activateTab; answerNextPrompt queue;
// state.tabs[i].dirty (host-owned) and referenceSha256; state.prompts[] = {kind, text, code?}.
// Prompt kinds: openFile, saveFile (answer = path), confirmClose (answers Save|DontSave|Cancel), externalChange (Overwrite|SaveAs|Cancel),
// saveError (code ReadOnly|Locked|AccessDenied|DiskFull|Corrupt|Failed; info only), confirmExternal (Open|Cancel), tabsReloaded (info).
public class EditingTests
{
    static async Task<(AppHost app, string path, TempFiles files)> OpenAsync(string fixture = "simple-text.pdf", string name = "doc.pdf")
    {
        var files = new TempFiles();
        var path = files.Pdf(name, fixture);
        try
        {
            var app = await AppHost.LaunchAsync([path]);
            await app.WaitForTabAsync("Ready");
            return (app, path, files);
        }
        catch
        {
            files.Dispose();
            throw;
        }
    }

    static void AssertNoTempFiles(string dir) => AssertCleanFolder(dir);

    // no temp or backup files left, and nothing hidden (the safe-write temp file is created hidden)
    static void AssertCleanFolder(string dir)
    {
        Assert.All(Directory.GetFiles(dir), f => Assert.False(File.GetAttributes(f).HasFlag(FileAttributes.Hidden), "hidden: " + f));
        AssertNoTemps(dir);
    }

    static void AssertNoTemps(string dir) =>
        Assert.DoesNotContain(Directory.GetFileSystemEntries(dir), e => e.EndsWith(".versopdf-tmp", StringComparison.Ordinal) || e.EndsWith(".versopdf-bak", StringComparison.Ordinal));

    // ---------------- F4: annotation tools ----------------

    [Trait("Req", "F4")]
    [Fact(Timeout = 180_000)] // E-F4-01
    public async Task E_F4_01_free_text_is_saved_with_its_text_and_an_appearance_and_survives_reopening()
    {
        var (app, path, files) = await OpenAsync();
        using var _f = files;
        await using (app)
        {
            await Edit.FreeTextAsync(await app.GetPageAsync(), "Lu et approuvé 21/11/2026");
            await Edit.WaitDirtyAsync(app, true);
            await Edit.SaveCleanAsync(app);
            Qpdf.Check(path);
            var ft = Assert.Single(Qpdf.Annotations(path, "FreeText"));
            Assert.Contains("Lu et approuvé", Qpdf.Text(ft, "/Contents"));
            Assert.True(ft.TryGetProperty("/AP", out _), "no appearance stream");
        }
        await using var again = await AppHost.LaunchAsync([path]);
        await again.WaitForTabAsync("Ready");
        var page = await again.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        var subtypes = await page.EvaluateAsync<string[]>("async () => (await (await PDFViewerApplication.pdfDocument.getPage(1)).getAnnotations()).map(a => a.subtype)");
        Assert.Contains("FreeText", subtypes);
    }

    [Trait("Req", "F4")]
    [Fact(Timeout = 180_000)] // E-F4-02 (image through the paste path)
    public async Task E_F4_02_pasted_image_is_saved_as_a_stamp_with_an_image()
    {
        var (app, path, files) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        await Edit.PasteImageAsync(await app.GetPageAsync());
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        Qpdf.Check(path);
        var stamp = Assert.Single(Qpdf.Annotations(path, "Stamp"));
        Assert.True(stamp.TryGetProperty("/AP", out _));
        Assert.Contains(Qpdf.Dictionaries(path), d => Qpdf.Str(d, "/Subtype") == "/Image" && d.TryGetProperty("/Width", out var w) && w.GetInt32() == 60 && d.GetProperty("/Height").GetInt32() == 30);
    }

    [Trait("Req", "F4")]
    [Fact(Timeout = 180_000)] // E-F4-03
    public async Task E_F4_03_drawing_is_saved_as_ink()
    {
        var (app, path, files) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        await Edit.InkAsync(await app.GetPageAsync());
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        Assert.NotEmpty(Qpdf.Annotations(path, "Ink"));
    }

    [Trait("Req", "F4")]
    [Fact(Timeout = 180_000)] // E-F4-04
    public async Task E_F4_04_highlighted_text_is_saved_as_a_highlight()
    {
        var (app, path, files) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        await Edit.HighlightAsync(await app.GetPageAsync());
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        Assert.NotEmpty(Qpdf.Annotations(path, "Highlight"));
    }

    // ---------------- F5: saving ----------------

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-01 (+ a second save: every save is complete, annotations accumulate)
    public async Task E_F5_01_save_replaces_the_file_keeps_annotations_clears_dirty_leaves_no_temp_and_updates_the_reference()
    {
        var (app, path, files) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        var page = await app.GetPageAsync();
        await Edit.FreeTextAsync(page, "first");
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        Assert.Single(Qpdf.Annotations(path, "FreeText"));
        AssertNoTempFiles(files.Dir);
        var s = await app.GetStateAsync();
        Assert.Equal(Qpdf.Sha(path), s.GetProperty("tabs")[0].GetProperty("referenceSha256").GetString());
        Assert.False(Edit.HasPrompt(s, "saveError"));

        await Edit.InkAsync(page);
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        Assert.Single(Qpdf.Annotations(path, "FreeText"));
        Assert.NotEmpty(Qpdf.Annotations(path, "Ink"));
        AssertNoTempFiles(files.Dir);
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-02
    public async Task E_F5_02_save_as_writes_a_new_file_keeps_the_original_and_retargets_the_tab()
    {
        var (app, path, files) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        var originalHash = Qpdf.Sha(path);
        await Edit.FreeTextAsync(await app.GetPageAsync(), "copy me");
        await Edit.WaitDirtyAsync(app, true);
        var target = Path.Combine(files.Dir, "saved copy.pdf");
        await app.AnswerNextPromptAsync(target);
        await app.CommandAsync("saveAs");
        await Edit.WaitDirtyAsync(app, false);
        Assert.Equal(originalHash, Qpdf.Sha(path));
        Assert.Single(Qpdf.Annotations(target, "FreeText"));
        var s = await app.GetStateAsync();
        Assert.Equal(target, s.GetProperty("tabs")[0].GetProperty("path").GetString(), ignoreCase: true);
        Assert.Contains(s.GetProperty("prompts").EnumerateArray(), p => p.GetProperty("kind").GetString() == "saveFile");
        AssertNoTempFiles(files.Dir);
    }

    [Trait("Req", "F5")]
    [Theory] // E-F5-03: Cancel keeps the tab, Don't save closes without writing, Save writes then closes
    [InlineData("Cancel")]
    [InlineData("DontSave")]
    [InlineData("Save")]
    public async Task E_F5_03_closing_a_modified_tab_asks_and_obeys(string answer)
    {
        var (app, path, files) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        var before = Qpdf.Sha(path);
        await Edit.FreeTextAsync(await app.GetPageAsync(), "unsaved");
        await Edit.WaitDirtyAsync(app, true);
        await app.AnswerNextPromptAsync(answer);
        await app.CommandAsync("closeTab");
        var s = await app.WaitForStateAsync(x => Edit.HasPrompt(x, "confirmClose"), "close confirmation");
        switch (answer)
        {
            case "Cancel":
                await Task.Delay(500, TestContext.Current.CancellationToken);
                s = await app.GetStateAsync();
                Assert.Equal(1, s.GetProperty("tabs").GetArrayLength());
                Assert.True(s.GetProperty("tabs")[0].GetProperty("dirty").GetBoolean());
                Assert.Equal(before, Qpdf.Sha(path));
                break;
            case "DontSave":
                await app.WaitForStateAsync(x => x.GetProperty("tabs").GetArrayLength() == 0, "tab closed");
                Assert.Equal(before, Qpdf.Sha(path));
                break;
            default:
                await app.WaitForStateAsync(x => x.GetProperty("tabs").GetArrayLength() == 0, "tab closed after save");
                Assert.Single(Qpdf.Annotations(path, "FreeText"));
                break;
        }
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-04: closing the window asks once per modified tab; Cancel on the second keeps everything open
    public async Task E_F5_04_closing_the_window_with_two_modified_tabs_asks_twice_and_cancel_keeps_the_application()
    {
        var (app, path, files) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        var second = files.Pdf("second.pdf");
        Assert.True(app.StartClient(second).WaitForExit(10_000));
        await app.WaitForTabAsync("Ready", 2);
        foreach (var i in new[] { 0, 1 })
        {
            await app.CommandAsync("activateTab", new { index = i });
            await app.WaitForStateAsync(s => s.GetProperty("activeTab").GetInt32() == i, $"tab {i} active");
            var origin = (await app.GetStateAsync()).GetProperty("tabs")[i].GetProperty("origin").GetString()!;
            await Edit.FreeTextAsync(await app.GetPageByOriginAsync(origin), "edit " + i);
            await Edit.WaitDirtyAsync(app, true, i);
        }
        await app.AnswerNextPromptAsync("DontSave");
        await app.AnswerNextPromptAsync("Cancel");
        await app.CommandAsync("closeWindow");
        var s2 = await app.WaitForStateAsync(s => s.GetProperty("prompts").EnumerateArray().Count(p => p.GetProperty("kind").GetString() == "confirmClose") >= 2, "two confirmations");
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        Assert.False(app.Process.HasExited);
        Assert.Equal(1, (await app.GetStateAsync()).GetProperty("windowCount").GetInt32());
        Assert.Equal(2, s2.GetProperty("prompts").EnumerateArray().Count(p => p.GetProperty("kind").GetString() == "confirmClose"));
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-05: read-only file -> ReadOnly box, file and dirty flag untouched
    public async Task E_F5_05_read_only_file_reports_ReadOnly_and_stays_modified()
    {
        var (app, path, files) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        var before = Qpdf.Sha(path);
        await Edit.FreeTextAsync(await app.GetPageAsync(), "cannot save");
        await Edit.WaitDirtyAsync(app, true);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            await app.AnswerNextPromptAsync("Cancel");
            await app.CommandAsync("save");
            await Edit.WaitPromptAsync(app, "saveError", "ReadOnly");
            var s = await app.GetStateAsync();
            Assert.True(s.GetProperty("tabs")[0].GetProperty("dirty").GetBoolean());
            Assert.Equal(before, Qpdf.Sha(path));
            AssertNoTempFiles(files.Dir);
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-06: file held open by another program -> Locked box
    public async Task E_F5_06_locked_file_reports_Locked_and_stays_modified()
    {
        var (app, path, files) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        var before = Qpdf.Sha(path);
        await Edit.FreeTextAsync(await app.GetPageAsync(), "cannot save either");
        await Edit.WaitDirtyAsync(app, true);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) // no FileShare.Delete
        {
            await app.CommandAsync("save");
            await Edit.WaitPromptAsync(app, "saveError", "Locked");
            Assert.True((await app.GetStateAsync()).GetProperty("tabs")[0].GetProperty("dirty").GetBoolean());
        }
        Assert.Equal(before, Qpdf.Sha(path));
        AssertNoTempFiles(files.Dir);
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-08: text still being typed when Ctrl+S is pressed is in the file
    public async Task E_F5_08_text_still_in_edition_is_saved()
    {
        var (app, path, files) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        await Edit.FreeTextAsync(await app.GetPageAsync(), "still typing", commit: false);
        await app.CommandAsync("save");
        await Edit.WaitSavedAsync(app);
        var ft = Assert.Single(Qpdf.Annotations(path, "FreeText"));
        Assert.Contains("still typing", Qpdf.Text(ft, "/Contents"));
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-09: the file changed on disk after opening -> warning, never a silent overwrite
    public async Task E_F5_09_external_modification_warns_and_overwrites_only_on_request()
    {
        var (app, path, files) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        await Edit.FreeTextAsync(await app.GetPageAsync(), "mine");
        await Edit.WaitDirtyAsync(app, true);
        var theirs = File.ReadAllBytes(path).Concat(Encoding.ASCII.GetBytes("\n% edited elsewhere\n")).ToArray();
        File.WriteAllBytes(path, theirs);

        await app.AnswerNextPromptAsync("Cancel");
        await app.CommandAsync("save");
        await Edit.WaitPromptAsync(app, "externalChange");
        Assert.Equal(theirs, File.ReadAllBytes(path));
        Assert.True((await app.GetStateAsync()).GetProperty("tabs")[0].GetProperty("dirty").GetBoolean());

        await app.AnswerNextPromptAsync("Overwrite");
        await app.CommandAsync("save");
        await Edit.WaitDirtyAsync(app, false);
        Assert.Single(Qpdf.Annotations(path, "FreeText"));
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-10: after a save, a renderer crash reloads the saved version (reference buffer)
    public async Task E_F5_10_crash_after_save_reloads_the_saved_version()
    {
        var (app, path, files) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        var page = await app.GetPageAsync();
        await Edit.FreeTextAsync(page, "persisted");
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        var origin = (await app.GetStateAsync()).GetProperty("tabs")[0].GetProperty("origin").GetString()!;
        var cdp = await page.Context.NewCDPSessionAsync(page).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        try
        {
            await cdp.SendAsync("Page.crash").WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        catch (Exception e) when (e is Microsoft.Playwright.PlaywrightException or TimeoutException) { }
        var s = await app.WaitForStateAsync(x => x.GetProperty("tabs")[0].GetProperty("reloads").GetInt32() >= 1 && x.GetProperty("tabs")[0].GetProperty("state").GetString() == "Ready", "reloaded");
        Assert.Equal(Qpdf.Sha(path), s.GetProperty("tabs")[0].GetProperty("referenceSha256").GetString());
        await app.ReconnectAsync();
        var again = await app.GetPageByOriginAsync(origin);
        await AppHost.WaitFirstCanvasAsync(again);
        var subtypes = await again.EvaluateAsync<string[]>("async () => (await (await PDFViewerApplication.pdfDocument.getPage(1)).getAnnotations()).map(a => a.subtype)");
        Assert.Contains("FreeText", subtypes);
    }

    // ---------------- F8: forms ----------------

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-07 + E-PJ-04 (onSetModified chain also covers form fields)
    public async Task E_F5_07_changing_a_form_field_marks_the_tab_modified()
    {
        var (app, _, files) = await OpenAsync("form.pdf", "form.pdf");
        using var _f = files;
        await using var _a = app;
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        Assert.Equal("function", await page.EvaluateAsync<string>("typeof PDFViewerApplication.pdfDocument.annotationStorage.onSetModified"));
        var field = page.Locator(".textWidgetAnnotation input, .textWidgetAnnotation textarea").First;
        await field.WaitForAsync();
        Assert.False((await app.GetStateAsync()).GetProperty("tabs")[0].GetProperty("dirty").GetBoolean());
        await field.FillAsync("Ada");
        await Edit.WaitDirtyAsync(app, true);
    }

    [Trait("Req", "F8")]
    [Fact(Timeout = 180_000)] // E-F8-01
    public async Task E_F8_01_filled_text_field_and_checked_box_are_saved_and_read_back()
    {
        var (app, path, files) = await OpenAsync("form.pdf", "form.pdf");
        using var _f = files;
        await using (app)
        {
            var page = await app.GetPageAsync();
            await AppHost.WaitFirstCanvasAsync(page);
            await page.Locator(".textWidgetAnnotation input, .textWidgetAnnotation textarea").First.FillAsync("Ada Lovelace");
            await page.Locator(".buttonWidgetAnnotation.checkBox input").First.CheckAsync();
            await Edit.WaitDirtyAsync(app, true);
            await Edit.SaveCleanAsync(app);
            Qpdf.Check(path);
            var fields = Qpdf.Dictionaries(path);
            Assert.Contains(fields, d => Qpdf.Text(d, "/T") == "name" && Qpdf.Text(d, "/V") == "Ada Lovelace");
            Assert.Contains(fields, d => Qpdf.Text(d, "/T") == "agree" && Qpdf.Str(d, "/V") == "/Yes");
        }
        await using var again = await AppHost.LaunchAsync([path]);
        await again.WaitForTabAsync("Ready");
        var p2 = await again.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(p2);
        Assert.Equal("Ada Lovelace", await p2.Locator(".textWidgetAnnotation input, .textWidgetAnnotation textarea").First.InputValueAsync());
        Assert.True(await p2.Locator(".buttonWidgetAnnotation.checkBox input").First.IsCheckedAsync());
    }

    [Trait("Req", "F8")]
    [Fact(Timeout = 180_000)] // E-F8-02: calculation scripts do not run; the typed value is saved as typed
    public async Task E_F8_02_form_javascript_does_not_run_and_the_typed_value_is_saved_unchanged()
    {
        var (app, path, files) = await OpenAsync("javascript.pdf", "js.pdf");
        using var _f = files;
        await using var _a = app;
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        var field = page.Locator(".textWidgetAnnotation input, .textWidgetAnnotation textarea").First;
        await field.FillAsync("typed by hand");
        await field.BlurAsync();
        await page.WaitForTimeoutAsync(500);
        Assert.Equal("typed by hand", await field.InputValueAsync());
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        Assert.Contains(Qpdf.Dictionaries(path), d => Qpdf.Text(d, "/T") == "t" && Qpdf.Text(d, "/V") == "typed by hand");
        Assert.DoesNotContain(Qpdf.Dictionaries(path), d => Qpdf.Text(d, "/V") == "CHANGED");
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-11: Save As onto another path of the tab's own file (here a directory junction) is still that file
    public async Task E_F5_11_save_as_onto_another_path_of_the_same_file_still_detects_an_external_change()
    {
        using var files = new TempFiles();
        var path = files.Pdf(Path.Combine("real", "doc.pdf"));
        var alias = Path.Combine(files.Dir, "alias");
        MakeJunction(alias, Path.GetDirectoryName(path)!);
        try
        {
            await using var app = await AppHost.LaunchAsync([path]);
            await app.WaitForTabAsync("Ready");
            await Edit.FreeTextAsync(await app.GetPageAsync(), "mine");
            await Edit.WaitDirtyAsync(app, true);
            var theirs = File.ReadAllBytes(path).Concat(Encoding.ASCII.GetBytes("\n% edited elsewhere\n")).ToArray();
            File.WriteAllBytes(path, theirs);

            await app.AnswerNextPromptAsync(Path.Combine(alias, "doc.pdf"));
            await app.AnswerNextPromptAsync("Cancel");
            await app.CommandAsync("saveAs");

            await Edit.WaitPromptAsync(app, "externalChange");
            Assert.Equal(theirs, File.ReadAllBytes(path));
        }
        finally
        {
            Directory.Delete(alias);   // the link only, never its target
        }
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-12: a clean tab closed while the window close is asking about another tab is never asked about
    public async Task E_F5_12_a_clean_tab_closed_during_a_window_close_is_closed_without_a_question()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("clean.pdf")]);
        await app.WaitForTabAsync("Ready");
        Assert.True(app.StartClient(files.Pdf("dirty.pdf")).WaitForExit(10_000));
        var s0 = await app.WaitForTabAsync("Ready", 2);
        await Edit.FreeTextAsync(await app.GetPageByOriginAsync(s0.GetProperty("tabs")[1].GetProperty("origin").GetString()!), "unsaved");
        await Edit.WaitDirtyAsync(app, true, 1);
        var clean = await app.GetPageByOriginAsync(s0.GetProperty("tabs")[0].GetProperty("origin").GetString()!);
        // The clean page is busy for 1 s (less than the 2 s check timeout): both close paths ask it whether it is modified meanwhile.
        _ = clean.EvaluateAsync("() => { const end = Date.now() + 1000; while (Date.now() < end) {} }");
        await Task.Delay(200, TestContext.Current.CancellationToken);

        await app.AnswerNextPromptAsync("Cancel");   // the window close asks about dirty.pdf: the window stays
        await app.CommandAsync("closeTab", new { index = 0 });
        await app.CommandAsync("closeWindow");

        await app.WaitForStateAsync(x => x.GetProperty("tabs").GetArrayLength() == 1, "clean tab closed", 10_000);
        var asked = (await app.GetStateAsync()).GetProperty("prompts").EnumerateArray()
            .Where(p => p.GetProperty("kind").GetString() == "confirmClose").Select(p => p.GetProperty("text").GetString()).ToList();
        Assert.Single(asked);
        Assert.Contains("dirty.pdf", asked[0]);
    }

    // A directory junction needs no privilege (unlike a symbolic link).
    static void MakeJunction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(Directory.Exists(link), $"mklink /J failed ({p.ExitCode})");
    }
}

// Data-loss regressions: dirty tracking after edits of saved annotations, overlapping saves, document hints vs preferences.
public class SaveRegressionTests
{
    static async Task<(AppHost app, TempFiles files, string path)> OpenAsync(string fixture = "simple-text.pdf", string[]? extra = null, string? root = null)
    {
        var files = new TempFiles();
        var path = files.Pdf("doc.pdf", fixture);
        var app = await AppHost.LaunchAsync([path], dataRoot: root, extraArgs: extra);
        await app.WaitForTabAsync("Ready");
        return (app, files, path);
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // after a save, moving or retyping an existing annotation makes the tab modified again and closing asks
    public async Task Editing_a_saved_annotation_marks_the_tab_modified_again()
    {
        var (app, files, _) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        var page = await app.GetPageAsync();
        await Edit.FreeTextAsync(page, "one");
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        await Edit.ClickToolbarAsync(page, "editorFreeTextButton");                // tool on: existing editors can be selected
        var box = (await page.Locator(".freeTextEditor").First.BoundingBoxAsync())!;
        await page.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + box.Height / 2);
        await page.Mouse.ClickAsync(box.X + box.Width / 2, box.Y + box.Height / 2);   // select first: pdf.js only starts a move on an already selected editor
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(box.X + box.Width / 2 + 60, box.Y + box.Height / 2 + 40, new() { Steps = 8 });
        await page.Mouse.UpAsync();
        await Edit.WaitDirtyAsync(app, true);                                       // moved
        await Edit.SaveCleanAsync(app);
        await page.Locator(".freeTextEditor").First.DblClickAsync();
        await page.Keyboard.PressAsync("Control+A");
        await page.Keyboard.TypeAsync("two");
        await page.Keyboard.PressAsync("Escape");
        await Edit.WaitDirtyAsync(app, true);                                       // retyped
        await app.AnswerNextPromptAsync("Cancel");
        await app.CommandAsync("closeTab");
        await Edit.WaitPromptAsync(app, "confirmClose");
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // a form edit typed while a save is in flight is in the file or leaves the tab modified, never clean-and-lost
    public async Task Edit_during_a_save_is_never_clean_and_lost()
    {
        var (app, files, path) = await OpenAsync("form.pdf");
        using var _f = files;
        await using var _a = app;
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        var field = page.Locator(".textWidgetAnnotation input, .textWidgetAnnotation textarea").First;
        await field.FillAsync("first");
        await Edit.WaitDirtyAsync(app, true);
        await app.CommandAsync("save");
        await field.FillAsync("typed during save");
        await Task.Delay(4000, TestContext.Current.CancellationToken);
        var dirty = (await app.GetStateAsync()).GetProperty("tabs")[0].GetProperty("dirty").GetBoolean();
        var saved = Qpdf.Dictionaries(path).Any(d => Qpdf.Text(d, "/T") == "name" && Qpdf.Text(d, "/V") == "typed during save");
        Assert.True(dirty || saved, "tab is clean but the last edit is not in the file");
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // two saves back to back, then a third with a newer edit: no stalled request, latest edit in the file
    public async Task Overlapping_saves_do_not_stall_and_the_next_save_succeeds()
    {
        var (app, files, path) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        var page = await app.GetPageAsync();
        await Edit.FreeTextAsync(page, "first");
        await Edit.WaitDirtyAsync(app, true);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await app.CommandAsync("save");
        await app.CommandAsync("save");                                             // issued while the first is in flight
        await Edit.WaitDirtyAsync(app, false);
        await Edit.InkAsync(page);
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(25), "a save waited for the 30 s timeout: " + sw.Elapsed);
        Assert.Single(Qpdf.Annotations(path, "FreeText"));
        Assert.NotEmpty(Qpdf.Annotations(path, "Ink"));
        Assert.False(Edit.HasPrompt(await app.GetStateAsync(), "saveError"));
    }

    [Trait("Req", "F11")]
    [Fact(Timeout = 180_000)] // the document's own PageMode / PageLayout hints are not the user's choice and must not be saved as preferences
    public async Task Document_view_hints_do_not_change_saved_preferences()
    {
        var root = Path.Combine(Path.GetTempPath(), "versopdf-e2e-hints-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (app, files, _) = await OpenAsync("outlines.pdf", root: root);
            using var _f = files;
            await using (app)
            {
                await AppHost.WaitFirstCanvasAsync(await app.GetPageAsync());
                await app.CommandAsync("closeWindow");
                Assert.True(app.Process.WaitForExit(15_000));
            }
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "settings.json")));
            if (!doc.RootElement.TryGetProperty("preferences", out var p)) return;
            Assert.False(p.TryGetProperty("sidebarView", out _) || p.TryGetProperty("spreadMode", out _) || p.TryGetProperty("scrollMode", out _), p.ToString());
        }
        finally
        {
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException) { }
        }
    }
}

public class CloseDuringSaveTests
{
    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // the window closing right after `save` waits for the write; the original is never missing, no temp left
    public async Task Closing_the_window_right_after_save_waits_for_the_write()
    {
        using var files = new TempFiles();
        var path = files.Pdf("doc.pdf");
        await using var app = await AppHost.LaunchAsync([path]);
        await app.WaitForTabAsync("Ready");
        await Edit.FreeTextAsync(await app.GetPageAsync(), "written before exit");
        await Edit.WaitDirtyAsync(app, true);
        await app.CommandAsync("save");
        var sawPending = false;
        try
        {
            await app.CommandAsync("closeWindow");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!app.Process.HasExited && sw.Elapsed < TimeSpan.FromSeconds(30))
            {
                Assert.True(File.Exists(path), "original missing during the write");
                try
                {
                    sawPending |= (await app.GetStateAsync()).GetProperty("pendingSaves").GetInt32() > 0;
                }
                catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException) { }
                await Task.Delay(30, TestContext.Current.CancellationToken);
            }
        }
        catch (IOException) { /* the application exited while we were talking to it */ }
        Assert.True(app.Process.WaitForExit(30_000), "application never exited");
        _ = sawPending; // either observed in flight, or the save had already finished: both are fine
        Assert.Single(Qpdf.Annotations(path, "FreeText"));
        Assert.DoesNotContain(Directory.GetFileSystemEntries(files.Dir), e => e.EndsWith(".versopdf-tmp", StringComparison.Ordinal) || e.EndsWith(".versopdf-bak", StringComparison.Ordinal));
    }
}

public class ViewChangeTests
{
    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // zooming and rotating the view is not an edit: the tab stays clean and closing asks nothing
    public async Task Zoom_and_rotation_after_a_save_do_not_mark_the_tab_modified()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("doc.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await Edit.FreeTextAsync(page, "annotated");
        await Edit.InkAsync(page);
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        await page.EvaluateAsync("() => { const v = PDFViewerApplication; v.zoomIn(); v.zoomIn(); v.zoomOut(); v.rotatePages(90); v.rotatePages(-90); v.pdfViewer.currentScaleValue = 'page-fit'; }");
        await page.WaitForTimeoutAsync(1000);
        await Edit.WaitSavedAsync(app);
        await app.CommandAsync("closeTab");
        await app.WaitForStateAsync(s => s.GetProperty("tabs").GetArrayLength() == 0, "tab closed without asking");
        Assert.False(Edit.HasPrompt(await app.GetStateAsync(), "confirmClose"));
    }
}
