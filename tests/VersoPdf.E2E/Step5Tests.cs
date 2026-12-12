using System.Diagnostics;
using Microsoft.Win32;
using Xunit;
using VersoPdf.Testing;

namespace VersoPdf.E2E;

// Flatten (F6), signature button (F7), file association (F10).
// Contract (control pipe): commands flatten (answers: saveFile path, then flattenWarning Continue|Cancel), addSignature (answer: image path),
// insertSignature {index}, registerAssociations. state.signatures[] = display names. Prompt kinds: flattenWarning (text lists page, excerpt,
// offending characters), flattenError (code TargetIsSource|PasswordProtected|Failed), noSignatures. Signatures live in <data-root>\signatures in test mode.
public class Step5Tests
{
    static async Task<(AppHost app, TempFiles files, string path)> OpenAsync(string fixture = "simple-text.pdf")
    {
        var files = new TempFiles();
        var path = files.Pdf("doc.pdf", fixture);
        var app = await AppHost.LaunchAsync([path]);
        await app.WaitForTabAsync("Ready");
        return (app, files, path);
    }

    static string Mutool(params string[] args)
    {
        var psi = new ProcessStartInfo(Repo.MutoolExe) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd();
        Assert.True(p.WaitForExit(60_000));
        return o;
    }

    static int Remaining(string pdf) => Qpdf.Annotations(pdf, "FreeText").Count + Qpdf.Annotations(pdf, "Stamp").Count;

    [Trait("Req", "F6")]
    [Fact(Timeout = 180_000)] // E-F6-01 + E-F6-02
    public async Task E_F6_01_flatten_exports_a_copy_without_annotations_and_leaves_source_and_tab_alone()
    {
        var (app, files, path) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        var page = await app.GetPageAsync();
        await Edit.FreeTextAsync(page, "Lu et approuvé");
        await Edit.PasteImageAsync(page);
        await Edit.WaitDirtyAsync(app, true);
        var before = Qpdf.Sha(path);
        var target = Path.Combine(files.Dir, "doc (flattened).pdf");

        await app.AnswerNextPromptAsync(path);                                // E-F6-02: the tab's own file is refused
        await app.CommandAsync("flatten");
        await Edit.WaitPromptAsync(app, "flattenError", "TargetIsSource");
        Assert.Equal(before, Qpdf.Sha(path));

        await app.AnswerNextPromptAsync(target);
        await app.CommandAsync("flatten");
        var sw = Stopwatch.StartNew();
        while (!File.Exists(target) && sw.Elapsed < TimeSpan.FromSeconds(30)) await Task.Delay(200, TestContext.Current.CancellationToken);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Qpdf.Check(target);
        Assert.Equal(0, Remaining(target));
        Assert.Contains("Lu et approuv", Mutool("draw", "-F", "txt", "-o", "-", target));
        Assert.Equal(before, Qpdf.Sha(path));
        var tab = (await app.GetStateAsync()).GetProperty("tabs")[0];
        Assert.True(tab.GetProperty("dirty").GetBoolean());
        Assert.Equal(path, tab.GetProperty("path").GetString(), ignoreCase: true);
    }

    [Trait("Req", "F6")]
    [Fact(Timeout = 180_000)] // E-F6-03: text qpdf cannot flatten is announced first; Cancel produces nothing, Continue keeps the annotation
    public async Task E_F6_03_non_winansi_free_text_is_announced_before_flattening()
    {
        var (app, files, path) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        await Edit.FreeTextAsync(await app.GetPageAsync(), "Signé ✓");
        await Edit.WaitDirtyAsync(app, true);
        var target = Path.Combine(files.Dir, "out.pdf");
        await app.AnswerNextPromptAsync(target);
        await app.AnswerNextPromptAsync("Cancel");
        await app.CommandAsync("flatten");
        var s = await app.WaitForStateAsync(x => Edit.HasPrompt(x, "flattenWarning"), "warning");
        var text = s.GetProperty("prompts").EnumerateArray().First(p => p.GetProperty("kind").GetString() == "flattenWarning").GetProperty("text").GetString();
        Assert.Contains("✓", text);
        Assert.Contains("Signé", text);
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        Assert.False(File.Exists(target));

        await app.AnswerNextPromptAsync(target);
        await app.AnswerNextPromptAsync("Continue");
        await app.CommandAsync("flatten");
        var sw = Stopwatch.StartNew();
        while (!File.Exists(target) && sw.Elapsed < TimeSpan.FromSeconds(30)) await Task.Delay(200, TestContext.Current.CancellationToken);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.Single(Qpdf.Annotations(target, "FreeText"));
    }

