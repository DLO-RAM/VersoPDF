using System.Diagnostics;
using VersoPdf.Flatten;
using Xunit;
using VersoPdf.Testing;

namespace VersoPdf.IntegrationTests;

// F6 with the real qpdf (published copy) and mutool. Fixture: tests/fixtures/annotated.pdf (FreeText + Stamp with
// appearances, Square without). Requirement: F6.
public sealed class FlattenIntegrationTests : IDisposable
{
    static readonly string Root = Repo.Root;
    static readonly string Qpdf = Path.Combine(Root, "artifacts", "app", "qpdf", "qpdf.exe");
    static readonly string Mutool = Repo.MutoolExe;
    static readonly string Annotated = Path.Combine(Root, "tests", "fixtures", "annotated.pdf");
    readonly string _dir = Path.Combine(Path.GetTempPath(), "versopdf-int-" + Guid.NewGuid().ToString("N"));

    public FlattenIntegrationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException) { }
    }

    static string Tool(string exe, params string[] args)
    {
        Assert.True(File.Exists(exe), exe + " missing (build.ps1 restore/publish)");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        Assert.True(p.WaitForExit(60_000));
        return $"{p.ExitCode}\n{o.Result}";
    }

    static int Code(string r) => int.Parse(r[..r.IndexOf('\n', StringComparison.Ordinal)], System.Globalization.CultureInfo.InvariantCulture);

    string P(string n) => Path.Combine(_dir, n);

    Task<QpdfResult> Flatten(string input, string output) =>
        new QpdfRunner(Qpdf, TimeSpan.FromSeconds(30), 1L << 30).RunAsync(["--flatten-annotations=all", "--generate-appearances", input, output], _dir, TestContext.Current.CancellationToken);

    static VerifierResult Annots(string pdf) =>
        FlattenVerifier.Analyze(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Tool(Qpdf, "--json=2", "--json-key=pages", "--json-key=qpdf", "--json-stream-data=none", pdf).Split('\n', 2)[1])));

    // 72 dpi grey page as (width, pixels)
    (int W, byte[] Px) Render(string pdf)
    {
        var png = P(Path.GetFileNameWithoutExtension(pdf) + ".pgm");
        Assert.Equal(0, Code(Tool(Mutool, "draw", "-r", "72", "-c", "gray", "-o", png, pdf)));
        var b = File.ReadAllBytes(png);
        var tokens = System.Text.Encoding.ASCII.GetString(b, 0, 20).Split(['\n', ' '], 5);
        var w = int.Parse(tokens[1], System.Globalization.CultureInfo.InvariantCulture);
        return (w, b[^(w * int.Parse(tokens[2], System.Globalization.CultureInfo.InvariantCulture))..]);
    }

    [Trait("Req", "F6")]
    [Fact] // I-FL-01..03 on a hand-built equivalent of pdf.js output
    public async Task I_FL_01_flatten_removes_annotations_that_have_an_appearance_and_keeps_the_page_identical()
    {
        var before = Annots(Annotated);
        Assert.Equal("Square", Assert.Single(before.Items).Subtype);              // pre-check: only the Square cannot be flattened
        var r = await Flatten(Annotated, P("flat.pdf"));
        Assert.True(r.Outcome is QpdfOutcome.Success or QpdfOutcome.SuccessWithWarnings, r.Outcome + r.Stderr);
        Assert.Equal(0, Code(Tool(Qpdf, "--check", P("flat.pdf"))));
        Assert.Equal("Square", Assert.Single(Annots(P("flat.pdf")).Items).Subtype); // post-check: nothing else remains
        Assert.Contains("FLATTENED TEXT", Tool(Mutool, "draw", "-F", "txt", "-o", "-", P("flat.pdf")));
        var (w, a) = Render(Annotated);
        var (_, b) = Render(P("flat.pdf"));
        Assert.Equal(a.Length, b.Length);
        Assert.All(a.Zip(b), p => Assert.InRange(Math.Abs(p.First - p.Second), 0, 2));
        var dark = Enumerable.Range(252, 40).Sum(y => Enumerable.Range(72, 100).Count(x => b[y * w + x] < 64)); // stamp area (rect 72,500,172,540)
        Assert.True(dark >= 3600, $"stamp area not painted: {dark}/4000");
    }

    [Trait("Req", "F6")]
    [Fact] // I-FL-11: the source is never modified
    public async Task I_FL_11_source_is_byte_identical_after_flattening()
    {
        var copy = P("src.pdf");
        File.Copy(Annotated, copy);
        var before = File.ReadAllBytes(copy);
        await Flatten(copy, P("out.pdf"));
        Assert.Equal(before, File.ReadAllBytes(copy));
    }

    [Trait("Req", "F6")]
    [Fact] // I-FL-12: open password -> refused; owner password only -> flattened and still encrypted
    public async Task I_FL_12_password_protected_and_restricted_files()
    {
        Assert.Equal(0, Code(Tool(Qpdf, "--encrypt", "user", "owner", "256", "--", Annotated, P("user.pdf"))));
        Assert.Equal(PasswordState.PasswordProtected, QpdfRunner.InterpretRequiresPassword(Code(Tool(Qpdf, "--requires-password", P("user.pdf")))));
        Assert.Equal(QpdfOutcome.Failed, (await Flatten(P("user.pdf"), P("nope.pdf"))).Outcome);
        Assert.False(File.Exists(P("nope.pdf")));

        Assert.Equal(0, Code(Tool(Qpdf, "--encrypt", "", "owner", "256", "--modify=none", "--", Annotated, P("owner.pdf"))));
        Assert.Equal(PasswordState.RestrictionsOnly, QpdfRunner.InterpretRequiresPassword(Code(Tool(Qpdf, "--requires-password", P("owner.pdf")))));
        var r = await Flatten(P("owner.pdf"), P("owner-flat.pdf"));
        Assert.True(r.Outcome is QpdfOutcome.Success or QpdfOutcome.SuccessWithWarnings, r.Stderr);
        Assert.Contains("R = 6", Tool(Qpdf, "--show-encryption", P("owner-flat.pdf")));
        Assert.Equal("Square", Assert.Single(Annots(P("owner-flat.pdf")).Items).Subtype);
    }

    [Trait("Req", "F6")]
    [Fact] // I-FL-13
    public async Task I_FL_13_malformed_input_is_a_handled_outcome_not_an_exception()
    {
        var r = await Flatten(Path.Combine(Root, "tests", "fixtures", "malformed-garbage.pdf"), P("bad-out.pdf"));
        Assert.True(r.Outcome is QpdfOutcome.Failed or QpdfOutcome.SuccessWithWarnings);
    }
}
