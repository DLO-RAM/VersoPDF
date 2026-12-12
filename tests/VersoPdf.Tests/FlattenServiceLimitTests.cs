using System.Text;
using VersoPdf.Flatten;
using Xunit;

namespace VersoPdf.Tests;

// U-F6-02, U-F6-03: FlattenService (F6) with a scripted qpdf: the password check without an answer, and the size of the output.
public sealed class FlattenServiceLimitTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    static byte[] Pdf => Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n");

    // qpdf answers by its first argument: --requires-password as scripted, no annotation in --json, the flattened file of the given
    // size written to the output argument, --check passes.
    sealed class ScriptedQpdf(QpdfOutcome passwordOutcome, int passwordExit, int outputBytes) : IQpdfRunner
    {
        public List<string> Runs { get; } = [];

        public Task<QpdfResult> RunAsync(IReadOnlyList<string> args, string workingDirectory, CancellationToken cancellation, int stdoutLimit = QpdfRunner.MaxOutputBytes)
        {
            Runs.Add(args[0]);
            switch (args[0])
            {
                case "--requires-password":
                    return Task.FromResult(new QpdfResult(passwordOutcome, passwordExit, "", "", false));
                case "--json=2":
                    var json = Encoding.UTF8.GetBytes("{\"version\":2,\"pages\":[],\"qpdf\":[{\"jsonversion\":2},{}]}");
                    return Task.FromResult(new QpdfResult(QpdfOutcome.Success, 0, "", "", false) { StdoutBytes = json });
                case "--flatten-annotations=all":
                    var flat = new byte[outputBytes];
                    Pdf.CopyTo(flat, 0);
                    File.WriteAllBytes(args[^1], flat);
                    return Task.FromResult(new QpdfResult(QpdfOutcome.Success, 0, "", "", false));
                default:
                    return Task.FromResult(new QpdfResult(QpdfOutcome.Success, 0, "", "", false));
            }
        }
    }

    [Trait("Req", "F6")]
    [Theory] // U-F6-02: only an exit code of qpdf itself answers the password check; anything else fails at once, without a question
    [InlineData(QpdfOutcome.Timeout, 1)]
    [InlineData(QpdfOutcome.Timeout, 2)]
    [InlineData(QpdfOutcome.MemoryLimit, 3)]
    [InlineData(QpdfOutcome.Crashed, unchecked((int)0xC0000005))]
    [InlineData(QpdfOutcome.NotFound, -1)]
    [InlineData(QpdfOutcome.Failed, 1)]
    public async Task U_F6_02_a_password_check_without_an_answer_fails_before_any_other_qpdf_run_or_question(QpdfOutcome outcome, int exitCode)
    {
        var qpdf = new ScriptedQpdf(outcome, exitCode, 1000);
        var asked = new List<string>();
        var (status, bytes, _) = await new FlattenService(qpdf, _dir.File("tmp")).RunAsync(Pdf, notice =>
        {
            asked.Add(notice);
            return true;
        }, TestContext.Current.CancellationToken);
        Assert.Equal(FlattenStatus.Failed, status);
        Assert.Null(bytes);
        Assert.Empty(asked);
        Assert.Equal(["--requires-password"], qpdf.Runs);
    }

    [Trait("Req", "F6")]
    [Fact] // U-F6-03: a flattened file larger than a document that can be opened is never read nor returned
    public async Task U_F6_03_a_flattened_output_over_the_size_limit_fails_without_being_read()
    {
        var ct = TestContext.Current.CancellationToken;
        var (fits, fitBytes, _) = await new FlattenService(new ScriptedQpdf(QpdfOutcome.Failed, 2, 1000), _dir.File("tmp"), maxOutputBytes: 1000)
            .RunAsync(Pdf, _ => true, ct);
        Assert.Equal(FlattenStatus.Done, fits);                                    // control: the scripted run succeeds at the limit
        Assert.Equal(1000, fitBytes?.Length);

        var qpdf = new ScriptedQpdf(QpdfOutcome.Failed, 2, 1001);
        var (status, bytes, detail) = await new FlattenService(qpdf, _dir.File("tmp"), maxOutputBytes: 1000).RunAsync(Pdf, _ => true, ct);
        Assert.Equal(FlattenStatus.Failed, status);
        Assert.Null(bytes);
        Assert.Contains("too large", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("--check", qpdf.Runs);
        Assert.Empty(Directory.GetDirectories(_dir.File("tmp")));                 // the private folder is removed
    }
}
