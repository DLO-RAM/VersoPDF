using System.Globalization;
using System.Text;
using VersoPdf.Bridge;
using VersoPdf.Documents;
using VersoPdf.Facts;
using VersoPdf.Flatten;
using Xunit;
using VersoPdf.Testing;

namespace VersoPdf.IntegrationTests;

// F21 insertion guards with the real qpdf (I-F21-09, I-F21-10): what may not be inserted is refused and nothing is written.
public sealed class PageInsertGuardIntegrationTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "versopdf-int-insert-" + Guid.NewGuid().ToString("N"));
    readonly string _tempRoot;

    public PageInsertGuardIntegrationTests()
    {
        _tempRoot = Path.Combine(_dir, "tmp");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException) { }
    }

    static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(Repo.Root, "tests", "fixtures", name));

    PageWriter Writer() => new(new QpdfRunner(PdfFacts.QpdfExe, QpdfRunner.DefaultTimeout, QpdfRunner.DefaultMemoryLimit), _tempRoot);

    void NoTemporaryFolderLeft() => Assert.Empty(Directory.GetDirectories(_tempRoot));

    // A one-page PDF whose free text annotation names its subtype through an indirect object (5 0 obj /FreeText), with a valid xref.
    static byte[] IndirectSubtypePdf()
    {
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << >> /Annots [4 0 R] >>",
            "<< /Type /Annot /Subtype 5 0 R /Rect [10 10 100 50] /Contents (indirect note) /DA (/Helv 12 Tf 0 g) >>",
            "/FreeText",
        ];
        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(sb.Length);
            sb.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = sb.Length;
        sb.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append(CultureInfo.InvariantCulture, $"{o:D10} 00000 n \n");
        sb.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-09: qpdf prints an indirect /Subtype as a reference; the file still has a markup annotation and is not inserted
    public async Task I_F21_09_a_file_whose_markup_annotation_has_an_indirect_subtype_is_refused_as_annotated()
    {
        var other = IndirectSubtypePdf();
        var path = Path.Combine(_dir, "indirect.pdf");
        File.WriteAllBytes(path, other);
        var json = PdfFacts.Run(PdfFacts.QpdfExe, "--json=2", "--json-key=qpdf", "--json-stream-data=none", path);
        Assert.Equal(0, json.Code);
        Assert.Contains("\"/Subtype\": \"5 0 R\"", json.Out, StringComparison.Ordinal);   // the shape this test is about

        var result = await Writer().Insert(Fixture("three-pages.pdf"), [1, 2, 3], other, 3, TestContext.Current.CancellationToken);
        Assert.Equal(PagesStatus.Annotated, result.Status);
        Assert.True(result.Bytes is null || result.Bytes.Length == 0);
        NoTemporaryFolderLeft();
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-10: the page accepts at most BridgeValidator.MaxPages pages (loaded); a larger result is refused, never written
    public async Task I_F21_10_an_insert_whose_result_exceeds_MaxPages_is_refused_as_TooLarge()
    {
        int[] pages = [.. Enumerable.Range(0, BridgeValidator.MaxPages).Select(i => i % 3 + 1)];   // a valid order of the 3-page base
        var other = Fixture("pages-other.pdf");                                                     // 2 pages: 100,002 in all
        var result = await Writer().Insert(Fixture("three-pages.pdf"), pages, other, BridgeValidator.MaxPages, TestContext.Current.CancellationToken);
        Assert.Equal(PagesStatus.TooLarge, result.Status);
        Assert.True(result.Bytes is null || result.Bytes.Length == 0);
        NoTemporaryFolderLeft();
    }
}
