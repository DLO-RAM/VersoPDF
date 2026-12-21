using System.Globalization;
using System.Text;
using VersoPdf.Documents;
using VersoPdf.Facts;
using VersoPdf.Flatten;
using VersoPdf.Ocr;
using VersoPdf.Testing;
using Xunit;

namespace VersoPdf.IntegrationTests;

// F27 with the real qpdf, the text recognition of Windows (skipped where it has no English) and mutool as judge: the words of the scan are found
// where they are printed, and not one pixel of the page changes.
public sealed class OcrIntegrationTests : IDisposable
{
    static readonly string[] s_letter = ["The annual report of the fund", "was sent to the clients in March", "Page 12 of the Quarterly review", "Geneva and Luxembourg"];
    readonly string _dir = Path.Combine(Path.GetTempPath(), "versopdf-int-ocr-" + Guid.NewGuid().ToString("N"));

    public OcrIntegrationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException) { }
    }

    OcrWriter Writer() => new(new QpdfRunner(PdfFacts.QpdfExe, QpdfRunner.DefaultTimeout, QpdfRunner.DefaultMemoryLimit), Path.Combine(_dir, "tmp"));

    string Save(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    static string English()
    {
        var english = WindowsOcr.Languages().FirstOrDefault(l => l.StartsWith("en", StringComparison.Ordinal));
        Assert.SkipWhen(english is null, "Windows has no English text recognition on this PC");
        return english!;
    }

    static async Task<OcrPicture> ReadAsync(string pdf, int page)
    {
        var (w, h, grey) = Scans.Picture(pdf, page, 300);
        return new OcrPicture(page, w, h, await new OcrReader([English()], WindowsOcr.ReadAsync).ReadAsync(grey, w, h, TestContext.Current.CancellationToken));
    }

    static void SameWords(string expected, string actual, int page, double tolerance)
    {
        var found = Scans.Words(actual, page);
        var printed = Scans.Words(expected, page);
        Assert.NotEmpty(printed);
        foreach (var word in printed)
        {
            var there = found.Where(f => f.Text == word.Text).Select(f => (Word: f, Distance: Math.Max(double.Hypot(f.X - word.X, f.Y - word.Y), double.Hypot(f.EndX - word.EndX, f.EndY - word.EndY)))).OrderBy(f => f.Distance).FirstOrDefault();
            Assert.True(there.Word is not null, $"\"{word.Text}\" not found in: {string.Join(" ", found.Select(f => f.Text))}");
            Assert.True(there.Distance <= tolerance, $"\"{word.Text}\" expected {word}, found {there.Word}");
        }
    }

    static void SamePixels(string expected, string actual, int page)
    {
        var (w, h, before) = Scans.Picture(expected, page, 100);
        var (w2, h2, after) = Scans.Picture(actual, page, 100);
        Assert.Equal((w, h), (w2, h2));
        Assert.True(before.AsSpan().SequenceEqual(after), $"page {page} looks different");
    }

    [Trait("Req", "F27")]
    [Theory] // I-F27-01: whatever the page's rotation, its visible box, the lean of the sheet and the way it lay on the glass
    [InlineData(0, 0, 0, 0)]
    [InlineData(90, 0, 0, 0)]
    [InlineData(180, 0, 0, 40)]
    [InlineData(270, 0, 0, 40)]
    [InlineData(0, 0, 4, 40)]
    [InlineData(90, 0, -3, 0)]
    [InlineData(0, 1, 0, 40)]
    [InlineData(0, 2, 2, 0)]
    [InlineData(270, 3, 0, 40)]
    public async Task I_F27_01_the_words_are_where_they_are_printed_and_the_page_looks_the_same(int rotate, int turns, double tilt, double left)
    {
        English();
        var (scan, digital) = Scans.Make(_dir, new ScanPage(s_letter) { Rotate = rotate, Turns = turns, Tilt = tilt, Left = left, Bottom = left / 2 });
        var (source, judge) = (Save("scan.pdf", scan), Save("digital.pdf", digital));
        Assert.Empty(Scans.Words(source, 1));
        var picture = await ReadAsync(source, 1);
        Assert.Equal((4 - turns) % 4, picture.Reading.Turns);
        var result = await Writer().WriteAsync(scan, [picture], 1, TestContext.Current.CancellationToken);
        Assert.Null(result.Detail);
        Assert.Equal([1], result.Written);
        Assert.False(result.Repaired);
        var written = Save("out.pdf", result.Bytes!);
        SameWords(judge, written, 1, 4);
        SamePixels(source, written, 1);
        Assert.Equal(0, PdfFacts.Of(result.Bytes!).CheckExitCode);
        Assert.Empty(Directory.GetDirectories(Path.Combine(_dir, "tmp")));
    }

    [Trait("Req", "F27")]
    [Theory] // I-F27-06: pages without a word of any language: they hold nothing that tells which way is up, and stay as they lie
    [InlineData("12 345.67", "8 901.23", "4 567.89", "1 006.60", "9 986.18", "6 889.96")]
    [InlineData("2024 2025 2026", "1 250 1 310 1 405", "18.4 19.1 20.6", "96.1 88.9 61.8", "Total 4 969 5 188")]
    [InlineData("CH0012032048 4.21 1 250", "US0378331005 3.98 980", "FR0000120271 2.75 1 609", "DE0007164600 2.66 1 890")]
    public async Task I_F27_06_a_page_of_figures_is_not_turned(params string[] lines)
    {
        English();
        var (scan, digital) = Scans.Make(_dir, new ScanPage(lines));
        var (source, judge) = (Save("scan.pdf", scan), Save("digital.pdf", digital));
        var picture = await ReadAsync(source, 1);
        Assert.Equal(0, picture.Reading.Turns);
        var result = await Writer().WriteAsync(scan, [picture], 1, TestContext.Current.CancellationToken);
        Assert.Null(result.Detail);
        var found = string.Concat(Scans.Words(Save("out.pdf", result.Bytes!), 1).Select(w => w.Text));
        var printed = string.Concat(Scans.Words(judge, 1).Select(w => w.Text));
        Assert.Equal(printed.Where(char.IsDigit), found.Where(char.IsDigit));
    }

    [Trait("Req", "F27")]
    [Theory] // I-F27-07: a table without a small word, on its side or upside down: the engine gives a direction and stray letters for it as it lies
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task I_F27_07_a_table_on_its_side_is_turned(int turns)
    {
        English();
        string[] lines = ["Issuer Coupon Maturity Nominal", "Nestle 4.21 2031 1 250 000", "Roche 3.98 2029 980 000", "Novartis 2.75 2034 1 609 000", "Zurich 5.10 2028 450 000", "Total Nominal 4 289 000", "Currency CHF Rating BBB"];
        var (scan, _) = Scans.Make(_dir, new ScanPage(lines) { Turns = turns });
        var picture = await ReadAsync(Save("scan.pdf", scan), 1);
        Assert.Equal((4 - turns) % 4, picture.Reading.Turns);
        Assert.Contains(picture.Reading.Page!.Lines.SelectMany(l => l), w => w.Text == "Novartis");
    }

    static OcrPicture Words(int page, params string[] words) => new(page, 2480, 3508, new OcrReading(new OcrPage([[.. words.Select((w, i) => new OcrWord(w, 300 + 400 * i, 300, 300, 40))]], 0), 0, "en-US"));

    [Trait("Req", "F27")]
    [Fact] // I-F27-02: the other pages, and what the page had, are left as they were
    public async Task I_F27_02_only_the_pages_read_change()
    {
        var (scan, _) = Scans.Make(_dir, new ScanPage("First") { Text = true }, new ScanPage("Second"), new ScanPage("Third") { Text = true });
        var source = Save("scan.pdf", scan);
        var result = await Writer().WriteAsync(scan, [Words(2, "Zürich", "œuvre", "10 €", "Ελλάδα", "данные", "漢字")], 3, TestContext.Current.CancellationToken);
        Assert.Null(result.Detail);
        var written = Save("out.pdf", result.Bytes!);
        Assert.Equal(["Zürich", "œuvre", "10€", "Ελλάδα", "данные", "漢字"], Scans.Words(written, 2).Select(w => w.Text)); // a space inside a word of the engine is not kept
        for (var page = 1; page <= 3; page++) SamePixels(source, written, page);
        Assert.Equal(["First"], Scans.Words(written, 1).Select(w => w.Text));
        Assert.Equal(["Third"], Scans.Words(written, 3).Select(w => w.Text));
        Assert.Equal(0, PdfFacts.Of(result.Bytes!).CheckExitCode);
    }

    // A document of one page, its attributes spread as real ones are.
    static byte[] Spread(string page, string parent) => new PdfBuilder()
        .Add("<< /Type /Catalog /Pages 2 0 R >>")
        .Add("<< /Type /Pages /Count 1 /Kids [3 0 R] " + parent + " >>")
        .Add("<< /Type /Page /Parent 2 0 R " + page + " >>")
        .Add(PdfBuilder.Stream("", "q 0.5 0 0 0.5 100 100 cm 1 0 0 rg"))   // left open, as some producers do
        .Add(PdfBuilder.Stream("", "0 0 300 300 re f BT /VersoOcr 60 Tf 300 900 Td (Own) Tj ET"))
        .Add("<< /Font 7 0 R >>")
        .Add("<< /VersoOcr 8 0 R >>")
        .Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")
        .Add("[0 0 595.2 841.92]")
        .Finish();

    [Trait("Req", "F27")]
    [Theory] // I-F27-03: inherited or shared resources, a font of the same name, several streams, an unbalanced graphics state, no content at all
    [InlineData("/MediaBox 9 0 R /Contents [4 0 R 5 0 R] /Resources 6 0 R", "", "Own")]
    [InlineData("/Contents [4 0 R 5 0 R]", "/MediaBox 9 0 R /Resources 6 0 R", "Own")]
    [InlineData("/Contents [4 0 R 5 0 R] /Resources << /Font 7 0 R >>", "/MediaBox [0 0 595.2 841.92]", "Own")]
    [InlineData("/MediaBox [0 0 595.2 841.92]", "", null)]
    public async Task I_F27_03_the_page_keeps_what_it_has(string page, string parent, string? own)
    {
        var scan = Spread(page, parent);
        var source = Save("scan.pdf", scan);
        var result = await Writer().WriteAsync(scan, [Words(1, "Hello", "world")], 1, TestContext.Current.CancellationToken);
        Assert.Null(result.Detail);
        var written = Save("out.pdf", result.Bytes!);
        SamePixels(source, written, 1);
        var words = Scans.Words(written, 1);
        Assert.Equal(own is null ? ["Hello", "world"] : [.. new[] { "Hello", "world", own }], words.Select(w => w.Text));
        Assert.Equal(300 * 72.0 / 300, words[0].X, 0.5); // where the picture had it
        Assert.Equal(340 * 72.0 / 300, words[0].Y, 0.5);
        Assert.Equal(0, PdfFacts.Of(result.Bytes!).CheckExitCode);
    }

    [Trait("Req", "F27")]
    [Fact] // I-F27-04: a picture that is not the shape of the page is not that page: nothing is written
    public async Task I_F27_04_a_page_that_cannot_be_placed_is_left_out()
    {
        var (scan, _) = Scans.Make(_dir, new ScanPage("One"), new ScanPage("Two") { Turns = 1 });
        var none = await Writer().WriteAsync(scan, [Words(2, "Hello")], 2, TestContext.Current.CancellationToken);
        Assert.Null(none.Bytes);
        Assert.NotNull(none.Detail);
        var one = await Writer().WriteAsync(scan, [Words(1, "Hello"), Words(2, "Hello")], 2, TestContext.Current.CancellationToken);
        Assert.Equal([1], one.Written);
        Assert.Null((await Writer().WriteAsync(scan, [Words(1, "Hello")], 5, TestContext.Current.CancellationToken)).Bytes); // not the document that was shown
        Assert.Null((await Writer().WriteAsync(Encoding.Latin1.GetBytes("not a pdf"), [Words(1, "Hello")], 1, TestContext.Current.CancellationToken)).Bytes);
        Assert.Empty(Directory.GetDirectories(Path.Combine(_dir, "tmp")));
    }

    [Trait("Req", "F27")]
    [Fact] // I-F27-05: the engine itself: its errors are exceptions, its limits are known
    public async Task I_F27_05_the_engine_of_windows_answers_or_throws()
    {
        var english = English();
        Assert.InRange(WindowsOcr.MaxSide(), 2000, 100_000);
        var blank = new byte[200 * 100];
        Array.Fill(blank, (byte)255);
        Assert.Empty((await WindowsOcr.ReadAsync(blank, 200, 100, english, TestContext.Current.CancellationToken)).Lines);
        await Assert.ThrowsAsync<ArgumentException>(() => WindowsOcr.ReadAsync(blank, 200, 101, english, TestContext.Current.CancellationToken));
        await Assert.ThrowsAnyAsync<Exception>(() => WindowsOcr.ReadAsync(blank, 200, 100, "xx-XX", TestContext.Current.CancellationToken));
        Assert.All(WindowsOcr.Languages(), l => Assert.NotEqual("", CultureInfo.GetCultureInfo(l).Name));
    }
}
