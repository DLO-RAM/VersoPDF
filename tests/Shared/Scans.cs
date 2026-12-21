using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace VersoPdf.Testing;

// Lines of a page; Turns: quarter turns clockwise of the sheet on the scanner; Tilt: degrees clockwise; Rotate: the page's own /Rotate, the page
// being shown as it was scanned all the same; Text: an ordinary page, its text readable, instead of a scan.
internal sealed record ScanPage(params string[] Lines)
{
    public int Turns { get; init; }
    public double Tilt { get; init; }
    public int Rotate { get; init; }
    public bool Text { get; init; }
    // The visible box starts here, inside a larger sheet.
    public double Left { get; init; }
    public double Bottom { get; init; }
}

// A word as a reader finds it: where it starts and ends on the page as shown (points, from the top left corner).
internal sealed record PlacedWord(string Text, double X, double Y, double EndX, double EndY);

// F27: scanned documents made on the spot: mutool draws a page of text, and only its picture goes into the document. mutool is the judge too.
internal static class Scans
{
    const double Width = 595, Height = 842;

    // Digital: the same pages with their text, in the same places.
    public static (byte[] Scan, byte[] Digital) Make(string dir, params ScanPage[] pages)
    {
        var digital = Document(pages.Select(p => (Resources: "/Font << /F1 3 0 R >>", Content: (byte[])[.. Encoding.Latin1.GetBytes(TextContent(p))], Page: p, Picture: ((int, int, byte[])?)null)));
        var path = Path.Combine(dir, "digital-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, digital);
        var scan = Document(pages.Select((p, i) =>
        {
            if (p.Text) return ("/Font << /F1 3 0 R >>", Encoding.Latin1.GetBytes(TextContent(p)), p, null);
            var (w, h, grey) = Picture(path, i + 1, 200);
            return (Resources: "", Content: Encoding.Latin1.GetBytes("q " + PictureMatrix(p) + " cm /Im1 Do Q"), Page: p, Picture: ((int, int, byte[])?)(w, h, grey));
        }));
        File.Delete(path);
        return (scan, digital);
    }

    // The grey picture of a page as shown, row by row.
    public static (int Width, int Height, byte[] Grey) Picture(string pdf, int page, int dpi)
    {
        var bytes = Mutool("draw", "-q", "-F", "pgm", "-c", "gray", "-r", dpi.ToString(CultureInfo.InvariantCulture), "-o", "-", pdf, page.ToString(CultureInfo.InvariantCulture));
        var at = 0;
        string Next()
        {
            while (bytes[at] <= ' ') at++;
            var start = at;
            while (bytes[at] > ' ') at++;
            return Encoding.ASCII.GetString(bytes, start, at - start);
        }
        if (Next() != "P5") throw new InvalidDataException("not a grey picture");
        int w = int.Parse(Next(), CultureInfo.InvariantCulture), h = int.Parse(Next(), CultureInfo.InvariantCulture);
        Next();
        return (w, h, bytes[(at + 1)..(at + 1 + w * h)]);
    }

    public static IReadOnlyList<PlacedWord> Words(string pdf, int page)
    {
        var xml = new XmlDocument();
        xml.LoadXml(Encoding.UTF8.GetString(Mutool("draw", "-q", "-F", "stext", "-o", "-", pdf, page.ToString(CultureInfo.InvariantCulture))));
        var words = new List<PlacedWord>();
        foreach (XmlElement line in xml.SelectNodes("//line")!)
        {
            var text = new StringBuilder();
            (double X, double Y) start = default, end = default;
            void Flush()
            {
                if (text.Length > 0) words.Add(new PlacedWord(text.ToString(), start.X, start.Y, end.X, end.Y));
                text.Clear();
            }
            foreach (XmlElement c in line.SelectNodes(".//char")!)
            {
                if (string.IsNullOrWhiteSpace(c.GetAttribute("c")))
                {
                    Flush();
                    continue;
                }
                var quad = c.GetAttribute("quad").Split(' ').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray(); // ul, ur, ll, lr
                if (text.Length == 0) start = (double.Parse(c.GetAttribute("x"), CultureInfo.InvariantCulture), double.Parse(c.GetAttribute("y"), CultureInfo.InvariantCulture));
                end = (quad[6], quad[7]);
                text.Append(c.GetAttribute("c"));
            }
            Flush();
        }
        return words;
    }

    static string TextContent(ScanPage page)
    {
        var s = new StringBuilder("q ");
        var angle = -page.Tilt * Math.PI / 180;
        var (cos, sin) = (Math.Cos(angle), Math.Sin(angle));
        var (cx, cy) = (page.Left + Width / 2, page.Bottom + Height / 2);
        s.Append(CultureInfo.InvariantCulture, $"{cos:0.######} {sin:0.######} {-sin:0.######} {cos:0.######} {cx - cx * cos + cy * sin:0.####} {cy - cx * sin - cy * cos:0.####} cm BT /F1 14 Tf 20 TL {page.Left + 80:0.##} {page.Bottom + Height - 120:0.##} Td\n");
        foreach (var line in page.Lines) s.Append('(').Append(line.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal)).Append(") Tj T*\n");
        return s.Append("ET Q").ToString();
    }

