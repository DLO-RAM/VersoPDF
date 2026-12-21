using System.Globalization;
using System.Text;
using System.Text.Json;
using VersoPdf.Documents;
using VersoPdf.Facts;
using VersoPdf.Flatten;
using VersoPdf.Testing;
using Xunit;

namespace VersoPdf.IntegrationTests;

// F28 with the real qpdf. The document of Secrets.cs has one secret in each place where a PDF can keep something of its first page. The judge must
// find every one of them in the original, and none in the copy; mutool says what the pages look like.
public sealed class RedactionIntegrationTests : IDisposable
{
    const string Label = "KEPT-SENSITIVITY";
    readonly string _dir = Path.Combine(Path.GetTempPath(), "versopdf-int-redact-" + Guid.NewGuid().ToString("N"));

    public RedactionIntegrationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException) { }
    }

    RedactionWriter Writer() => new(new QpdfRunner(PdfFacts.QpdfExe, QpdfRunner.DefaultTimeout, QpdfRunner.DefaultMemoryLimit), Path.Combine(_dir, "tmp"));

    static IReadOnlyList<string> Found(byte[] pdf, params string[] words) => Secrets.Found(PdfFacts.QpdfExe, pdf, words);

    // A page as mutool shows it, in colour, row by row. Spot colours off (-M 0): it draws every colour of a page another way as soon as one is listed, unused.
    (int Width, int Height, byte[] Rgb) Picture(byte[] pdf, int page, int dpi)
    {
        string source = Path.Combine(_dir, "source.pdf"), picture = Path.Combine(_dir, "page.ppm");
        File.WriteAllBytes(source, pdf);
        var (code, _, error) = PdfFacts.Run(PdfFacts.MutoolExe, "draw", "-q", "-M", "0", "-F", "ppm", "-c", "rgb", "-r", dpi.ToString(CultureInfo.InvariantCulture), "-o", picture, source, page.ToString(CultureInfo.InvariantCulture));
        Assert.True(code == 0, error);
        var bytes = File.ReadAllBytes(picture);
        var at = 0;
        string Next()
        {
            while (bytes[at] <= ' ') at++;
            var start = at;
            while (bytes[at] > ' ') at++;
            return Encoding.ASCII.GetString(bytes, start, at - start);
        }
        Assert.Equal("P6", Next());
        int w = int.Parse(Next(), CultureInfo.InvariantCulture), h = int.Parse(Next(), CultureInfo.InvariantCulture);
        Next();
        return (w, h, bytes[(at + 1)..(at + 1 + w * h * 3)]);
    }

    // The page as the application gives it: its picture, with a black area in its upper half.
    PagePicture Redacted(byte[] pdf, int page, int dpi = 100)
    {
        var (w, h, rgb) = Picture(pdf, page, dpi);
        for (var y = h / 10; y < h / 2; y++) rgb.AsSpan((y * w + w / 10) * 3, w / 2 * 3).Clear();
        return PagePicture.FromPixels(page, w, h, dpi / 72.0, 3, rgb);
    }

    async Task<byte[]> Redact(byte[] source, params int[] pages)
    {
        var result = await Writer().WriteAsync(source, [.. pages.Select(p => Redacted(source, p))], PdfFacts.Of(source).Pages, TestContext.Current.CancellationToken);
        Assert.True(result.Bytes is not null, result.Detail);
        Assert.Empty(Directory.GetDirectories(Path.Combine(_dir, "tmp")));
        return result.Bytes!;
    }

    JsonElement Json(byte[] pdf)
    {
        var path = Path.Combine(_dir, "json.pdf");
        File.WriteAllBytes(path, pdf);
        return JsonDocument.Parse(PdfFacts.Run(PdfFacts.QpdfExe, "--json=2", path).Out).RootElement;
    }

    static JsonElement Object(JsonElement json, string reference)
    {
        var o = json.GetProperty("qpdf")[1].GetProperty("obj:" + reference);
        return o.TryGetProperty("stream", out var stream) ? stream.GetProperty("dict") : o.GetProperty("value");
    }

    static string[] Keys(JsonElement dict) => [.. dict.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)];

    [Trait("Req", "F28")]
    [Fact] // I-F28-01: without this, the next test would prove nothing
    public void I_F28_01_the_judge_finds_every_secret_of_the_original() =>
        Assert.Equal(Secrets.All, Found(Secrets.Make(), Secrets.All));

    [Trait("Req", "F28")]
    [Fact] // I-F28-02
    public async Task I_F28_02_nothing_of_the_page_is_left_anywhere_in_the_file()
    {
        var copy = await Redact(Secrets.Make(), 1);
        Assert.Empty(Found(copy, "SECRET"));
        Assert.Equal(0, PdfFacts.Of(copy).CheckExitCode);
    }

    [Trait("Req", "F28")]
    [Fact] // I-F28-15: as most programs write it: objects inside compressed streams, some of them of the redacted page
    public async Task I_F28_15_nothing_is_left_in_a_document_with_compressed_objects_either()
    {
        string plain = Path.Combine(_dir, "plain.pdf"), packed = Path.Combine(_dir, "packed.pdf");
        File.WriteAllBytes(plain, Secrets.Make());
        Assert.Equal(0, PdfFacts.Run(PdfFacts.QpdfExe, "--object-streams=generate", "--preserve-unreferenced", plain, packed).Code);
        var source = File.ReadAllBytes(packed);
        Assert.DoesNotContain("SECRET-FIELD", Encoding.Latin1.GetString(source), StringComparison.Ordinal);
        Assert.Equal(Secrets.All, Found(source, Secrets.All));
        Assert.Empty(Found(await Redact(source, 1), "SECRET"));
    }

    [Trait("Req", "F28")]
    [Fact] // I-F28-03
    public async Task I_F28_03_the_other_pages_look_the_same_and_keep_their_text()
    {
        var source = Secrets.Make();
        var copy = await Redact(source, 1);
        PdfFacts before = PdfFacts.Of(source), after = PdfFacts.Of(copy);
        Assert.Equal(4, after.Pages);
        for (var page = 2; page <= 4; page++)
        {
            Assert.Equal(before.PageTexts[page - 1], after.PageTexts[page - 1]);
            var (w, h, expected) = Picture(source, page, 100);
            var (w2, h2, actual) = Picture(copy, page, 100);
            Assert.Equal((w, h), (w2, h2));
            Assert.True(expected.AsSpan().SequenceEqual(actual), $"page {page} looks different");
        }
        string[] kept = ["KEPT-LOGO", "KEPT-NESTEDIMAGE", "KEPT-PLAINIMAGE", "KEPT-NAMEDIMAGE", "KEPT-PAGE2", "KEPT-PAGE3", "KEPT-PAGE4", "KEPT-VALUE", "KEPT-COMMENT", "KEPT-AUTHOR", "KEPT-URI", "KEPT-SHOWN", "KEPT-HIDDENTEXT", "KEPT-LAYER", "KEPT-HIDDENLAYER", Label];
        Assert.Equal(kept, Found(copy, kept));
        Assert.DoesNotContain("KEPT-HIDDENTEXT", after.PageTexts[2]); // the hidden layer is still hidden
    }

    [Trait("Req", "F28")]
    [Fact] // I-F28-04: the page is written anew, not emptied
    public async Task I_F28_04_the_redacted_page_is_its_picture_and_nothing_else()
    {
        var source = Secrets.Make();
        var picture = Redacted(source, 1);
        var (w, h, expected) = Picture(source, 1, 100);
        for (var y = h / 10; y < h / 2; y++) expected.AsSpan((y * w + w / 10) * 3, w / 2 * 3).Clear();
        var copy = (await Writer().WriteAsync(source, [picture], 4, TestContext.Current.CancellationToken)).Bytes!;
        Assert.Equal((w, h), (Picture(copy, 1, 100).Width, Picture(copy, 1, 100).Height));
        Assert.True(expected.AsSpan().SequenceEqual(Picture(copy, 1, 100).Rgb), "the page is not the picture given");
        Assert.Equal("", PdfFacts.Of(copy).PageTexts[0].Trim());

        var json = Json(copy);
        var page = Object(json, json.GetProperty("pages")[0].GetProperty("object").GetString()!);
        Assert.Equal(["/Contents", "/MediaBox", "/Parent", "/Resources", "/Type"], Keys(page));
        Assert.Equal(["/XObject"], Keys(page.GetProperty("/Resources")));
        var image = Assert.Single(page.GetProperty("/Resources").GetProperty("/XObject").EnumerateObject());
        Assert.Equal(["/BitsPerComponent", "/ColorSpace", "/DecodeParms", "/Filter", "/Height", "/Length", "/Subtype", "/Type", "/Width"], Keys(Object(json, image.Value.GetString()!)));
        Assert.Equal(["/Filter", "/Length"], Keys(Object(json, page.GetProperty("/Contents").GetString()!)));
        var trailer = json.GetProperty("qpdf")[1].GetProperty("trailer").GetProperty("value");
        Assert.Equal(["/ID", "/Info", "/Root", "/Size"], Keys(trailer));
        Assert.Equal(["/AcroForm", "/OCProperties", "/Pages", "/Type"], Keys(Object(json, trailer.GetProperty("/Root").GetString()!)));
    }

    [Trait("Req", "F28")]
    [Fact] // I-F28-05
    public async Task I_F28_05_links_comments_and_fields_of_the_other_pages_still_work()
    {
        var after = PdfFacts.Of(await Redact(Secrets.Make(), 1));
        Assert.DoesNotContain(after.Annotations, a => a.Page == 1);
        Assert.Equal([1, 4, 2, null, null], after.Annotations.Where(a => a is { Page: 3, Subtype: "Link" }).Select(a => a.Dest).ToArray());
        Assert.Contains(after.Annotations, a => a is { Page: 3, Contents: "KEPT-COMMENT" });
        Assert.DoesNotContain(after.Annotations, a => a.Subtype == "FileAttachment");
        var field = Assert.Single(after.Fields);
        Assert.Equal(("client", "KEPT-VALUE", 3), (field.Name, field.Value, field.Page));
    }

    [Trait("Req", "F28")]
    [Theory] // I-F28-06
    [InlineData("/Rotate 90", 800, 600)]
    [InlineData("/Rotate 180", 600, 800)]
    [InlineData("/Rotate -90", 800, 600)]
    [InlineData("/CropBox [100 50 400 650]", 300, 600)]
    [InlineData("/CropBox [100 50 400 650] /Rotate 270", 600, 300)]
    [InlineData("/UserUnit 2", 1200, 1600)]
    public async Task I_F28_06_the_page_keeps_its_size_and_direction_as_shown(string box, int width, int height)
    {
        await SameSizeAsync(OnePage(box), 1, width, height); // every page a picture
        await SameSizeAsync(OnePage(box, another: true), 2, width, height);
    }

    async Task SameSizeAsync(byte[] source, int pages, int width, int height)
    {
        var (w, h, expected) = Picture(source, 1, 72);
        Assert.Equal((width, height), (w, h));
        var copy = (await Writer().WriteAsync(source, [PagePicture.FromPixels(1, w, h, 1, 3, expected)], pages, TestContext.Current.CancellationToken)).Bytes!;
        var (w2, h2, actual) = Picture(copy, 1, 72);
        Assert.Equal((w, h), (w2, h2));
        Assert.True(expected.AsSpan().SequenceEqual(actual), "the page looks different");
        Assert.Empty(Found(copy, "SECRET"));
    }

    static byte[] OnePage(string more, bool another = false)
    {
        var pdf = new PdfSource();
        int root = pdf.Reserve(), pages = pdf.Reserve(), page = pdf.Reserve();
        var font = pdf.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        pdf.Set(root, $"<< /Type /Catalog /Pages {pages} 0 R >>");
        var other = another ? $"{pdf.Add($"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 600 800] /Resources << >> /Contents {pdf.Stream("", "0 0 9 9 re f")} 0 R >>")} 0 R" : "";
        pdf.Set(pages, $"<< /Type /Pages /Kids [{page} 0 R {other}] /Count {(another ? 2 : 1)} >>");
        pdf.Set(page, $"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 600 800] {more} /Resources << /Font << /F1 {font} 0 R >> >>"
            + $" /Contents {pdf.Stream("", "BT /F1 30 Tf 150 500 Td (SECRET) Tj ET 1 0 0 rg 150 100 60 30 re f")} 0 R >>");
        return pdf.Write(root);
    }

    [Trait("Req", "F28")]
    [Fact] // I-F28-07: a sheet cut in two by its visible box is one content: the half left alone would keep the other one
    public async Task I_F28_07_a_page_that_shares_the_content_of_a_redacted_one_becomes_a_picture_too()
    {
        var source = Secrets.Make(sharedContent: true);
        var plan = await Writer().PlanAsync(source, [1], 5, TestContext.Current.CancellationToken);
        Assert.True(plan.Pages is not null, plan.Detail);
        Assert.Equal([1, 5], plan.Pages!);
        var refused = await Writer().WriteAsync(source, [Redacted(source, 1)], 5, TestContext.Current.CancellationToken);
        Assert.Null(refused.Bytes);
        Assert.Empty(Found(await Redact(source, 1, 5), "SECRET"));
        Assert.Equal([2], (await Writer().PlanAsync(source, [2], 5, TestContext.Current.CancellationToken)).Pages!);
    }

    [Trait("Req", "F28")]
    [Fact] // I-F28-08: streams that draw nothing ("q", "Q") are often shared by every page
    public async Task I_F28_08_pages_that_share_only_empty_streams_are_left_alone()
    {
        var pdf = new PdfSource();
        int root = pdf.Reserve(), pages = pdf.Reserve(), p1 = pdf.Reserve(), p2 = pdf.Reserve(), q = pdf.Stream("", "q 1 0 0 1 0 0 cm\n"), end = pdf.Stream("", "Q\n");
        pdf.Set(root, $"<< /Type /Catalog /Pages {pages} 0 R >>");
        pdf.Set(pages, $"<< /Type /Pages /Kids [{p1} 0 R {p2} 0 R] /Count 2 /MediaBox [0 0 600 800] /Resources << >> >>");
        pdf.Set(p1, $"<< /Type /Page /Parent {pages} 0 R /Contents [{q} 0 R {pdf.Stream("", "0 0 10 10 re f\n")} 0 R {end} 0 R] >>");
        pdf.Set(p2, $"<< /Type /Page /Parent {pages} 0 R /Contents [{q} 0 R {pdf.Stream("", "0 0 20 20 re f\n")} 0 R {end} 0 R] >>");
        var plan = await Writer().PlanAsync(pdf.Write(root), [1], 2, TestContext.Current.CancellationToken);
        Assert.Equal([1], plan.Pages!);
    }

    [Trait("Req", "F28")]
    [Fact] // I-F28-09
    public async Task I_F28_09_with_every_page_as_a_picture_nothing_of_the_document_is_left_but_its_sensitivity_label()
    {
        var copy = await Redact(Secrets.Make(), 1, 2, 3, 4);
        Assert.Empty(Found(copy, "SECRET", "KEPT-PAGE", "KEPT-LOGO", "KEPT-VALUE", "KEPT-COMMENT", "KEPT-HIDDEN", "KEPT-LAYER", "KEPT-URI", "/Font", "/Annots", "/AcroForm", "/OCProperties"));
        Assert.Equal([Label], Found(copy, Label));
    }

    [Trait("Req", "F28")]
    [Fact] // I-F28-10: the page is no longer the one that was signed; what its signature looks like stays
    public async Task I_F28_10_a_signature_on_another_page_stays_as_a_picture_only()
    {
        var pdf = new PdfSource();
        int root = pdf.Reserve(), pages = pdf.Reserve(), p1 = pdf.Reserve(), p2 = pdf.Reserve(), seen = pdf.Reserve(), unseen = pdf.Reserve();
        var value = pdf.Add("<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /ByteRange [0 10 20 30] /Contents <00> /Name (SECRET-SIGNER) /Reason (SECRET-REASON) >>");
        pdf.Set(root, $"<< /Type /Catalog /Pages {pages} 0 R /AcroForm << /SigFlags 3 /Fields [{seen} 0 R {unseen} 0 R] >> /Perms << /DocMDP {value} 0 R >> >>");
        pdf.Set(pages, $"<< /Type /Pages /Kids [{p1} 0 R {p2} 0 R] /Count 2 /MediaBox [0 0 600 800] >>");
        pdf.Set(p1, $"<< /Type /Page /Parent {pages} 0 R /Resources << >> /Contents {pdf.Stream("", "0 0 10 10 re f")} 0 R >>");
        pdf.Set(p2, $"<< /Type /Page /Parent {pages} 0 R /Resources << >> /Contents {pdf.Stream("", "0 0 20 20 re f")} 0 R /Annots [{seen} 0 R {unseen} 0 R] >>");
        pdf.Set(seen, $"<< /Type /Annot /Subtype /Widget /FT /Sig /T (SECRET-FIELDNAME) /F 132 /V {value} 0 R /P {p2} 0 R /Rect [100 100 300 200] /AP << /N {pdf.Stream("/Type /XObject /Subtype /Form /BBox [0 0 200 100]", "1 0 0 rg 0 0 200 100 re f")} 0 R >> >>");
        pdf.Set(unseen, $"<< /Type /Annot /Subtype /Widget /FT /Sig /T (SECRET-UNSEEN) /F 132 /V {value} 0 R /P {p2} 0 R /Rect [0 0 0 0] >>");
        var source = pdf.Write(root);
        Assert.Equal(["SECRET-SIGNER", "/ByteRange"], Found(source, "SECRET-SIGNER", "/ByteRange"));
        var copy = await Redact(source, 1);
        Assert.Empty(Found(copy, "SECRET", "/ByteRange", "/AcroForm"));
        Assert.True(Picture(source, 2, 72).Rgb.AsSpan().SequenceEqual(Picture(copy, 2, 72).Rgb), "page 2 looks different");
        Assert.Single(PdfFacts.Of(copy).Annotations);
    }

    [Trait("Req", "F28")]
    [Fact] // I-F28-11
    public async Task I_F28_11_a_document_with_restrictions_keeps_them()
    {
        string plain = Path.Combine(_dir, "plain.pdf"), restricted = Path.Combine(_dir, "restricted.pdf");
        File.WriteAllBytes(plain, Secrets.Make());
        Assert.Equal(0, PdfFacts.Run(PdfFacts.QpdfExe, "--encrypt", "", "owner", "256", "--print=none", "--", plain, restricted).Code);
        var source = File.ReadAllBytes(restricted);
        Assert.Contains("SECRET-CONTENT", Found(source, Secrets.All));
        var copy = await Redact(source, 1);
        Assert.Empty(Found(copy, "SECRET"));
        Assert.Equal(PdfFacts.Of(source).Encryption, PdfFacts.Of(copy).Encryption);
        Assert.True(Picture(Secrets.Make(), 2, 72).Rgb.AsSpan().SequenceEqual(Picture(copy, 2, 72).Rgb), "page 2 looks different");
    }

    [Trait("Req", "F28")]
    [Fact] // I-F28-12: one page object at two places of the document is two pages to the reader
    public async Task I_F28_12_a_page_shown_twice_is_redacted_where_it_was_marked_and_its_twin_becomes_a_picture_too()
    {
        var pdf = new PdfSource();
        int root = pdf.Reserve(), pages = pdf.Reserve(), page = pdf.Reserve(), other = pdf.Reserve();
        var font = pdf.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        pdf.Set(root, $"<< /Type /Catalog /Pages {pages} 0 R >>");
        pdf.Set(pages, $"<< /Type /Pages /Kids [{page} 0 R {other} 0 R {page} 0 R] /Count 3 /MediaBox [0 0 600 800] /Resources << /Font << /F1 {font} 0 R >> >> >>");
        pdf.Set(page, $"<< /Type /Page /Parent {pages} 0 R /Contents {pdf.Stream("", "BT /F1 30 Tf 150 500 Td (SECRET) Tj ET")} 0 R >>");
        pdf.Set(other, $"<< /Type /Page /Parent {pages} 0 R /Contents {pdf.Stream("", "BT /F1 30 Tf 150 500 Td (KEPT-OTHER) Tj ET")} 0 R >>");
        var source = pdf.Write(root);
        Assert.Equal([1, 3], (await Writer().PlanAsync(source, [3], 3, TestContext.Current.CancellationToken)).Pages!);
        var copy = await Redact(source, 1, 3);
        Assert.Empty(Found(copy, "SECRET"));
        Assert.Contains("KEPT-OTHER", PdfFacts.Of(copy).PageTexts[1]);
    }

    [Trait("Req", "F28")]
    [Fact] // I-F28-13
    public async Task I_F28_13_a_picture_that_is_not_the_page_s_is_refused()
    {
        var source = Secrets.Make();
        async Task Refused(byte[] pdf, int pages, params PagePicture[] pictures)
        {
            var result = await Writer().WriteAsync(pdf, pictures, pages, TestContext.Current.CancellationToken);
            Assert.Null(result.Bytes);
            Assert.NotEmpty(result.Detail!);
            Assert.Empty(Directory.GetDirectories(Path.Combine(_dir, "tmp")));
        }
        await Refused(source, 4, PagePicture.FromPixels(1, 80, 60, 0.1, 1, new byte[80 * 60])); // the page stands, the picture lies
        await Refused(source, 4, PagePicture.FromPixels(5, 60, 80, 0.1, 1, new byte[60 * 80]));
        await Refused(source, 3, PagePicture.FromPixels(1, 60, 80, 0.1, 1, new byte[60 * 80]));
        await Refused(source, 4);
        await Refused("%PDF-1.7 nothing %%EOF"u8.ToArray(), 2, PagePicture.FromPixels(1, 60, 80, 0.1, 1, new byte[60 * 80]));
    }

    [Trait("Req", "F28")]
    [Fact] // I-F28-14
    public async Task I_F28_14_a_grey_picture_stays_grey_and_a_jpeg_is_kept_as_it_is()
    {
        var source = OnePage("");
        var grey = new byte[60 * 80];
        for (var i = 0; i < grey.Length; i++) grey[i] = (byte)(i * 7);
        var copy = (await Writer().WriteAsync(source, [PagePicture.FromPixels(1, 60, 80, 0.1, 1, grey)], 1, TestContext.Current.CancellationToken)).Bytes!;
        var rgb = Picture(copy, 1, 10);
        Assert.Equal(["/DeviceGray"], Found(copy, "/DeviceGray", "/DeviceRGB"));
        Assert.NotEmpty(rgb.Rgb);

        // The header of a JPEG of 60 x 80 in three colours, all that the host reads of it.
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xC0, 0, 17, 8, 0, 80, 0, 60, 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1, 0xFF, 0xD9];
        copy = (await Writer().WriteAsync(source, [PagePicture.FromJpeg(1, 60, 80, 0.1, jpeg)!], 1, TestContext.Current.CancellationToken)).Bytes!;
        Assert.Equal(["/DCTDecode", "/DeviceRGB"], Found(copy, "/DCTDecode", "/DeviceRGB"));
        Assert.True(copy.AsSpan().IndexOf(jpeg) > 0, "the JPEG was changed");
        Assert.Null(PagePicture.FromJpeg(1, 60, 81, 0.1, jpeg));
        Assert.Null(PagePicture.FromJpeg(1, 60, 80, 0.1, jpeg[..^2]));
        Assert.Null(PagePicture.FromJpeg(1, 60, 80, 0.1, [.. jpeg, 1]));
    }

    [Trait("Req", "F28")]
    [Fact] // I-F28-17: qpdf's own clean-up of the resources gives up there, and says nothing. "A" is also a name inside a form of page 2: another picture
    public async Task I_F28_17_a_page_that_names_something_missing_keeps_nothing_of_the_redacted_one_either()
    {
        var pdf = new PdfSource();
        int root = pdf.Reserve(), pages = pdf.Reserve(), p1 = pdf.Reserve(), p2 = pdf.Reserve();
        string Image(string data) => pdf.Stream($"/Type /XObject /Subtype /Image /Width {data.Length} /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray", data) + " 0 R";
        var inner = pdf.Stream($"/Type /XObject /Subtype /Form /BBox [0 0 600 800] /Resources << /XObject << /A {Image("KEPT-INNER")} >> >>", "q 100 0 0 100 200 0 cm /A Do Q");
        pdf.Set(root, $"<< /Type /Catalog /Pages {pages} 0 R >>");
        pdf.Set(pages, $"<< /Type /Pages /Kids [{p1} 0 R {p2} 0 R] /Count 2 /MediaBox [0 0 600 800] /Resources << /XObject << /A {Image("SECRET-SCAN")} /B {Image("KEPT-PICTURE")} /Inner {inner} 0 R >> >> >>");
        pdf.Set(p1, $"<< /Type /Page /Parent {pages} 0 R /Contents {pdf.Stream("", "q 100 0 0 100 0 0 cm /A Do Q")} 0 R >>");
        pdf.Set(p2, $"<< /Type /Page /Parent {pages} 0 R /Contents {pdf.Stream("", "q 100 0 0 100 0 0 cm /B Do /Missing Do Q /Inner Do")} 0 R >>");
        var source = pdf.Write(root);
        Assert.Equal(["SECRET-SCAN", "KEPT-PICTURE", "KEPT-INNER"], Found(source, "SECRET-SCAN", "KEPT-PICTURE", "KEPT-INNER"));
        Assert.Equal(["KEPT-PICTURE", "KEPT-INNER"], Found(await Redact(source, 1), "SECRET", "KEPT-PICTURE", "KEPT-INNER"));
    }

    [Trait("Req", "F28")]
    [Theory] // I-F28-18: what stops a copy with some pages as pictures does not stop this one, which never reads it
    [InlineData(false)] // a content that qpdf cannot decompress
    [InlineData(true)] // more objects than the host reads
    public async Task I_F28_18_every_page_as_a_picture_does_not_depend_on_what_the_document_holds(bool huge)
    {
        var pdf = new PdfSource();
        int root = pdf.Reserve(), pages = pdf.Reserve(), p1 = pdf.Reserve(), p2 = pdf.Reserve(), name = pdf.Add("(KEPT-SENSITIVITY)");
        var font = pdf.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        var unknown = pdf.Add("<< /Filter /SecretCode /Length 12 >>\nstream\nSECRET-CODED\nendstream");
        pdf.Set(root, $"<< /Type /Catalog /Pages {pages} 0 R >>");
        pdf.Set(pages, $"<< /Type /Pages /Kids [{p1} 0 R {p2} 0 R] /Count 2 /MediaBox [0 0 600 800] /Resources << /Font << /F1 {font} 0 R >> >> >>");
        pdf.Set(p1, $"<< /Type /Page /Parent {pages} 0 R /Contents {pdf.Stream("", "BT /F1 30 Tf 150 500 Td (SECRET) Tj ET")} 0 R >>");
        pdf.Set(p2, huge ? $"<< /Type /Page /Parent {pages} 0 R /Contents {pdf.Stream("", "0 0 9 9 re f")} 0 R /PieceInfo << /App << /Private ({new string('x', 17 << 20)}) >> >> >>"
            : $"<< /Type /Page /Parent {pages} 0 R /Contents {unknown} 0 R >>");
        var info = pdf.Add($"<< /Title (SECRET) /MSIP_Label_1_Name {name} 0 R /MSIP_Label_1_Enabled (true) >>");
        string plain = Path.Combine(_dir, "plain.pdf"), restricted = Path.Combine(_dir, "restricted.pdf");
        File.WriteAllBytes(plain, pdf.Write(root, $"/Info {info} 0 R"));
        Assert.Equal(0, PdfFacts.Run(PdfFacts.QpdfExe, "--encrypt", "", "owner", "256", "--print=none", "--", plain, restricted).Code);
        var source = File.ReadAllBytes(restricted);
        PagePicture Blank(int page) => PagePicture.FromPixels(page, 600, 800, 1, 1, new byte[600 * 800]);
        var some = await Writer().WriteAsync(source, [Blank(1)], 2, TestContext.Current.CancellationToken);
        Assert.Null(some.Bytes);
        var all = await Writer().WriteAsync(source, [Blank(2), Blank(1)], 2, TestContext.Current.CancellationToken);
        Assert.True(all.Bytes is not null, all.Detail);
        Assert.Empty(Found(all.Bytes!, "SECRET"));
        Assert.Equal(["KEPT-SENSITIVITY", "/MSIP_Label_1_Enabled"], Found(all.Bytes!, "KEPT-SENSITIVITY", "/MSIP_Label_1_Enabled"));
        Assert.Equal(PdfFacts.Of(source).Encryption, PdfFacts.Of(all.Bytes!).Encryption);
        Assert.Equal((600, 800), (Picture(all.Bytes!, 2, 72).Width, Picture(all.Bytes!, 2, 72).Height));
    }

    // Real qpdf, but what it is told to write is changed on the way.
    sealed class Tampering(IQpdfRunner qpdf, Action<System.Text.Json.Nodes.JsonObject> change) : IQpdfRunner
    {
        public Task<QpdfResult> RunAsync(IReadOnlyList<string> args, string workingDirectory, CancellationToken cancellation, int stdoutLimit = QpdfRunner.MaxOutputBytes)
        {
            if (args.FirstOrDefault(a => a.StartsWith("--update-from-json=", StringComparison.Ordinal)) is { } update)
            {
                var path = Path.Combine(workingDirectory, update[(update.IndexOf('=', StringComparison.Ordinal) + 1)..]);
                var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
                change(json["qpdf"]![1]!.AsObject());
                File.WriteAllText(path, json.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            }
            return qpdf.RunAsync(args, workingDirectory, cancellation, stdoutLimit);
        }
    }

    [Trait("Req", "F28")]
    [Theory] // I-F28-16: the file written is read again: had anything been left, it would not be given
    [InlineData("", true)]
    [InlineData("catalog", false)]
    [InlineData("properties", false)]
    [InlineData("trailer", false)]
    [InlineData("page", false)]
    [InlineData("other page", false)]
    [InlineData("tree", false)]
    [InlineData("parent", false)]
    [InlineData("resources", false)]
    [InlineData("picture", false)]
    [InlineData("behind the picture", false)]
    public async Task I_F28_16_a_result_with_anything_more_in_it_is_refused(string where, bool accepted)
    {
        var source = Secrets.Make();
        var qpdf = new Tampering(new QpdfRunner(PdfFacts.QpdfExe, QpdfRunner.DefaultTimeout, QpdfRunner.DefaultMemoryLimit), objects =>
        {
            System.Text.Json.Nodes.JsonObject First(Func<System.Text.Json.Nodes.JsonObject, bool> wanted) => objects
                .Select(o => (o.Value?["value"] ?? o.Value?["stream"]?["dict"]) as System.Text.Json.Nodes.JsonObject).First(o => o is not null && wanted(o))!;
            var picture = First(o => o["/Resources"]?["/XObject"]?["/P"] is not null && !o.ContainsKey("/Group") && o["/Type"]?.ToString() == "/Page" && o["/Resources"]!["/XObject"]!.AsObject().Count == 1);
            switch (where)
            {
                case "catalog":
                    First(o => o["/Type"]?.ToString() == "/Catalog")["/Lang"] = "u:left";
                    break;
                case "properties":
                    First(o => o.Any(p => p.Key.StartsWith("/MSIP_Label_", StringComparison.Ordinal)))["/Title"] = "u:left";
                    break;
                case "trailer":
                    objects["trailer"]!["value"]!["/Left"] = "u:left";
                    break;
                case "page":
                    picture["/Rotate"] = 0;
                    break;
                case "other page":
                    First(o => o["/Type"]?.ToString() == "/Page" && o["/Rotate"]?.ToString() == "90")["/LastModified"] = "u:left";
                    break;
                case "tree":
                    First(o => o["/Type"]?.ToString() == "/Pages")["/Left"] = "u:left";
                    break;
                case "parent":
                    objects["obj:9999 0 R"] = new System.Text.Json.Nodes.JsonObject { ["value"] = new System.Text.Json.Nodes.JsonObject { ["/Left"] = "u:left" } };
                    picture["/Parent"] = "9999 0 R";
                    break;
                case "resources":
                    picture["/Resources"]!["/Font"] = new System.Text.Json.Nodes.JsonObject();
                    break;
                case "picture":
                    First(o => o["/Subtype"]?.ToString() == "/Image" && o["/DecodeParms"] is not null)["/Left"] = "u:left";
                    break;
                case "behind the picture":
                    objects["obj:9999 0 R"] = new System.Text.Json.Nodes.JsonObject { ["value"] = new System.Text.Json.Nodes.JsonObject { ["/Left"] = "u:left" } };
                    First(o => o["/Subtype"]?.ToString() == "/Image" && o["/DecodeParms"] is not null)["/SMask"] = "9999 0 R";
                    break;
            }
        });
        var result = await new RedactionWriter(qpdf, Path.Combine(_dir, "tmp")).WriteAsync(source, [Redacted(source, 1)], 4, TestContext.Current.CancellationToken);
        Assert.Equal(accepted, result.Bytes is not null);
        if (!accepted) Assert.Contains("result refused", result.Detail!, StringComparison.Ordinal);
    }

    [Trait("Req", "F28")]
    [Fact] // I-F28-19: a group of radio buttons shared with a blacked-out page keeps only what the page left alone shows: not the choice made on the other page, nor its name
    public async Task I_F28_19_a_radio_group_shared_with_a_redacted_page_keeps_no_choice_of_it()
    {
        var pdf = new PdfSource();
        int root = pdf.Reserve(), pages = pdf.Reserve(), p1 = pdf.Reserve(), p2 = pdf.Reserve(), group = pdf.Reserve(), chosen = pdf.Reserve(), kept = pdf.Reserve();
        int On(string name) => pdf.Stream("/Type /XObject /Subtype /Form /BBox [0 0 20 20]", name == "Off" ? "" : "0 0 1 rg 5 5 10 10 re f");
        pdf.Set(root, $"<< /Type /Catalog /Pages {pages} 0 R /AcroForm << /Fields [{group} 0 R] >> >>");
        pdf.Set(pages, $"<< /Type /Pages /Kids [{p1} 0 R {p2} 0 R] /Count 2 /MediaBox [0 0 600 800] >>");
        pdf.Set(p1, $"<< /Type /Page /Parent {pages} 0 R /Resources << >> /Contents {pdf.Stream("", "0 0 10 10 re f")} 0 R /Annots [{chosen} 0 R] >>");
        pdf.Set(p2, $"<< /Type /Page /Parent {pages} 0 R /Resources << >> /Contents {pdf.Stream("", "0 0 20 20 re f")} 0 R /Annots [{kept} 0 R] >>");
        pdf.Set(group, $"<< /FT /Btn /Ff 49152 /T (Status) /V /SECRETCHOICE /DV /SECRETDEFAULT /Opt [(SECRET-OPTION) (KEPT-OPTION)] /Kids [{chosen} 0 R {kept} 0 R] >>");
        pdf.Set(chosen, $"<< /Type /Annot /Subtype /Widget /Parent {group} 0 R /P {p1} 0 R /F 4 /Rect [100 100 120 120] /AS /SECRETCHOICE /AP << /N << /SECRETCHOICE {On("SECRETCHOICE")} 0 R /Off {On("Off")} 0 R >> >> >>");
        pdf.Set(kept, $"<< /Type /Annot /Subtype /Widget /Parent {group} 0 R /P {p2} 0 R /F 4 /Rect [100 100 120 120] /AS /Off /AP << /N << /KEPTCHOICE {On("KEPTCHOICE")} 0 R /Off {On("Off")} 0 R >> >> >>");
        var source = pdf.Write(root);
        Assert.Equal(["/SECRETCHOICE", "/SECRETDEFAULT", "SECRET-OPTION"], Found(source, "/SECRETCHOICE", "/SECRETDEFAULT", "SECRET-OPTION"));
        var copy = await Redact(source, 1);
        Assert.Empty(Found(copy, "SECRET"));
        Assert.Equal(["/AcroForm", "/KEPTCHOICE"], Found(copy, "/AcroForm", "/KEPTCHOICE"));
        Assert.True(Picture(source, 2, 72).Rgb.AsSpan().SequenceEqual(Picture(copy, 2, 72).Rgb), "page 2 looks different");
    }
}
