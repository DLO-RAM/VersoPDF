using System.Text;
using VersoPdf.Documents;
using VersoPdf.Flatten;
using Xunit;

namespace VersoPdf.Tests;

// U-F14-04: DocumentCleaner (F14) with VersoPdf.TestHelper as a scripted qpdf (FakeQpdf.cs): the size of the rewritten file.
public sealed class CleanerLimitTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    static readonly string Helper = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "VersoPdf.TestHelper",
        "bin", new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name, "net11.0", "VersoPdf.TestHelper.exe"));

    // One page; the directive line scripts the fake qpdf (page count, size of the rewritten file).
    static byte[] Pdf(string directives) => Encoding.ASCII.GetBytes(
        "%PDF-1.4\n%fake-qpdf " + directives + "\n1 0 obj\n<< /Type /Catalog >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n");

    DocumentCleaner Cleaner() =>
        new(new QpdfRunner(Helper, QpdfRunner.DefaultTimeout, QpdfRunner.DefaultMemoryLimit), _dir.File("tmp"));

    [Trait("Req", "F14")]
    [Fact] // U-F14-04: a rewritten file larger than a document that can be opened is never read; the save keeps the input bytes
    public async Task U_F14_04_a_rewritten_output_over_the_size_limit_is_not_read_and_the_save_keeps_the_input()
    {
        Assert.True(File.Exists(Helper), Helper);
        var ct = TestContext.Current.CancellationToken;

        var small = Pdf("pages=1");
        var control = await Cleaner().CleanAsync(small, 1, ct);
        Assert.Equal(CleanOutcome.Cleaned, control.Outcome);                      // control: the scripted rewrite is accepted
        Assert.Equal(small, control.Bytes);

        var input = Pdf($"pages=1 output-bytes={DocumentRegistry.MaxDocumentBytes + 1}");
        var result = await Cleaner().CleanAsync(input, 1, ct);
        Assert.Equal(CleanOutcome.NotCleaned, result.Outcome);
        Assert.Equal(input, result.Bytes);
        Assert.False(string.IsNullOrEmpty(result.Reason));
        Assert.Empty(Directory.GetDirectories(_dir.File("tmp")));                 // the private folder is removed
    }

    [Trait("Req", "F14")]
    [Fact] // U-F14-05: a rewrite above the size limit is a qpdf limit like time or memory: the tab stops cleaning (F14)
    public async Task U_F14_05_a_rewritten_output_over_the_size_limit_makes_the_tab_stop_cleaning()
    {
        Assert.True(File.Exists(Helper), Helper);
        var ct = TestContext.Current.CancellationToken;

        var control = await Cleaner().CleanAsync(Pdf("pages=1"), 1, ct);
        Assert.False(control.GaveUp);                                             // control: an accepted rewrite keeps cleaning

        var result = await Cleaner().CleanAsync(Pdf($"pages=1 output-bytes={DocumentRegistry.MaxDocumentBytes + 1}"), 1, ct);
        Assert.Equal(CleanOutcome.NotCleaned, result.Outcome);
        Assert.True(result.GaveUp, "a rewrite over the size limit would run again on every save: " + result.Reason);
    }
}