    // Digital pages are turned by /Rotate; the scan of such a sheet has the turned picture on a page of the turned size.
    static (double Width, double Height) Shown(ScanPage page) => page.Turns % 2 == 0 ? (Width, Height) : (Height, Width);

    static string PictureMatrix(ScanPage page)
    {
        var (w, h) = Shown(page);
        if (page.Rotate % 180 != 0) (w, h) = (h, w);
        var (x0, y0) = (page.Left, page.Bottom);
        return page.Rotate switch
        {
            90 => string.Create(CultureInfo.InvariantCulture, $"0 {h} {-w} 0 {x0 + w} {y0}"),
            180 => string.Create(CultureInfo.InvariantCulture, $"{-w} 0 0 {-h} {x0 + w} {y0 + h}"),
            270 => string.Create(CultureInfo.InvariantCulture, $"0 {-h} {w} 0 {x0} {y0 + h}"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{w} 0 0 {h} {x0} {y0}"),
        };
    }

    static byte[] Document(IEnumerable<(string Resources, byte[] Content, ScanPage Page, (int Width, int Height, byte[] Grey)? Picture)> pages)
    {
        var bodies = new List<byte[]>
        {
            Encoding.Latin1.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"),
            Array.Empty<byte>(), // the page tree, written last
            Encoding.Latin1.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"),
        };
        var kids = new List<int>();
        foreach (var (resources, content, page, picture) in pages)
        {
            var (w, h) = picture is null ? (Width, Height) : Shown(page);
            var rotate = picture is null ? page.Turns * 90 : page.Rotate;
            if (picture is not null && page.Rotate % 180 != 0) (w, h) = (h, w);
            var objects = resources;
            if (picture is var (pw, ph, grey))
            {
                using var packed = new MemoryStream();
                using (var zlib = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true)) zlib.Write(grey);
                bodies.Add(Stream($"/Type /XObject /Subtype /Image /Width {pw} /Height {ph} /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode", packed.ToArray()));
                objects = $"/XObject << /Im1 {bodies.Count} 0 R >>";
            }
            bodies.Add(Stream("", content));
            bodies.Add(Encoding.Latin1.GetBytes(string.Create(CultureInfo.InvariantCulture,
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {page.Left + w + 30} {page.Bottom + h + 30}] /CropBox [{page.Left} {page.Bottom} {page.Left + w} {page.Bottom + h}] /Rotate {rotate} /Contents {bodies.Count} 0 R /Resources << {objects} >> >>")));
            kids.Add(bodies.Count);
        }
        bodies[1] = Encoding.Latin1.GetBytes($"<< /Type /Pages /Count {kids.Count} /Kids [{string.Join(' ', kids.Select(k => k + " 0 R"))}] >>");
        using var file = new MemoryStream();
        void Write(string text) => file.Write(Encoding.Latin1.GetBytes(text));
        Write("%PDF-1.7\n%\u00e2\u00e3\u00cf\u00d3\n");
        var offsets = new List<long>();
        for (var i = 0; i < bodies.Count; i++)
        {
            offsets.Add(file.Position);
            Write($"{i + 1} 0 obj\n");
            file.Write(bodies[i]);
            Write("\nendobj\n");
        }
        var xref = file.Position;
        Write($"xref\n0 {bodies.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) Write(o.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        Write($"trailer\n<< /Size {bodies.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return file.ToArray();
    }

    static byte[] Stream(string dictionary, byte[] data) =>
        [.. Encoding.Latin1.GetBytes($"<< {dictionary} /Length {data.Length} >>\nstream\n"), .. data, .. Encoding.Latin1.GetBytes("\nendstream")];

    static byte[] Mutool(params string[] args)
    {
        var psi = new ProcessStartInfo(Repo.MutoolExe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var errors = p.StandardError.ReadToEndAsync();
        using var output = new MemoryStream();
        p.StandardOutput.BaseStream.CopyTo(output);
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException("mutool: " + errors.Result);
        return output.ToArray();
    }
}
