using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace VersoPdf.E2E;

// Operations of a tab queued behind a running one (saves, exclusive operations such as flatten) and the close of the tab or
// the window. qpdf is VersoPdf.TestHelper copied as qpdf.exe (--qpdf-dir), scripted by a "%fake-qpdf" comment appended to the
// document: each qpdf run waits sleep-ms first, so an operation stays in flight for a known time.
public class QueuedOperationTests
{
    static readonly string HelperDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "VersoPdf.TestHelper",
        "bin", new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name, "net11.0"));

    // A folder whose qpdf.exe is the helper (its apphost loads VersoPdf.TestHelper.dll from the same folder).
    static string FakeQpdfFolder(string parent)
    {
        var dir = Path.Combine(parent, "fake-qpdf");
        Directory.CreateDirectory(dir);
        foreach (var name in new[] { "VersoPdf.TestHelper.dll", "VersoPdf.TestHelper.runtimeconfig.json", "VersoPdf.TestHelper.deps.json" })
            File.Copy(Path.Combine(HelperDir, name), Path.Combine(dir, name));
        File.Copy(Path.Combine(HelperDir, "VersoPdf.TestHelper.exe"), Path.Combine(dir, "qpdf.exe"));
        return dir;
    }

    static string ScriptedPdf(TempFiles files, string name, string directives)
    {
        var path = files.Pdf(name);
        File.AppendAllText(path, "%fake-qpdf " + directives + "\n");
        return path;
    }

    static string Log(AppHost app) => string.Concat(Directory.GetFiles(Path.Combine(app.DataRoot, "logs"), "*.log").Select(f =>
    {
        using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new StreamReader(fs).ReadToEnd();
    }));

    static bool HasPrompt(JsonElement state, string kind) =>
        state.GetProperty("prompts").EnumerateArray().Any(p => p.GetProperty("kind").GetString() == kind);

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-15
    public async Task E_F5_15_closing_a_tab_never_removes_it_while_a_queued_save_as_is_running()
    {
        using var files = new TempFiles();
        var qpdf = FakeQpdfFolder(files.Dir);
        var path = ScriptedPdf(files, "doc.pdf", "sleep-ms=3000 pages=1");   // each save cleans for about 6 s (two qpdf runs)
        var copy = Path.Combine(files.Dir, "copy.pdf");
        await using var app = await AppHost.LaunchAsync([path], extraArgs: [$"--qpdf-dir={qpdf}"]);
        await app.WaitForTabAsync("Ready");

        await app.CommandAsync("save");                                          // operation 1, in flight
        await app.WaitForStateAsync(s => s.GetProperty("pendingSaves").GetInt32() > 0, "save in flight");
        await app.AnswerNextPromptAsync(copy);
        await app.CommandAsync("saveAs");                                        // operation 2, queued behind operation 1
        await app.CommandAsync("closeTab");                                      // asked while both are pending

        await app.WaitForStateAsync(s => s.GetProperty("tabs").GetArrayLength() == 0, "tab closed", 60_000);
        var copyWhenClosed = File.Exists(copy);
        // Whatever the queued Save As was going to do is over after its own cleaning time.
        var sw = Stopwatch.StartNew();
        while (!File.Exists(copy) && sw.Elapsed < TimeSpan.FromSeconds(15)) await Task.Delay(100, TestContext.Current.CancellationToken);
        var settled = await app.GetStateAsync();
        var prompts = settled.GetProperty("prompts").ToString();

        // Either the close waited for the queued Save As (written before the tab went away), or it cancelled it before its dialog.
        if (HasPrompt(settled, "saveFile"))
            Assert.True(copyWhenClosed, $"the tab was removed while the queued Save As (dialog answered) was still running; copy written afterwards: "
                + $"{File.Exists(copy)}; prompts: {prompts}; log:\n{Log(app)}");
        else
            Assert.False(File.Exists(copy), "a cancelled Save As wrote its file");
        Assert.False(HasPrompt(settled, "error"), $"an error was shown; prompts: {prompts}; log:\n{Log(app)}");
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-17
    public async Task E_F5_17_a_save_as_asked_while_the_close_confirmation_saves_is_written_before_the_tab_goes()
    {
        using var files = new TempFiles();
        var qpdf = FakeQpdfFolder(files.Dir);
        var path = ScriptedPdf(files, "doc.pdf", "sleep-ms=3000 pages=1");   // each save cleans for about 6 s (two qpdf runs)
        var copy = Path.Combine(files.Dir, "copy.pdf");
        await using var app = await AppHost.LaunchAsync([path], extraArgs: [$"--qpdf-dir={qpdf}"]);
        await app.WaitForTabAsync("Ready");
        await Edit.InkAsync(await app.GetPageAsync());
        await Edit.WaitDirtyAsync(app, true);

        await app.AnswerNextPromptAsync("Save");                                 // the close's question
        await app.AnswerNextPromptAsync(copy);                                   // the Save As dialog
        await app.CommandAsync("closeTab");
        await app.WaitForStateAsync(s => s.GetProperty("pendingSaves").GetInt32() > 0, "the confirmation's save in flight");
        await app.CommandAsync("saveAs");                                        // asked while the tab is still open

        await app.WaitForStateAsync(s => s.GetProperty("tabs").GetArrayLength() == 0, "tab closed", 60_000);
        var copyWhenClosed = File.Exists(copy);
        var settled = await app.GetStateAsync();
        var prompts = settled.GetProperty("prompts").ToString();

        Assert.True(HasPrompt(settled, "saveFile"), $"the Save As asked while the tab was open never showed its dialog; prompts: {prompts}; log:\n{Log(app)}");
        Assert.True(copyWhenClosed, $"the tab was removed before the Save As wrote its file; prompts: {prompts}; log:\n{Log(app)}");
        Assert.NotEmpty(Qpdf.Annotations(copy, "Ink"));
        Assert.NotEmpty(Qpdf.Annotations(path, "Ink"));                          // the confirmation's own save
        Assert.False(HasPrompt(settled, "error"), $"an error was shown; prompts: {prompts}; log:\n{Log(app)}");
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-18
    public async Task E_F5_18_a_save_as_asked_on_another_tab_while_the_window_close_saves_is_written_before_the_window_closes()
    {
        using var files = new TempFiles();
        var qpdf = FakeQpdfFolder(files.Dir);
        var a = ScriptedPdf(files, "a.pdf", "sleep-ms=3000 pages=1");   // its save cleans for about 6 s (two qpdf runs)
        var b = ScriptedPdf(files, "b.pdf", "sleep-ms=6000 pages=1");   // its Save As cleans for about 12 s: still running after a's save
        var copy = Path.Combine(files.Dir, "copy.pdf");
        await using var app = await AppHost.LaunchAsync([a, b], extraArgs: [$"--qpdf-dir={qpdf}"]);
        var s0 = await app.WaitForTabAsync("Ready", 2);
        await Edit.InkAsync(await app.GetPageByOriginAsync(s0.GetProperty("tabs")[1].GetProperty("origin").GetString()!));
        await Edit.WaitDirtyAsync(app, true, 1);
        await app.CommandAsync("activateTab", new { index = 0 });
        await app.WaitForStateAsync(s => s.GetProperty("activeTab").GetInt32() == 0, "tab a active");
        await Edit.InkAsync(await app.GetPageByOriginAsync(s0.GetProperty("tabs")[0].GetProperty("origin").GetString()!));
        await Edit.WaitDirtyAsync(app, true, 0);

        await app.AnswerNextPromptAsync("Save");                                 // the window close's question about a
        await app.AnswerNextPromptAsync(copy);                                   // the Save As dialog of b
        await app.AnswerNextPromptAsync("DontSave");                             // b, if asked while its Save As runs
        await app.CommandAsync("closeWindow");
        await app.WaitForStateAsync(s => s.GetProperty("pendingSaves").GetInt32() > 0, "the confirmation's save of a in flight");
        await app.CommandAsync("activateTab", new { index = 1 });
        await app.CommandAsync("saveAs");                                        // b, asked while the window is still open

        Assert.True(app.Process.WaitForExit(90_000), $"the application did not exit; log:\n{Log(app)}");
        Assert.True(File.Exists(copy), $"the window closed without the Save As asked during its confirmation; log:\n{Log(app)}");
        Assert.NotEmpty(Qpdf.Annotations(copy, "Ink"));
        Assert.NotEmpty(Qpdf.Annotations(a, "Ink"));                             // the confirmation's own save
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-19
    public async Task E_F5_19_a_save_as_asked_on_an_idle_tab_while_the_window_close_waits_for_another_tab_is_written_before_the_window_closes()
    {
        using var files = new TempFiles();
        var qpdf = FakeQpdfFolder(files.Dir);
        var a = ScriptedPdf(files, "a.pdf", "sleep-ms=3000 pages=1");   // its save cleans for about 6 s (two qpdf runs)
        var b = ScriptedPdf(files, "b.pdf", "sleep-ms=6000 pages=1");   // its Save As cleans for about 12 s: still running after a's save
        var copy = Path.Combine(files.Dir, "copy.pdf");
        await using var app = await AppHost.LaunchAsync([a, b], extraArgs: [$"--qpdf-dir={qpdf}"]);
        await app.WaitForTabAsync("Ready", 2);
        await app.CommandAsync("activateTab", new { index = 0 });
        await app.WaitForStateAsync(s => s.GetProperty("activeTab").GetInt32() == 0, "tab a active");

        await app.CommandAsync("save");                                          // a: an operation in flight, nothing modified
        await app.WaitForStateAsync(s => s.GetProperty("pendingSaves").GetInt32() > 0, "the save of a in flight");
        await app.AnswerNextPromptAsync(copy);                                   // the Save As dialog of b
        await app.CommandAsync("closeWindow");                                   // the confirmation waits for a only
        await app.CommandAsync("activateTab", new { index = 1 });
        await app.CommandAsync("saveAs");                                        // b, idle until now, asked while the confirmation waits

        Assert.True(app.Process.WaitForExit(90_000), $"the application did not exit; log:\n{Log(app)}");
        Assert.True(File.Exists(copy), $"the window closed without the Save As asked on the idle tab during its confirmation; log:\n{Log(app)}");
    }

    [Trait("Req", "S6")]
    [Fact(Timeout = 180_000, DisableParallelization = true)] // E-S6-01 (time measurement)
    public async Task E_S6_01_the_exit_does_not_wait_for_an_exclusive_operation_that_has_no_disk_write_in_flight()
    {
        using var files = new TempFiles();
        var qpdf = FakeQpdfFolder(files.Dir);
        var path = ScriptedPdf(files, "doc.pdf", "sleep-ms=20000 pages=1");  // the flatten's first qpdf run lasts 20 s
        await using var app = await AppHost.LaunchAsync([path, files.Pdf("hung.pdf")], extraArgs: [$"--qpdf-dir={qpdf}"]);
        var ready = await app.WaitForTabAsync("Ready", tabCount: 2);
        await app.CommandAsync("activateTab", new { index = 0 });
        // The second page never answers: the close confirmation waits for its check (a few seconds), then asks about it.
        var hungPage = await app.GetPageByOriginAsync(ready.GetProperty("tabs")[1].GetProperty("origin").GetString()!);
        await AppHost.WaitFirstCanvasAsync(hungPage);
        var hung = Task.Run(async () =>
        {
            try
            {
                await hungPage.EvaluateAsync("while (true) {}").WaitAsync(TimeSpan.FromSeconds(100), TestContext.Current.CancellationToken);
            }
            catch (Exception) { /* the connection dies with the application */ }
        }, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<TimeoutException>(() => hungPage.EvaluateAsync<int>("1").WaitAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken)); // hung now
        await app.AnswerNextPromptAsync(Path.Combine(files.Dir, "flat.pdf"));   // the flatten's target
        await app.AnswerNextPromptAsync("DontSave");                             // the close's question about the hung tab

        var sw = Stopwatch.StartNew();
        await app.CommandAsync("closeWindow");
        var flatten = await app.CommandAsync("flatten");                         // started after the close took its list of operations
        Assert.True(flatten.GetProperty("ok").GetBoolean(), "flatten refused: " + flatten);

        Assert.True(app.Process.WaitForExit(90_000), "application never exited");
        var elapsed = sw.Elapsed;
        _ = hung;
        var log = Log(app);
        Assert.False(log.Contains("exit with a save still writing", StringComparison.Ordinal), $"the exit waited for the operation ({elapsed}):\n{log}");
        // F5: the confirmation carried out the flatten requested during it. The scripted qpdf cannot flatten (it fails once its 20 s
        // run is over, so there is no output file): the proof is that the exit came after that run, which an exit that dropped the
        // flatten does in a few seconds.
        Assert.True(elapsed >= TimeSpan.FromSeconds(19), $"the window closed without waiting for the flatten requested during its confirmation ({elapsed}):\n{log}");
        // S6: the exit waits for nothing more than that flatten (its run, then the hung tab's check and the exit), not for another 15 s.
        Assert.True(elapsed < TimeSpan.FromSeconds(35), "exit took " + elapsed);
    }
}
