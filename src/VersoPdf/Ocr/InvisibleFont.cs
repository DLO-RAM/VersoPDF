using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace VersoPdf.Ocr;

// F27: the fonts of the recognised text. Each character is two bytes (UTF-16) and draws an empty glyph, so they serve every language and the text is
// found, selected and copied without being seen. The structure is the usual one of searchable scans (a CIDFontType2 with a font file, a map to its
// glyph and a ToUnicode), which every reader takes; a Type 3 font is simpler but less widely read.
// Words are fitted to their printed width by a choice of fonts that differ by the width of their characters only. The usual way is to stretch one font
// (Tz), but pdf.js then takes each word of a leaning line for a line of its own (it divides both coordinates by the horizontal scale).
internal static class InvisibleFont
{
    public const int Ascent = 800, Descent = -200; // thousandths of an em; the height of a selection

    // TrueType: glyf, head, hhea, hmtx, loca and maxp for two empty glyphs, 500 of 1000 units wide.
    const string File =
        "AAEAAAAGAEAAAgAgZ2x5ZgAAAAAAAABsAAAABGhlYWRhEkTNAAAAcAAAADZoaGVhBRYBLgAAAKgAAAAkaG10eAH0AAAAAADMAAAABmxvY2EAAA" +
        "AAAAAA1AAAAAZtYXhwAAMAAQAAANwAAAAgAAAAAAABAAAAAQAAZvCOZF8PPPUACwPoAAAAAAAAAAAAAAAAAAAAAAAAAAAB9APoAAAACAACAAAA" +
        "AAAAAAEAAAMg/zgAAAH0AAAAAAH0AAEAAAAAAAAAAAAAAAAAAAABAfQAAAAAAAAAAAAAAAAAAAABAAAAAgAAAAAAAAAAAAEAAAAAAAAAAAAAAA" +
        "AAAAAA";

    public static byte[] FontFile() => Convert.FromBase64String(File);

    // The width of a character in thousandths of an em, in steps of 5 % and never above what is asked: a word ends where it is printed or a little
    // before. One that reached the next word would take away the space between them (pdf.js).
    public static int Width(double perEm) => (int)Math.Floor(500 * Math.Pow(1.05, Math.Clamp(Math.Floor(Math.Log(perEm / 0.5) / Math.Log(1.05) + 0.001), -22, 18)));

    // The characters used to glyph 1: readers draw nothing, rather than their own sign for a missing glyph.
    public static byte[] GlyphMap(IReadOnlyCollection<char> used)
    {
        var map = new byte[2 * (used.Max() + 1)];
        foreach (var c in used) map[2 * c + 1] = 1;
        return map;
    }

    // Every character used is its own Unicode value (those not used would slow down the opening of the document). A block holds at most 100.
    public static string ToUnicode(IReadOnlyCollection<char> used)
    {
        var s = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n"
            + "/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
        foreach (var block in used.Order().Chunk(100))
        {
            s.Append(CultureInfo.InvariantCulture, $"{block.Length} beginbfchar\n");
            foreach (var c in block) s.Append(CultureInfo.InvariantCulture, $"<{(int)c:X4}> <{(int)c:X4}>\n");
            s.Append("endbfchar\n");
        }
        return s.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n").ToString();
    }

    public static byte[] Compress(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(data);
        return packed.ToArray();
    }
}
