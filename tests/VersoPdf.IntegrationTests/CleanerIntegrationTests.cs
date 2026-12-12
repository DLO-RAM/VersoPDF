using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using VersoPdf.Documents;
using VersoPdf.Flatten;
using Xunit;
using VersoPdf.Testing;

namespace VersoPdf.IntegrationTests;

// Raw-byte oracle of F14: counted on the bytes as saved, never on a qpdf-rewritten copy (a rewrite would hide orphan objects).
internal static partial class RawPdf
{
    public static int Images(byte[] b) => ImageRegex().Count(Encoding.Latin1.GetString(b));
    public static int Stamps(byte[] b) => StampRegex().Count(Encoding.Latin1.GetString(b));
    public static int Revisions(byte[] b) => Regex.Count(Encoding.Latin1.GetString(b), "startxref");

    [GeneratedRegex(@"/Subtype\s*/Image\b")]
    private static partial Regex ImageRegex();

    [GeneratedRegex(@"/Subtype\s*/Stamp\b")]
    private static partial Regex StampRegex();
}

// Hand-built PDF: objects are written in order and the classic xref is computed; AppendRevision adds an incremental update.
internal sealed class PdfBuilder
{
    readonly StringBuilder _text = new();
    readonly List<int> _offsets = [];
    int _lastXref;
    public int Objects => _offsets.Count;

    public PdfBuilder(string header = "%PDF-1.4\n")
    {
        _text.Append(header);
    }

    public PdfBuilder Add(string body)
    {
        _offsets.Add(_text.Length);
        _text.Append(Objects).Append(" 0 obj\n").Append(body).Append("\nendobj\n");
        return this;
    }

    public static string Stream(string dictionary, string data) => $"<< {dictionary} /Length {data.Length} >>\nstream\n{data}\nendstream";

