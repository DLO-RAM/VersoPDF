using VersoPdf.Documents;
using VersoPdf.Facts;
using VersoPdf.Flatten;
using VersoPdf.Testing;
using Xunit;

namespace VersoPdf.IntegrationTests;

// F25 with the real qpdf.
public sealed class CombineIntegrationTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "versopdf-int-combine-" + Guid.NewGuid().ToString("N"));
    readonly string _tempRoot;

    public CombineIntegrationTests()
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

    static string FixturePath(string name) => Path.Combine(Repo.Root, "tests", "fixtures", name);
    static byte[] Fixture(string name) => File.ReadAllBytes(FixturePath(name));

    Task<PagesResult> CombineAsync(params byte[][] files) =>
        new PageWriter(new QpdfRunner(PdfFacts.QpdfExe, QpdfRunner.DefaultTimeout, QpdfRunner.DefaultMemoryLimit), _tempRoot).Combine(files, TestContext.Current.CancellationToken);

    byte[] Encrypted(string fixture, string user, string owner)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".pdf");
        Assert.Equal(0, PdfFacts.Run(PdfFacts.QpdfExe, "--encrypt", user, owner, "256", "--", FixturePath(fixture), path).Code);
        return File.ReadAllBytes(path);
    }

    [Trait("Req", "F25")]
    [Fact] // I-F25-01: every page of every file in order, the first file's catalogue, the fields and annotations of all
    public async Task I_F25_01_files_follow_each_other_with_their_fields_and_annotations()
    {
        var (plain, annotated, other) = (PdfFacts.Of(FixturePath("pages-plain.pdf")), PdfFacts.Of(FixturePath("annotated.pdf")), PdfFacts.Of(FixturePath("pages-other.pdf")));
        var result = await CombineAsync(Fixture("pages-plain.pdf"), Fixture("annotated.pdf"), Fixture("pages-other.pdf"));
        Assert.Equal(PagesStatus.Ok, result.Status);
        var after = PdfFacts.Of(result.Bytes!);
        Assert.Equal(plain.Pages + annotated.Pages + other.Pages, after.Pages);
        Assert.Equal([.. plain.PageTexts, .. annotated.PageTexts, .. other.PageTexts], after.PageTexts);
        Assert.Equal([.. plain.Rotate, .. annotated.Rotate, .. other.Rotate], after.Rotate);
        foreach (var field in plain.Fields) Assert.Contains(after.Fields, f => f.Name == field.Name && f.Value == field.Value && f.Page == field.Page);
        Assert.Equal(plain.Fields.Count + other.Fields.Count + annotated.Fields.Count, after.Fields.Count);
        var shift = plain.Pages;
        Assert.NotEmpty(annotated.Annotations);
        foreach (var a in annotated.Annotations)
            Assert.Contains(after.Annotations, b => b.Page == a.Page + shift && b.Subtype == a.Subtype && b.Contents == a.Contents && b.HasAppearance == a.HasAppearance);
        Assert.Superset(plain.CatalogKeys.ToHashSet(), after.CatalogKeys.ToHashSet());
        Assert.Equal(0, after.CheckExitCode);
        Assert.Empty(Directory.GetDirectories(_tempRoot));
    }

    [Trait("Req", "F25")]
    [Fact] // I-F25-02: the same form twice: two sets of fields, each with its value, none shared
    public async Task I_F25_02_two_copies_of_a_form_keep_separate_fields()
    {
        var one = PdfFacts.Of(FixturePath("pages-plain.pdf"));
        var result = await CombineAsync(Fixture("pages-plain.pdf"), Fixture("pages-plain.pdf"));
        Assert.Equal(PagesStatus.Ok, result.Status);
        var after = PdfFacts.Of(result.Bytes!);
        Assert.Equal(2 * one.Fields.Count, after.Fields.Count);
        Assert.Equal(after.Fields.Count, after.Fields.Select(f => f.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(2, after.Fields.Count(f => f.Value == "Alice"));
    }

    [Trait("Req", "F25")]
    [Fact] // I-F25-03: the refused file is named by its place; nothing is produced
    public async Task I_F25_03_a_file_that_needs_a_password_is_refused_and_restrictions_are_not_a_password()
    {
        var refused = await CombineAsync(Fixture("three-pages.pdf"), Fixture("simple-text.pdf"), Encrypted("pages-other.pdf", "secret", "owner"));
        Assert.Equal((PagesStatus.PasswordProtected, 2), (refused.Status, refused.File));
        Assert.Null(refused.Bytes);
        Assert.Equal(0, (await CombineAsync(Encrypted("pages-other.pdf", "secret", "owner"), Fixture("three-pages.pdf"))).File);
        var restricted = await CombineAsync(Fixture("three-pages.pdf"), Encrypted("pages-other.pdf", "", "owner"));
        Assert.Equal(PagesStatus.Ok, restricted.Status);
        Assert.Empty(Directory.GetDirectories(_tempRoot));
    }

    [Trait("Req", "F25")]
    [Fact] // I-F25-04: a file that is not a PDF inside is refused, never left out
    public async Task I_F25_04_a_damaged_file_is_refused()
    {
        var result = await CombineAsync(Fixture("three-pages.pdf"), Fixture("malformed-garbage.pdf"));
        Assert.NotEqual(PagesStatus.Ok, result.Status);
        Assert.Equal(1, result.File);
        Assert.Null(result.Bytes);
    }
}
