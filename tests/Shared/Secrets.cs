using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace VersoPdf.Testing;

// A PDF written by hand, object by object.
internal sealed class PdfSource
{
    readonly List<byte[]> _objects = [];

    public int Reserve()
    {
        _objects.Add([]);
        return _objects.Count;
    }

    public void Set(int number, string body) => _objects[number - 1] = Encoding.Latin1.GetBytes(body);

    public int Add(string body)
    {
        var number = Reserve();
        Set(number, body);
        return number;
    }

    public int Stream(string dict, string data) => Stream(dict, Encoding.Latin1.GetBytes(data));

    // Compressed: a search in the raw bytes would not find what it says.
    public int Stream(string dict, byte[] data)
    {
        var number = Reserve();
        SetStream(number, dict, data);
        return number;
    }

    public void SetStream(int number, string dict, byte[] data)
    {
        using var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(data);
        _objects[number - 1] = [.. Encoding.Latin1.GetBytes($"<< {dict} /Filter /FlateDecode /Length {packed.Length} >>\nstream\n"), .. packed.ToArray(), .. "\nendstream"u8];
    }

    public byte[] Write(int root, string trailer = "")
    {
        using var file = new MemoryStream();
        void Text(string s) => file.Write(Encoding.Latin1.GetBytes(s));
        Text("%PDF-1.7\n");
        var offsets = new List<long>();
        for (var i = 0; i < _objects.Count; i++)
        {
            offsets.Add(file.Length);
            Text(string.Create(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n"));
            file.Write(_objects[i]);
            Text("\nendobj\n");
        }
        var start = file.Length;
        Text(string.Create(CultureInfo.InvariantCulture, $"xref\n0 {_objects.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets) Text(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        Text(string.Create(CultureInfo.InvariantCulture, $"trailer\n<< /Size {_objects.Count + 1} /Root {root} 0 R {trailer} >>\nstartxref\n{start}\n%%EOF\n"));
        return file.ToArray();
    }
}

// F28: a document whose first page is confidential. Every place where a PDF can keep something of that page, or say it again, holds a secret of its
// own ("SECRET-…"); the other pages hold what must stay ("KEPT-…").
internal static class Secrets
{
    public const string SharedContent = "SECRET-CONTENT";

    // Each one is in the document made here: the judge is checked on the original first.
    public static readonly string[] All =
    [
        // The page itself.
        "SECRET-CONTENT", "SECRET-IMAGE", "SECRET-NOTE", "SECRET-AUTHOR", "SECRET-POPUP", "SECRET-APPEARANCE", "SECRET-LINK", "SECRET-THUMB", "SECRET-PAGEPIECE",
        "SECRET-PAGEXMP", "SECRET-PAGESCRIPT", "SECRET-THREAD",
        // Form fields of the page: of its own, and one whose other half is on page 3.
        "SECRET-FIELD", "SECRET-WIDGET", "SECRET-TWIN",
        // In the resources the page shares with page 2, which does not use them.
        "SECRET-UNUSEDIMAGE", "SECRET-UNUSEDFORM", "SECRET-PATTERN", "SECRET-MASK", "SECRET-PROPERTY", "SECRET-SPOTCOLOUR", "SECRET-FONT", "SECRET-COLLISION", "SECRET-NAMEDP",
        "SECRET-NAMEDPARENT",
        // In the document.
        "SECRET-ACTUALTEXT", "SECRET-ALT", "SECRET-BOOKMARK", "SECRET-TITLE", "SECRET-SUBJECT", "SECRET-XMP", "SECRET-FILENAME", "SECRET-ATTACHMENT", "SECRET-SCRIPT",
        "SECRET-OPENSCRIPT", "SECRET-DESTINATION", "SECRET-OLDDESTINATION", "SECRET-LABEL", "SECRET-XFA", "SECRET-ROOTPIECE", "SECRET-UNKNOWNKEY", "SECRET-TRAILER", "SECRET-LAYER", "SECRET-TREE", "SECRET-BRANCH",
        // On the other pages, about the first one or about the whole document.
        "SECRET-FORMPIECE", "SECRET-FORMPATH", "SECRET-IMAGEXMP", "SECRET-PROFILEXMP", "SECRET-FILEONPAGE", "SECRET-PAGE2PIECE", "SECRET-ORPHANFIELD", "SECRET-FIELDSCRIPT", "SECRET-WIDGETSCRIPT", "SECRET-NEXTSCRIPT",
        "SECRET-NOWHERE", "SECRET-LEFTOVER",
    ];

    // sharedContent: a fifth page shows another part of the first one's content (a sheet cut in two by its visible box).
    public static byte[] Make(bool sharedContent = false)
    {
        var pdf = new PdfSource();
        int root = pdf.Reserve(), pages = pdf.Reserve(), group = pdf.Reserve(), shared = pdf.Reserve();
        int p1 = pdf.Reserve(), p2 = pdf.Reserve(), p3 = pdf.Reserve(), p4 = pdf.Reserve(), p5 = sharedContent ? pdf.Reserve() : 0;
        var font = pdf.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        string Box(string s) => $"/Type /XObject /Subtype /Form /BBox [0 0 600 800] {s}";
        string Grey(string data, string more = "") => $"/Type /XObject /Subtype /Image /Width {data.Length} /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray {more}";
        int Image(string data, string more = "") => pdf.Stream(Grey(data, more), data);
        static string Say(string text, int x, int y) => $"BT /F1 20 Tf {x} {y} Td ({text}) Tj ET\n";
        static string Wide(string text) => "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(text)) + ">";

        // Page 1.
        var script = pdf.Add("<< /S /JavaScript /JS (app.alert\\('SECRET-PAGESCRIPT'\\)) >>");
        int note = pdf.Reserve(), popup = pdf.Reserve(), field = pdf.Reserve(), twin = pdf.Reserve(), twin1 = pdf.Reserve(), twin3 = pdf.Reserve(), bead = pdf.Reserve();
        pdf.Set(note, $"<< /Type /Annot /Subtype /Text /Rect [500 700 520 720] /F 4 /Contents {Wide("SECRET-NOTE")} /T (SECRET-AUTHOR) /Popup {popup} 0 R /P {p1} 0 R"
            + $" /AP << /N {pdf.Stream(Box($"/Resources << /Font << /F1 {font} 0 R >> >>"), Say("SECRET-APPEARANCE", 0, 0))} 0 R >> >>");
        pdf.Set(popup, $"<< /Type /Annot /Subtype /Popup /Rect [500 600 590 700] /Parent {note} 0 R /Contents (SECRET-POPUP) >>");
        pdf.Set(field, $"<< /Type /Annot /Subtype /Widget /FT /Tx /T (salary) /V (SECRET-FIELD) /F 4 /Rect [50 300 250 320] /DA (/F1 12 Tf 0 g) /P {p1} 0 R"
            + $" /AP << /N {pdf.Stream(Box($"/Resources << /Font << /F1 {font} 0 R >> >>"), Say("SECRET-WIDGET", 0, 0))} 0 R >> >>");
        pdf.Set(twin, $"<< /FT /Tx /T (client) /V (KEPT-VALUE) /DA (/F1 12 Tf 0 g) /Kids [{twin1} 0 R {twin3} 0 R] /AA << /K << /S /JavaScript /JS (SECRET-FIELDSCRIPT) >> >> >>");
        pdf.Set(twin1, $"<< /Type /Annot /Subtype /Widget /Parent {twin} 0 R /F 4 /Rect [50 260 250 280] /P {p1} 0 R"
            + $" /AP << /N {pdf.Stream(Box($"/Resources << /Font << /F1 {font} 0 R >> >>"), Say("SECRET-TWIN", 0, 0))} 0 R >> >>");
        pdf.Set(twin3, $"<< /Type /Annot /Subtype /Widget /Parent {twin} 0 R /F 4 /Rect [50 260 250 280] /P {p3} 0 R /AA << /E << /S /JavaScript /JS (SECRET-WIDGETSCRIPT) >> >>"
            + $" /AP << /N {pdf.Stream($"/Type /XObject /Subtype /Form /BBox [0 0 200 20] /Resources << /Font << /F1 {font} 0 R >> >>", "BT /F1 12 Tf 2 5 Td (KEPT-VALUE) Tj ET")} 0 R >> >>");
        var thread = pdf.Add($"<< /Type /Thread /F {bead} 0 R /I << /Title (SECRET-THREAD) >> >>");
        pdf.Set(bead, $"<< /Type /Bead /T {thread} 0 R /N {bead} 0 R /V {bead} 0 R /P {p1} 0 R /R [0 0 600 800] >>");
        var logo = pdf.Stream(Box($"/Resources << /Font << /F1 {font} 0 R >> >>"), Say("KEPT-LOGO", 400, 760));
        var content = pdf.Stream("", "/OC /LAYER1 BDC EMC /Span /PROP1 BDC " + Say(SharedContent, 50, 700) + "EMC q 100 0 0 20 50 600 cm /IM1 Do Q /LOGO Do /FORM1 Do /Pattern cs /PAT1 scn 50 500 100 20 re f\n"
            + "q /GS1 gs 0.5 g 50 450 100 20 re f Q /SPOT1 cs 1 scn 50 400 100 20 re f BT /F2 20 Tf 50 350 Td (bold) Tj ET 100 0 0 20 200 600 cm /IM9 Do\n");
        pdf.Set(p1, $"<< /Type /Page /Parent {group} 0 R /Contents {content} 0 R /Annots [{note} 0 R {popup} 0 R {field} 0 R {twin1} 0 R"
            + $" << /Type /Annot /Subtype /Link /Rect [50 200 100 220] /A << /S /URI /URI (https://example.com/SECRET-LINK) >> >>] /Thumb {Image("SECRET-THUMB")} 0 R /B [{bead} 0 R]"
            + $" /PieceInfo << /App << /LastModified (D:2026) /Private {pdf.Stream("", "SECRET-PAGEPIECE")} 0 R >> >> /Metadata {pdf.Stream("/Type /Metadata /Subtype /XML", "<x>SECRET-PAGEXMP</x>")} 0 R"
            + $" /AA << /O {script} 0 R >> /StructParents 0 >>");

        // What pages 1 and 2 share. Page 2 uses F1, LOGO, NESTED, PLAIN, P, KEPTIMAGE and KEPTGS only; IM9 is also a name of its own inside NESTED.
        var layer1 = pdf.Add("<< /Type /OCG /Name (SECRET-LAYER) >>");
        int hidden = pdf.Add("<< /Type /OCG /Name (KEPT-HIDDENLAYER) >>"), kept = pdf.Add("<< /Type /OCG /Name (KEPT-LAYER) >>");
        var mask = pdf.Stream(Box($"/Group << /S /Transparency /CS /DeviceGray >> /Resources << /Font << /F1 {font} 0 R >> >>"), "1 g 0 0 600 800 re f " + Say("SECRET-MASK", 0, 0));
        var nested = pdf.Stream(Box($"/Resources << /XObject << /IM9 {Image("KEPT-NESTEDIMAGE", $"/Metadata {pdf.Stream("/Type /Metadata /Subtype /XML", "<x>SECRET-IMAGEXMP</x>")} 0 R")} 0 R >> >> /PieceInfo << /App << /Private (SECRET-FORMPIECE) >> >> /PTEX.FileName (SECRET-FORMPATH)"), "q 100 0 0 20 300 500 cm /IM9 Do Q");
        var plain = pdf.Stream(Box(""), "q 100 0 0 20 300 400 cm /KEPT#49MAGE Do Q"); // no resources of its own: the page's; "#49" is an I
        // A form called as the way back to a page is ("/P"), whose own resources hold more than it draws.
        var named = pdf.Stream(Box($"/Resources << /XObject << /IM1 {Image("KEPT-NAMEDIMAGE")} 0 R /P {Image("SECRET-NAMEDP")} 0 R /Parent {Image("SECRET-NAMEDPARENT")} 0 R >> >>"), "q 100 0 0 20 300 300 cm /IM1 Do Q");
        pdf.Set(shared, $"<< /ProcSet [/PDF /Text] /Font << /F1 {font} 0 R /F2 {pdf.Add("<< /Type /Font /Subtype /Type1 /BaseFont /SECRET-FONT >>")} 0 R >>"
            + $" /XObject << /IM1 {Image("SECRET-IMAGE")} 0 R /IM2 {Image("SECRET-UNUSEDIMAGE")} 0 R /LOGO {logo} 0 R /FORM1 {pdf.Stream(Box($"/Resources << /Font << /F1 {font} 0 R >> >>"), Say("SECRET-UNUSEDFORM", 50, 550))} 0 R"
            + $" /IM9 {Image("SECRET-COLLISION")} 0 R /NESTED {nested} 0 R /PLAIN {plain} 0 R /P {named} 0 R /KEPTIMAGE {Image("KEPT-PLAINIMAGE")} 0 R >>"
            + $" /Pattern << /PAT1 {pdf.Stream($"/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 600 800] /XStep 600 /YStep 800 /Resources << /Font << /F1 {font} 0 R >> >>", Say("SECRET-PATTERN", 0, 0))} 0 R >>"
            + $" /ExtGState << /GS1 << /SMask << /S /Luminosity /G {mask} 0 R >> >> /KEPTGS << /ca 0.5 >> >> /Properties << /PROP1 << /ActualText (SECRET-PROPERTY) >> /LAYER1 {layer1} 0 R >>"
            + $" /ColorSpace << /SPOT1 [/Separation /SECRET-SPOTCOLOUR /DeviceGray << /FunctionType 2 /Domain [0 1] /C0 [1] /C1 [0] /N 1 >>] >> >>");
        pdf.Set(group, $"<< /Type /Pages /Parent {pages} 0 R /Kids [{p1} 0 R {p2} 0 R] /Count 2 /Resources {shared} 0 R /PieceInfo << /App << /Private (SECRET-BRANCH) >> >> >>");
        pdf.Set(p2, $"<< /Type /Page /Parent {group} 0 R /Contents {pdf.Stream("", Say("KEPT-PAGE2", 50, 700) + "/LOGO Do /NESTED Do /PLAIN Do /P Do q /KEPTGS gs 0 g 50 100 50 50 re f Q\n")} 0 R"
            + " /PieceInfo << /App << /Private (SECRET-PAGE2PIECE) >> >> >>");

        // Page 3: layers, links, comments and the other half of the field.
        var reply = pdf.Add($"<< /Type /Annot /Subtype /Text /Rect [500 700 520 720] /F 4 /Contents (KEPT-COMMENT) /T (KEPT-AUTHOR) /IRT {note} 0 R /P {p3} 0 R >>");
        var profile = pdf.Stream($"/N 1 /Alternate /DeviceGray /Metadata {pdf.Stream("/Type /Metadata /Subtype /XML", "<x>SECRET-PROFILEXMP</x>")} 0 R", "not a profile");
        pdf.Set(p3, $"<< /Type /Page /Parent {pages} 0 R /Contents {pdf.Stream("", Say("KEPT-PAGE3", 50, 700) + "/OC /L1 BDC " + Say("KEPT-HIDDENTEXT", 50, 600) + "EMC /OC /L2 BDC " + Say("KEPT-SHOWN", 50, 550) + "EMC /CS1 cs 0.5 scn 300 300 20 20 re f\n")} 0 R"
            + $" /Resources << /Font << /F1 {font} 0 R >> /Properties << /L1 {hidden} 0 R /L2 {kept} 0 R >> /ColorSpace << /CS1 [/ICCBased {profile} 0 R] >> >>"
            + $" /Annots [{reply} 0 R {twin3} 0 R << /Type /Annot /Subtype /Link /Rect [50 200 100 220] /Border [0 0 0] /Dest [{p1} 0 R /XYZ 0 800 0] >>"
            + " << /Type /Annot /Subtype /Link /Rect [50 170 100 190] /Border [0 0 0] /A << /S /GoTo /D (SECRET-DESTINATION) >> >>"
            + " << /Type /Annot /Subtype /Link /Rect [50 140 100 160] /Border [0 0 0] /Dest /SECRET-OLDDESTINATION >>"
            + " << /Type /Annot /Subtype /Link /Rect [50 110 100 130] /Border [0 0 0] /A << /S /URI /URI (https://example.com/KEPT-URI) /Next << /S /JavaScript /JS (SECRET-NEXTSCRIPT) >> >> >>"
            + " << /Type /Annot /Subtype /Link /Rect [50 80 100 100] /Border [0 0 0] /Dest (SECRET-NOWHERE) >>"
            + $" << /Type /Annot /Subtype /FileAttachment /Rect [550 100 560 110] /F 2 /FS << /Type /Filespec /F (file.txt) /EF << /F {pdf.Stream("/Type /EmbeddedFile", "SECRET-FILEONPAGE")} 0 R >> >> >>] >>");
        pdf.Set(p4, $"<< /Type /Page /Parent {pages} 0 R /Rotate 90 /Contents {pdf.Stream("", Say("KEPT-PAGE4", 50, 700))} 0 R /Resources << /Font << /F1 {font} 0 R >> >> >>");
        if (sharedContent) pdf.Set(p5, $"<< /Type /Page /Parent {pages} 0 R /CropBox [0 0 600 300] /Contents {content} 0 R /Resources {shared} 0 R >>");
        pdf.Set(pages, $"<< /Type /Pages /Kids [{group} 0 R {p3} 0 R {p4} 0 R {(sharedContent ? $"{p5} 0 R" : "")}] /Count {(sharedContent ? 5 : 4)} /MediaBox [0 0 600 800] /Custom (SECRET-TREE) >>");

        pdf.Stream("", "SECRET-LEFTOVER"); // nothing refers to it: an old revision

        // The document.
        var orphan = pdf.Add("<< /Type /Annot /Subtype /Widget /FT /Tx /T (old) /V (SECRET-ORPHANFIELD) /Rect [0 0 0 0] >>");
        int outlines = pdf.Reserve(), tree = pdf.Reserve();
        pdf.Set(outlines, $"<< /Type /Outlines /Count 1 /First {outlines + 2} 0 R /Last {outlines + 2} 0 R >>");
        var bookmark = pdf.Add($"<< /Title {Wide("SECRET-BOOKMARK")} /Parent {outlines} 0 R /Dest [{p1} 0 R /Fit] >>");
        Debug.Assert(bookmark == outlines + 2);
        pdf.Set(tree, $"<< /Type /StructTreeRoot /K << /S /P /P {tree} 0 R /Pg {p1} 0 R /K 0 /ActualText (SECRET-ACTUALTEXT) /Alt (SECRET-ALT) >> >>");
        var file = pdf.Add($"<< /Type /Filespec /F (SECRET-FILENAME.txt) /EF << /F {pdf.Stream("/Type /EmbeddedFile", "SECRET-ATTACHMENT")} 0 R >> >>");
        pdf.Set(root, $"<< /Type /Catalog /Pages {pages} 0 R /Outlines {outlines} 0 R /StructTreeRoot {tree} 0 R /MarkInfo << /Marked true >> /Threads [{thread} 0 R]"
            + $" /Metadata {pdf.Stream("/Type /Metadata /Subtype /XML", "<x>SECRET-XMP</x>")} 0 R /AF [{file} 0 R] /PieceInfo << /App << /Private (SECRET-ROOTPIECE) >> >> /VersoUnknown (SECRET-UNKNOWNKEY)"
            + $" /Names << /EmbeddedFiles << /Names [(a) {file} 0 R] >> /JavaScript << /Names [(b) << /S /JavaScript /JS (SECRET-SCRIPT) >>] >>"
            + $" /Dests << /Kids [<< /Limits [(SECRET-DESTINATION) (SECRET-DESTINATION)] /Names [(SECRET-DESTINATION) << /D [{p4} 0 R /Fit] >>] >>] >> >> /Dests << /SECRET-OLDDESTINATION [{p2} 0 R /Fit] >>"
            + " /OpenAction << /S /JavaScript /JS (SECRET-OPENSCRIPT) >> /PageLabels << /Nums [0 << /S /D /P (SECRET-LABEL) >>] >>"
            + $" /AcroForm << /Fields [{field} 0 R {twin} 0 R {orphan} 0 R] /DA (/F1 12 Tf 0 g) /DR << /Font << /F1 {font} 0 R >> >> /XFA {pdf.Stream("", "<xfa>SECRET-XFA</xfa>")} 0 R >>"
            + $" /OCProperties << /OCGs [{layer1} 0 R {hidden} 0 R {kept} 0 R] /D << /Order [(SECRET-LAYER) [{layer1} 0 R {hidden} 0 R {kept} 0 R]] /OFF [{hidden} 0 R] >> >> >>");
        var info = pdf.Add($"<< /Title (SECRET-TITLE) /Subject {Wide("SECRET-SUBJECT")} /MSIP_Label_00000000-0000-0000-0000-000000000000_Name (KEPT-SENSITIVITY) >>");
        return pdf.Write(root, $"/Info {info} 0 R /VersoUnknown (SECRET-TRAILER)");
    }

    // The judge: the words found anywhere in the file, in its raw bytes, in a string or a name whatever its encoding, or in a stream once decompressed.
    public static IReadOnlyList<string> Found(string qpdf, byte[] pdf, IEnumerable<string> words)
    {
        var path = Path.Combine(Path.GetTempPath(), "versopdf-secrets-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            var psi = new ProcessStartInfo(qpdf) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
            foreach (var a in new[] { "--json=2", "--json-key=qpdf", "--json-stream-data=inline", "--decode-level=all", path }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            using var json = JsonDocument.Parse(p.StandardOutput.BaseStream);
            p.WaitForExit();
            if (p.ExitCode is not (0 or 3)) throw new InvalidDataException("qpdf exit " + p.ExitCode.ToString(CultureInfo.InvariantCulture));
            var all = new StringBuilder(Encoding.Latin1.GetString(pdf)).Append('\n');
            Collect(json.RootElement, all);
            var text = all.ToString();
            return [.. words.Where(w => text.Contains(w, StringComparison.OrdinalIgnoreCase)
                || text.Contains(Encoding.Latin1.GetString(Encoding.BigEndianUnicode.GetBytes(w)), StringComparison.OrdinalIgnoreCase))];
        }
        finally
        {
            File.Delete(path);
        }
    }

    static void Collect(JsonElement e, StringBuilder all)
    {
        if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in e.EnumerateArray()) Collect(item, all);
        }
        else if (e.ValueKind == JsonValueKind.String) all.Append(e.GetString()!).Append('\n');
        else if (e.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in e.EnumerateObject())
            {
                all.Append(p.Name).Append('\n');
                if (p.NameEquals("data"))
                    all.Append(Encoding.Latin1.GetString(p.Value.GetBytesFromBase64())).Append('\n');
                else Collect(p.Value, all);
            }
        }
    }
}