    public byte[] Finish()
    {
        _lastXref = _text.Length;
        _text.Append("xref\n0 ").Append(Objects + 1).Append("\n0000000000 65535 f \n");
        foreach (var o in _offsets) _text.Append(o.ToString("D10")).Append(" 00000 n \n");
        _text.Append("trailer\n<< /Size ").Append(Objects + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(_lastXref).Append("\n%%EOF\n");
        return Encoding.Latin1.GetBytes(_text.ToString());
    }

    // Replaces objects (1-based numbers) by new bodies in a new revision.
    public byte[] AppendRevision(byte[] previous, params (int Number, string Body)[] replaced)
    {
        var sb = new StringBuilder(Encoding.Latin1.GetString(previous));
        var offsets = new List<(int Number, int Offset)>();
        foreach (var (number, body) in replaced)
        {
            offsets.Add((number, sb.Length));
            sb.Append(number).Append(" 0 obj\n").Append(body).Append("\nendobj\n");
        }
        var xref = sb.Length;
        sb.Append("xref\n");
        foreach (var (number, offset) in offsets) sb.Append(number).Append(" 1\n").Append(offset.ToString("D10")).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(Objects + 1).Append(" /Root 1 0 R /Prev ").Append(_lastXref).Append(" >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    const string Font = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";
    public const string PageWithAnnots = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> /Annots [6 0 R] >>";
    public const string PageWithoutAnnots = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>";

    // Objects: 1 catalog, 2 pages, 3 page (stamp 6), 4 content, 5 font, 6 stamp annotation, 7 its appearance, 8 the image, 9 the soft mask.
    public static PdfBuilder WithStamp()
    {
        return new PdfBuilder()
            .Add("<< /Type /Catalog /Pages 2 0 R >>")
            .Add("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(PageWithAnnots)
            .Add(Stream("", "BT /F1 24 Tf 72 700 Td (Cleaner fixture) Tj ET"))
            .Add(Font)
            .Add("<< /Type /Annot /Subtype /Stamp /F 4 /Rect [72 500 172 540] /AP << /N 7 0 R >> >>")
            .Add(Stream("/Type /XObject /Subtype /Form /BBox [0 0 100 40] /Resources << /XObject << /Im 8 0 R >> >>", "q 100 0 0 40 0 0 cm /Im Do Q"))
            .Add(Stream("/Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceGray /BitsPerComponent 8 /SMask 9 0 R", "abcd"))
            .Add(Stream("/Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceGray /BitsPerComponent 8", "wxyz"));
    }
}

// I-CL-01..04 and I-PERF-03 with the real qpdf (published copy, run by DocumentCleaner through QpdfRunner). Requirement: F14.
// Contract: new DocumentCleaner(QpdfRunner, tempRoot).CleanAsync(bytes, expectedPages, ct) -> CleanResult(Outcome, Bytes, Reason)
// with enum CleanOutcome { Cleaned, KeptIncremental, NotCleaned }.
public sealed class CleanerIntegrationTests : IDisposable
{
    static readonly string Root = Repo.Root;
    static readonly string Qpdf = Path.Combine(Root, "artifacts", "app", "qpdf", "qpdf.exe");
    readonly string _dir = Path.Combine(Path.GetTempPath(), "versopdf-clean-" + Guid.NewGuid().ToString("N"));

    public CleanerIntegrationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    DocumentCleaner NewCleaner() => new(new QpdfRunner(Qpdf, TimeSpan.FromSeconds(30), 1L << 30), Path.Combine(_dir, "tmp"));

    Task<CleanResult> Clean(byte[] bytes, int pages = 1) => NewCleaner().CleanAsync(bytes, pages, TestContext.Current.CancellationToken);

    static (int Code, string Output) Tool(params string[] args)
    {
        Assert.True(File.Exists(Qpdf), Qpdf + " missing (build.ps1 publish)");
        var psi = new ProcessStartInfo(Qpdf) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        _ = p.StandardError.ReadToEndAsync();
        Assert.True(p.WaitForExit(60_000));
        return (p.ExitCode, o.Result);
    }

    string Save(string name, byte[] bytes)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllBytes(p, bytes);
        return p;
    }

    [Trait("Req", "F14")]
    [Fact] // I-CL-01: a deleted annotation whose image stays as an orphan object in an old revision
    public async Task I_CL_01_orphan_image_of_a_deleted_annotation_disappears()
    {
        var builder = PdfBuilder.WithStamp();
        var original = builder.Finish();
        var saved = builder.AppendRevision(original, (3, PdfBuilder.PageWithoutAnnots));
        Assert.Equal((2, 2, 1), (RawPdf.Images(saved), RawPdf.Revisions(saved), RawPdf.Stamps(saved)));
        var r = await Clean(saved);
        Assert.Equal(CleanOutcome.Cleaned, r.Outcome);
        Assert.Equal(0, RawPdf.Images(r.Bytes));
        Assert.Equal(1, RawPdf.Revisions(r.Bytes));
        Assert.Equal(0, RawPdf.Stamps(r.Bytes));
        var path = Save("cleaned.pdf", r.Bytes);
        Assert.Equal(0, Tool("--check", path).Code);
        Assert.Equal("1", Tool("--show-npages", path).Output.Trim());
    }

    [Trait("Req", "F14")]
    [Fact] // I-CL-02: a live annotation is kept with its image
    public async Task I_CL_02_a_live_image_annotation_is_kept()
    {
        var builder = PdfBuilder.WithStamp();
        var original = builder.Finish();
        var saved = builder.AppendRevision(original, (4, PdfBuilder.Stream("", "BT /F1 24 Tf 72 700 Td (Changed) Tj ET")));
        var r = await Clean(saved);
        Assert.Equal(CleanOutcome.Cleaned, r.Outcome);
        Assert.Equal(1, RawPdf.Stamps(r.Bytes));
        Assert.Equal(RawPdf.Images(original), RawPdf.Images(r.Bytes));
        Assert.Equal(1, RawPdf.Revisions(r.Bytes));
        Assert.Equal(0, Tool("--check", Save("live.pdf", r.Bytes)).Code);
    }

    [Trait("Req", "F14")]
    [Fact] // I-CL-03: a signed or encrypted file keeps its incremental bytes (documented exception)
    public async Task I_CL_03_signed_and_encrypted_files_are_kept_byte_for_byte()
    {
        var signed = File.ReadAllBytes(Path.Combine(Root, "tests", "fixtures", "signed-fake.pdf"));
        var r = await Clean(signed);
        Assert.Equal(CleanOutcome.KeptIncremental, r.Outcome);
        Assert.Equal(signed, r.Bytes);

        var restricted = P("restricted.pdf");
        Assert.Equal(0, Tool("--encrypt", "", "owner", "256", "--modify=none", "--", Path.Combine(Root, "tests", "fixtures", "annotated.pdf"), restricted).Code);
        var encrypted = File.ReadAllBytes(restricted);
        var r2 = await Clean(encrypted);
        Assert.Equal(CleanOutcome.KeptIncremental, r2.Outcome);
        Assert.Equal(encrypted, r2.Bytes);
    }

    string P(string name) => Path.Combine(_dir, name);

    [Trait("Req", "F14")]
    [Fact] // I-CL-04: a file qpdf can only read with warnings (exit 3) is not rewritten: the input comes back
    public async Task I_CL_04_a_file_repaired_with_warnings_is_not_cleaned()
    {
        var builder = PdfBuilder.WithStamp();
        var good = builder.Finish();
        var shifted = Encoding.Latin1.GetBytes("%PDF-1.4\n%shifted by one line\n" + Encoding.Latin1.GetString(good)[9..]);
        Assert.Equal(3, Tool("--check", Save("shifted.pdf", shifted)).Code); // oracle: qpdf itself reports warnings
        var r = await Clean(shifted);
        Assert.Equal(CleanOutcome.NotCleaned, r.Outcome);
        Assert.Equal(shifted, r.Bytes);
        Assert.False(string.IsNullOrEmpty(r.Reason));
    }

    [Trait("Req", "F14")]
    [Fact] // the number of pages must match what the tab reported, otherwise the rewrite is refused
    public async Task A_page_count_that_differs_is_not_cleaned()
    {
        var good = PdfBuilder.WithStamp().Finish();
        var r = await Clean(good, pages: 2);
        Assert.Equal(CleanOutcome.NotCleaned, r.Outcome);
        Assert.Equal(good, r.Bytes);
    }

    [Trait("Req", "F14")]
    [Fact] // the private working folder is removed whatever the outcome
    public async Task The_working_folder_is_removed_after_cleaning()
    {
        await Clean(PdfBuilder.WithStamp().Finish());
        var tmp = Path.Combine(_dir, "tmp");
        Assert.True(!Directory.Exists(tmp) || Directory.GetFileSystemEntries(tmp).Length == 0);
    }

    [Trait("Req", "F14")]
    [Fact] // I-PERF-03: 100 MiB referenced image, whole cleaning (write, qpdf, page count, read) under 3 s; the duration is logged
    public async Task I_PERF_03_cleaning_a_100_mebibyte_file_takes_under_three_seconds()
    {
        var big = P("big.pdf");
        const int side = 10_240;
        await using (var f = File.Create(big))
        {
            var pre = new StringBuilder("%PDF-1.4\n");
            var offsets = new List<long>();
            void Obj(string body)
            {
                offsets.Add(pre.Length);
                pre.Append(offsets.Count).Append(" 0 obj\n").Append(body).Append("\nendobj\n");
            }
            Obj("<< /Type /Catalog /Pages 2 0 R >>");
            Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
            Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /XObject << /Im 5 0 R >> >> >>");
            Obj(PdfBuilder.Stream("", "q 612 0 0 792 0 0 cm /Im Do Q"));
            var head = Encoding.Latin1.GetBytes(pre.ToString());
            await f.WriteAsync(head, TestContext.Current.CancellationToken);
            var imageStart = head.Length;
            var dict = Encoding.Latin1.GetBytes($"5 0 obj\n<< /Type /XObject /Subtype /Image /Width {side} /Height {side} /ColorSpace /DeviceGray /BitsPerComponent 8 /Length {(long)side * side} >>\nstream\n");
            await f.WriteAsync(dict, TestContext.Current.CancellationToken);
            var row = new byte[side];
            for (var y = 0; y < side; y++) await f.WriteAsync(row, TestContext.Current.CancellationToken);
            var tail = new StringBuilder("\nendstream\nendobj\n");
            var xrefAt = imageStart + dict.Length + (long)side * side + tail.Length;
            tail.Append("xref\n0 6\n0000000000 65535 f \n");
            foreach (var o in offsets) tail.Append(o.ToString("D10")).Append(" 00000 n \n");
            tail.Append((imageStart).ToString("D10")).Append(" 00000 n \n");
            tail.Append("trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n").Append(xrefAt).Append("\n%%EOF\n");
            await f.WriteAsync(Encoding.Latin1.GetBytes(tail.ToString()), TestContext.Current.CancellationToken);
        }
        Assert.Equal(0, Tool("--check", big).Code);
        var bytes = await File.ReadAllBytesAsync(big, TestContext.Current.CancellationToken);
        Assert.True(bytes.Length >= 100 * 1024 * 1024);
        var sw = Stopwatch.StartNew();
        var r = await Clean(bytes);
        sw.Stop();
        TestContext.Current.SendDiagnosticMessage($"I-PERF-03: cleaning {bytes.Length / (1024 * 1024)} MiB took {sw.ElapsedMilliseconds} ms ({r.Outcome})");
        Assert.Equal(CleanOutcome.Cleaned, r.Outcome);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"cleaning took {sw.ElapsedMilliseconds} ms");
    }
}