    [Trait("Req", "F7")]
    [Fact(Timeout = 180_000)] // E-F7-01 (+ the host "add a signature image" command)
    public async Task E_F7_01_signature_is_added_by_the_host_and_inserted_at_5_cm_centered()
    {
        var files = new TempFiles();
        using var _f = files;
        var png = Path.Combine(files.Dir, "sig.png");
        Mutool("draw", "-r", "72", "-o", png, Paths.Fixture("signature-source.pdf")); // true 600 x 200 px
        var doc = files.Pdf("doc.pdf");
        await using var app = await AppHost.LaunchAsync([doc]);
        await app.WaitForTabAsync("Ready");
        await app.AnswerNextPromptAsync(png);
        await app.CommandAsync("addSignature");
        var s = await app.WaitForStateAsync(x => x.GetProperty("signatures").GetArrayLength() == 1, "signature listed");
        Assert.Equal("sig.png", s.GetProperty("signatures")[0].GetString());
        Assert.True(File.Exists(Path.Combine(app.DataRoot, "signatures", "sig.png")));

        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        var c = await page.EvaluateAsync<double[]>(@"() => {   // centre of the visible part of page 1, in PDF points
            const p = document.querySelector('.page[data-page-number=""1""] canvas').getBoundingClientRect(), v = document.getElementById('viewerContainer').getBoundingClientRect();
            const l = Math.max(p.left, v.left), r = Math.min(p.right, v.right), t = Math.max(p.top, v.top), b = Math.min(p.bottom, v.bottom), k = p.width / 612; // canvas rect: no page border
            return [((l + r) / 2 - p.left) / k, 792 - ((t + b) / 2 - p.top) / k]; }");
        await app.CommandAsync("insertSignature", new { index = 0 });
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        var rect = Assert.Single(Qpdf.Annotations(doc, "Stamp")).GetProperty("/Rect").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        Assert.Equal(141.7, rect[2] - rect[0], 0.5);
        Assert.Equal(47.2, rect[3] - rect[1], 0.5);
        Assert.Equal(c[0], (rect[0] + rect[2]) / 2, 1.5);
        Assert.Equal(c[1], (rect[1] + rect[3]) / 2, 1.5);
        Assert.Contains(Qpdf.Dictionaries(doc), d => Qpdf.Str(d, "/Subtype") == "/Image" && d.TryGetProperty("/Width", out var w) && w.GetInt32() == 600);
    }

    [Trait("Req", "F7")]
    [Fact(Timeout = 180_000)] // E-F7-03
    public async Task E_F7_03_without_signature_images_a_message_is_shown_and_nothing_breaks()
    {
        var (app, files, _) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        await app.CommandAsync("insertSignature", new { index = 0 });
        await Edit.WaitPromptAsync(app, "noSignatures");
        Assert.False(app.Process.HasExited);
        Assert.False((await app.GetStateAsync()).GetProperty("tabs")[0].GetProperty("dirty").GetBoolean());
    }

    [Trait("Req", "F10")]
    [Fact(Timeout = 180_000)] // E-F10-01: keys land under the test root only
    public async Task E_F10_01_registration_writes_only_under_the_test_registry_root()
    {
        var root = @"Software\VersoPDF.Tests\" + Guid.NewGuid().ToString("N");
        bool real;
        using (var realKey = Registry.CurrentUser.OpenSubKey(@"Software\Classes\VersoPDF.Document")) real = realKey != null;
        try
        {
            using var files2 = new TempFiles();
            await using var host = await AppHost.LaunchAsync([files2.Pdf("a.pdf")], extraArgs: [$"--registry-root={root}"]);
            await host.WaitForTabAsync("Ready");
            await host.CommandAsync("registerAssociations");
            var sw = Stopwatch.StartNew();
            string? cmd = null;
            while (cmd == null && sw.Elapsed < TimeSpan.FromSeconds(15))
            {
                using var k = Registry.CurrentUser.OpenSubKey(root + @"\Software\Classes\VersoPDF.Document\shell\open\command");
                cmd = k?.GetValue(null) as string;
                if (cmd == null) await Task.Delay(200, TestContext.Current.CancellationToken);
            }
            Assert.NotNull(cmd);
            Assert.EndsWith("\"%1\"", cmd);
            using var classes = Registry.CurrentUser.OpenSubKey(@"Software\Classes\VersoPDF.Document");
            Assert.Equal(real, classes != null);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, false);   // this test's own key only; other tests' roots stay
            try
            {
                bool empty;
                using (var parent = Registry.CurrentUser.OpenSubKey(@"Software\VersoPDF.Tests"))
                    empty = parent is not null && parent.SubKeyCount == 0 && parent.ValueCount == 0;
                if (empty) Registry.CurrentUser.DeleteSubKey(@"Software\VersoPDF.Tests", false);   // an empty parent only
            }
            catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or IOException) { }
        }
    }
}

