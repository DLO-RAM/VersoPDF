using VersoPdf.Documents;
using VersoPdf.Facts;
using VersoPdf.Flatten;
using VersoPdf.Testing;
using Xunit;

namespace VersoPdf.IntegrationTests;

// F21, saved rotation with the real qpdf.
public sealed class RotatePagesIntegrationTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "versopdf-int-rotate-" + Guid.NewGuid().ToString("N"));

    public RotatePagesIntegrationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException) { }
    }

    static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(Repo.Root, "tests", "fixtures", name));

    PageWriter Writer() => new(new QpdfRunner(PdfFacts.QpdfExe, QpdfRunner.DefaultTimeout, QpdfRunner.DefaultMemoryLimit), _dir);

    async Task<PdfFacts> TurnAsync(byte[] source, int[] pages, int[] turned, int quarterTurns)
    {
        var result = await Writer().Rotate(source, pages, turned, quarterTurns, TestContext.Current.CancellationToken);
        Assert.Equal(PagesStatus.Ok, result.Status);
        Assert.Empty(Directory.GetDirectories(_dir));
        return PdfFacts.Of(result.Bytes!);
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-11: added to the rotation each page has (page 2 is at 90), fields, labels and layers kept
    public async Task I_F21_11_the_chosen_pages_are_turned_and_nothing_else_changes()
    {
        var source = Fixture("pages-plain.pdf");
        var before = PdfFacts.Of(source);
        var after = await TurnAsync(source, [1, 2, 3, 4, 5], [2, 4], 1);
        Assert.Equal([0, 180, 0, 90, 0], after.Rotate);
        Assert.Equal(before.PageTexts.Select(t => t.Contains("MARKER-P3", StringComparison.Ordinal)), after.PageTexts.Select(t => t.Contains("MARKER-P3", StringComparison.Ordinal)));
        Assert.Equal(before.Fields.Select(f => (f.Name, f.Value, f.Page)), after.Fields.Select(f => (f.Name, f.Value, f.Page)));
        Assert.Equal(before.Labels, after.Labels);
        Assert.Equal(before.CatalogKeys.Order(StringComparer.Ordinal), after.CatalogKeys.Order(StringComparer.Ordinal));
        Assert.Equal(before.Id0, after.Id0);
        Assert.Equal(0, after.CheckExitCode);
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-12: a changed order, and one copy of a page turned without the other
    public async Task I_F21_12_positions_are_those_of_the_new_order_and_copies_turn_alone()
    {
        var after = await TurnAsync(Fixture("pages-plain.pdf"), [5, 1, 2, 4, 4], [3, 5], 3);
        Assert.Equal([0, 0, 0, 0, 270], after.Rotate); // page 2: 90 + 270
        Assert.False(after.BytesContain("MARKER-P3"));
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-13
    public async Task I_F21_13_annotations_stay_on_their_pages()
    {
        var source = Fixture("annotated.pdf");
        var before = PdfFacts.Of(source);
        Assert.NotEmpty(before.Annotations);
        var after = await TurnAsync(source, [.. Enumerable.Range(1, before.Pages)], [1], 1);
        Assert.Equal(90, after.Rotate[0]);
        Assert.Equal(before.Annotations, after.Annotations);
    }
}
