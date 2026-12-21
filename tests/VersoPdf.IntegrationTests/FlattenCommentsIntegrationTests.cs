using System.Text;
using VersoPdf.Facts;
using VersoPdf.Flatten;
using Xunit;

namespace VersoPdf.IntegrationTests;

// F6, F14: a flattened copy does not hide the comments of the document.
public sealed class FlattenCommentsIntegrationTests : IDisposable
{
    const string Comment = "INTERNAL COMMENT";
    readonly string _dir = Path.Combine(Path.GetTempPath(), "versopdf-int-comments-" + Guid.NewGuid().ToString("N"));

    public FlattenCommentsIntegrationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException) { }
    }

    // A highlight with a comment and its popup; a sticky note without appearance and its popup. sharedAnnots: /Annots in an object of its own.
    // tagged: the structure of the document refers to the highlight, as Word and Acrobat write it; foreign: an entry of the catalogue does.
    public static byte[] Pdf(bool sharedAnnots, bool note, bool tagged = false, bool foreign = false)
    {
        var annots = note ? "[5 0 R 6 0 R 8 0 R 9 0 R]" : "[5 0 R 6 0 R]";
        string[] objects =
        [
            $"<< /Type /Catalog /Pages 2 0 R {(tagged ? "/MarkInfo << /Marked true >> /StructTreeRoot 10 0 R" : "")} {(foreign ? "/RamReview [5 0 R]" : "")} >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Resources << >> /Annots {(sharedAnnots ? "4 0 R" : annots)} >>",
            sharedAnnots ? annots : "null",
            $"<< /Type /Annot /Subtype /Highlight /Rect [50 50 150 70] /QuadPoints [50 70 150 70 50 50 150 50] /C [1 1 0] /Contents ({Comment}) /RC (<p>{Comment}</p>) /Subj ({Comment}) /T (Anna Keller) /Popup 6 0 R /AP << /N 7 0 R >> /F 4 >>",
            "<< /Type /Annot /Subtype /Popup /Rect [200 50 280 100] /Parent 5 0 R /Open false >>",
            "<< /Type /XObject /Subtype /Form /BBox [50 50 150 70] /Length 26 >>\nstream\n1 1 0 rg 50 50 100 20 re f\n\nendstream",
            "<< /Type /Annot /Subtype /Text /Rect [10 10 30 30] /Contents (STICKY NOTE) /Popup 9 0 R >>",
            "<< /Type /Annot /Subtype /Popup /Rect [200 150 280 200] /Parent 8 0 R >>",
            "<< /Type /StructTreeRoot /K 11 0 R >>",
            "<< /Type /StructElem /S /Annot /P 10 0 R /Pg 3 0 R /K << /Type /OBJR /Obj 5 0 R /Pg 3 0 R >> >>",
        ];
        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(System.Globalization.CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append(System.Globalization.CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) pdf.Append(System.Globalization.CultureInfo.InvariantCulture, $"{o:D10} 00000 n \n");
        pdf.Append(System.Globalization.CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(pdf.ToString());
    }

    async Task<(FlattenStatus Status, byte[]? Bytes, List<string> Said)> FlattenAsync(byte[] pdf, bool answer = true)
    {
        var said = new List<string>();
        var (status, bytes, _) = await new FlattenService(PdfFacts.QpdfExe, _dir).RunAsync(pdf, text =>
        {
            said.Add(text);
            return answer;
        }, TestContext.Current.CancellationToken);
        return (status, bytes, said);
    }

    [Trait("Req", "F6")]
    [Trait("Req", "F14")]
    [Theory] // I-F6-01: nothing of the comment is in the file; the highlight is part of the page; it is said first
    [InlineData(false)]
    [InlineData(true)]
    public async Task I_F6_01_the_comments_are_not_left_hidden_in_the_flattened_copy(bool sharedAnnots)
    {
        Assert.True(PdfFacts.Of(Pdf(sharedAnnots, note: false)).BytesContain(Comment));
        var (status, bytes, said) = await FlattenAsync(Pdf(sharedAnnots, note: false));
        Assert.Equal(FlattenStatus.Done, status);
        var after = PdfFacts.Of(bytes!);
        Assert.False(after.BytesContain(Comment));
        Assert.Empty(after.Annotations);
        Assert.Equal(0, after.CheckExitCode);
        Assert.Contains("1 0 rg 50 50 100 20 re", Encoding.Latin1.GetString(bytes!) + Qdf(bytes!), StringComparison.Ordinal);
        Assert.Contains("(1 ", Assert.Single(said), StringComparison.Ordinal);
    }

    [Trait("Req", "F6")]
    [Trait("Req", "F14")]
    [Theory] // I-F6-04: whatever else refers to the annotation, neither the comment nor its author stays in the file
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task I_F6_04_nothing_else_keeps_a_comment_in_the_flattened_copy(bool tagged, bool foreign)
    {
        var (status, bytes, _) = await FlattenAsync(Pdf(false, note: false, tagged, foreign));
        Assert.Equal(FlattenStatus.Done, status);
        var after = PdfFacts.Of(bytes!);
        Assert.False(after.BytesContain(Comment));
        Assert.False(after.BytesContain("Anna Keller"));
        Assert.Empty(after.Annotations);
        Assert.Equal(0, after.CheckExitCode);
        if (tagged) Assert.Contains("/StructTreeRoot", after.CatalogKeys);
    }

    [Trait("Req", "F6")]
    [Fact] // I-F6-02: a note that stays editable (said, as before) keeps its popup and its text
    public async Task I_F6_02_a_note_that_stays_keeps_its_popup()
    {
        var (status, bytes, said) = await FlattenAsync(Pdf(false, note: true));
        Assert.Equal(FlattenStatus.Done, status);
        var after = PdfFacts.Of(bytes!);
        Assert.False(after.BytesContain(Comment));
        Assert.Equal(["Text", "Popup"], after.Annotations.Select(a => a.Subtype));
        Assert.True(after.BytesContain("STICKY NOTE"));
        Assert.Contains("Text", Assert.Single(said), StringComparison.Ordinal);
    }

    [Trait("Req", "F6")]
    [Fact] // I-F6-03
    public async Task I_F6_03_without_a_yes_nothing_is_made()
    {
        var (status, bytes, _) = await FlattenAsync(Pdf(false, note: false), answer: false);
        Assert.Equal(FlattenStatus.Cancelled, status);
        Assert.Null(bytes);
    }

    string Qdf(byte[] bytes)
    {
        var (from, to) = (Path.Combine(_dir, "from.pdf"), Path.Combine(_dir, "to.pdf"));
        File.WriteAllBytes(from, bytes);
        Assert.Equal(0, PdfFacts.Run(PdfFacts.QpdfExe, "--qdf", "--object-streams=disable", from, to).Code);
        return File.ReadAllText(to, Encoding.Latin1);
    }
}
