using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VersoPdf.Documents;

// One line of the new text: the start and end of its baseline in the page's user space (points, y upwards).
public sealed record TextEditLine(double X, double X1, double Y, string Text);

// F24: an edited paragraph as the page sends it: where and how the new lines are drawn, and the page's content stream without the
// old paragraph. The page may be compromised: everything is checked, nothing is trusted to be what the user typed.
public sealed partial record TextEdit(int Page, double X0, double Y0, double X1, double Y1, string Font, bool Bold, double Size, string Colour,
    IReadOnlyList<TextEditLine> Lines, byte[] Content)
{
    public const int MaxHeaderBytes = 256 * 1024, MaxLines = 500, MaxLineLength = 2000;
    const double MaxCoordinate = 14_400; // the largest page of Acrobat, in points

    public double Width => X1 - X0;
    public double Height => Y1 - Y0;

    // [header length, int32 little-endian][header, JSON][content stream]; null when anything is out of bounds.
    public static TextEdit? Read(ReadOnlySpan<byte> payload, int pages)
    {
        if (payload.Length < 8) return null;
        var length = BinaryPrimitives.ReadInt32LittleEndian(payload);
        if (length is <= 0 or > MaxHeaderBytes || length > payload.Length - 4) return null;
        try
        {
            using var doc = JsonDocument.Parse(payload.Slice(4, length).ToArray(), new JsonDocumentOptions { MaxDepth = 4 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 7) return null;
            var page = root.GetProperty("page").GetInt32();
            var box = root.GetProperty("box").EnumerateArray().Select(Number).ToArray();
            var font = root.GetProperty("font").GetString() ?? "";
            var size = Number(root.GetProperty("size"));
            var colour = root.GetProperty("colour").GetString() ?? "";
            var lines = root.GetProperty("lines").EnumerateArray().Take(MaxLines + 1)
                .Select(l => new TextEditLine(Number(l.GetProperty("x")), Number(l.GetProperty("x1")), Number(l.GetProperty("y")), l.GetProperty("text").GetString() ?? "")).ToList();
            if (page < 1 || page > pages || box.Length != 4 || box[2] - box[0] < 1 || box[3] - box[1] < 1 || size is < 0.5 or > 2000
                || !FontName().IsMatch(font) || !ColourValue().IsMatch(colour)
                || lines.Count > MaxLines || lines.Any(l => l.Text.Length > MaxLineLength || l.Text.Any(char.IsControl))) return null;
            return new TextEdit(page, box[0], box[1], box[2], box[3], font, root.GetProperty("bold").GetBoolean(), size, colour, lines, payload[(4 + length)..].ToArray());
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    static double Number(JsonElement e)
    {
        var value = e.GetDouble();
        return double.IsFinite(value) && Math.Abs(value) <= MaxCoordinate ? value : throw new FormatException("coordinate out of bounds");
    }

    // The page the new text is printed from: one SVG text per line, its baseline exactly where the page put it. No script, no
    // external resource; the font is one installed on this PC, under its own name.
    public string ToHtml()
    {
        static string N(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
        var height = PrintedHeight;
        var html = new StringBuilder("<!doctype html><meta charset=\"utf-8\"><style>@font-face{font-family:E;src:local(\"").Append(Font)
            .Append("\")}html,body{margin:0}svg{display:block;width:").Append(N(Width)).Append("pt;height:").Append(N(height))
            .Append("pt}text{font-family:E;font-size:").Append(N(Size)).Append("px;fill:").Append(Colour)
            .Append(";white-space:pre;font-weight:").Append(Bold ? "bold" : "normal").Append(";font-synthesis:").Append(Bold ? "weight" : "none")
            .Append("}</style><svg viewBox=\"0 0 ").Append(N(Width)).Append(' ').Append(N(height)).Append("\">");
        foreach (var l in Lines)
            html.Append("<text x=\"").Append(N(l.X - X0)).Append("\" y=\"").Append(N(Y1 - l.Y)).Append("\">").Append(WebUtility.HtmlEncode(l.Text)).Append("</text>");
        return html.Append("</svg>").ToString();
    }

    // What the page needs to edit this paragraph again: the operands of the marked content around it (textedit.js, describe).
    public string ToMarkedContent()
    {
        static string N(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
        var name = string.Concat(Font.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c.ToString() : "#" + ((int)c).ToString("X2", CultureInfo.InvariantCulture)));
        var colour = string.Join(' ', new[] { 1, 3, 5 }.Select(i => N(int.Parse(Colour.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0)));
        var lines = string.Join(' ', Lines.Select(l => $"{N(l.X)} {N(l.X1)} {N(l.Y)}"));
        return $"/VersoText << /Font /{name} /Size {N(Size)} /Bold {(Bold ? "true" : "false")} /Colour [{colour}] /Lines [{lines}] >> BDC";
    }

    // Slightly less than the page: content exactly as high as the paper makes Chromium print a second, empty page.
    public double PrintedHeight => Height - 0.5;

    [GeneratedRegex(@"^[A-Za-z0-9_ ,.+()-]{1,100}$", RegexOptions.CultureInvariant)]
    private static partial Regex FontName();

    [GeneratedRegex("^#[0-9a-f]{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex ColourValue();
}