public class Step5GuardTests
{
    [Trait("Req", "F6")]
    [Fact(Timeout = 180_000)] // flattening tab A onto the file open in tab B is refused and B's file stays as it was
    public async Task Flatten_onto_a_file_open_in_another_tab_is_refused()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf");
        var b = files.Pdf("b.pdf");
        await using var app = await AppHost.LaunchAsync([a]);
        Assert.True(app.StartClient(b).WaitForExit(10_000));
        await app.WaitForTabAsync("Ready", 2);
        await app.CommandAsync("activateTab", new { index = 0 });
        var before = Qpdf.Sha(b);
        await app.AnswerNextPromptAsync(b);
        await app.CommandAsync("flatten");
        await app.WaitForStateAsync(s => new[] { "error", "flattenError", "saveError" }.Any(k => Edit.HasPrompt(s, k)), "refusal message");
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        Assert.Equal(before, Qpdf.Sha(b));
        Assert.Equal(2, (await app.GetStateAsync()).GetProperty("tabs").GetArrayLength());
    }

    [Trait("Req", "F10")]
    [Fact(Timeout = 180_000)] // a registry root outside SoftwareVersoPDF.Tests is refused: nothing is written (harmless sentinel root, never the real Classes)
    public async Task Registry_root_outside_the_test_area_is_refused()
    {
        var root = @"Software\VersoPDFRootCheck_" + Guid.NewGuid().ToString("N");
        try
        {
            using var files = new TempFiles();
            await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")], extraArgs: [$"--registry-root={root}"]);
            await app.WaitForTabAsync("Ready");
            await app.CommandAsync("registerAssociations");
            await Task.Delay(2500, TestContext.Current.CancellationToken); // no observable refusal is exposed
            Assert.Null(Microsoft.Win32.Registry.CurrentUser.OpenSubKey(root));
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(root, false);
        }
    }
}

public class PackageZipTests
{
    [Trait("Req", "S4")]
    [Fact(Timeout = 180_000)] // E-S4-03 (zip half): the shipped zip has what it needs and never the test-mode assembly
    public void E_S4_03_zip_contains_the_application_and_no_test_mode_assembly()
    {
        var csproj = File.ReadAllText(Path.Combine(Paths.Root, "src", "VersoPdf", "VersoPdf.csproj"));
        var version = System.Text.RegularExpressions.Regex.Match(csproj, "<Version>([^<]+)</Version>").Groups[1].Value;
        var zip = Path.Combine(Paths.Root, "artifacts", $"VersoPDF-{version}.zip");
        if (!File.Exists(zip)) Assert.Skip($"{zip} missing: run build.ps1 package first");
        using var z = System.IO.Compression.ZipFile.OpenRead(zip);
        Assert.All(z.Entries, e => Assert.DoesNotContain('\\', e.FullName)); // zip entries use "/" only
        var names = z.Entries.Select(e => e.FullName).ToList();
        foreach (var need in new[] { "VersoPDF.exe", "web/manifest.json", "bridge/bridge.js", "qpdf/qpdf.exe" }) Assert.Contains(need, names);
        Assert.DoesNotContain(names, n => n.Contains("VersoPDF.TestMode", StringComparison.OrdinalIgnoreCase));
        foreach (var deps in z.Entries.Where(e => e.Name.EndsWith("deps.json", StringComparison.OrdinalIgnoreCase)))
            Assert.DoesNotContain("TestMode", new StreamReader(deps.Open()).ReadToEnd(), StringComparison.OrdinalIgnoreCase);
    }
}
