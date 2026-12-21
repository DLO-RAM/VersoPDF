using System.Globalization;
using System.Text;

namespace VersoPdf.Ocr;

// The visible box of a page in its own units, and its rotation (0, 90, 180 or 270, clockwise), as the document says them.
public sealed record PageBox(double X0, double Y0, double X1, double Y1, int Rotate);

// Commands: to draw the words, each font named by the prefix given and its width. Widths, Characters: what those fonts need.
public sealed record OcrContent(string Commands, IReadOnlySet<int> Widths, IReadOnlySet<char> Characters);

// F27: from the words read in the picture of a page to the commands that put them, unseen, where they are on the page.
// Three turns separate the two: the lean of the text (TextAngle), the quarter turns the host gave the picture before reading it, and the page's own
// rotation. Each is undone in turn.
public static class OcrLayout
{
    const int MaxWords = 20_000;
    const int MaxOnOneLine = 100;
    // Parts of an em, close to every common text font.
    const double Tall = 0.72;
    const double Short = 0.50;
    const double Deep = 0.21;
    const string TallLetters = "bdfhijkltß/|\\()[]{}'\"!?&%$€£§@#";
    const string DeepLetters = "gjpqyçQ,;()[]{}|/\\@$§";

    // font: the start of the fonts' names in the page's resources. turns: quarter turns clockwise of the picture before it was read. Null: nothing to write.
    public static OcrContent? Content(OcrPage read, int width, int height, int turns, PageBox box, string font)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(box);
        var place = new Placement(width, height, turns, read.Angle ?? 0, box);
        var s = new Lines(place, font);
        var words = 0;
        foreach (var line in read.Lines)
        {
            var kept = line.Select(w => (Word: w, Text: Clean(w.Text))).Where(w => w.Text.Length > 0 && w.Word is { Width: > 0, Height: > 0 }).ToList();
            if (kept.Count == 0 || words + kept.Count > MaxWords) continue;
            words += kept.Count;
            var sizes = kept.Select(w => w.Word.Height / (Above(w.Text) + Below(w.Text))).Order().ToList();
            var size = sizes[sizes.Count / 2];
            for (var i = 0; i < kept.Count; i++)
            {
                var (word, text) = kept[i];
                var baseline = word.Y + word.Height - Below(text) * size;
                var gap = i + 1 < kept.Count ? kept[i + 1].Word.X - word.X - word.Width : size;
                var drawn = Math.Max(word.Width + Math.Min(gap - 0.1 * size, 0), 0.1 * size);
                s.Show(text, word.X, baseline, drawn, size);
                if (i + 1 < kept.Count) s.Show(" ", word.X + drawn, baseline, Math.Max(gap, 0.1 * size), size);
            }
        }
        if (words == 0) return null;
        // Empty glyphs on one level line make a box without height, and MuPDF skips what has an empty box: a space a little lower gives it one.
        if (words <= MaxOnOneLine && read.Lines.Where(l => l.Count > 0).Take(2).Count() == 1)
        {
            var last = read.Lines.First(l => l.Count > 0)[^1];
            s.Show(" ", last.X + last.Width, last.Y + 1.2 * last.Height, 0.2 * last.Height, last.Height);
        }
        return s.End();
    }

    sealed class Lines(Placement place, string font)
    {
        readonly StringBuilder _s = new("/VersoOcr BMC\nq BT 3 Tr\n");
        readonly HashSet<int> _widths = [];
        readonly HashSet<char> _characters = [];

        public void Show(string text, double x, double baseline, double width, double size)
        {
            var (ox, oy) = place.ToPage(x, baseline);
            var (ex, ey) = place.ToPage(x + width, baseline);
            var (tx, ty) = place.ToPage(x, baseline - size);
            var (length, tall) = (double.Hypot(ex - ox, ey - oy), double.Hypot(tx - ox, ty - oy));
            if (length <= 0 || tall <= 0) return;
            var each = InvisibleFont.Width(length / text.Length / tall);
            // The rest of the width, spread between the characters; more than this, and pdf.js sees spaces in the word.
            var apart = Math.Min(length / text.Length - each * tall / 1000, 0.03 * tall);
            _widths.Add(each);
            _s.Append(CultureInfo.InvariantCulture, $"{font}{each} {tall:0.###} Tf {apart:0.####} Tc {(ex - ox) / length:0.#####} {(ey - oy) / length:0.#####} {(tx - ox) / tall:0.#####} {(ty - oy) / tall:0.#####} {ox:0.###} {oy:0.###} Tm <");
            foreach (var c in text)
            {
                _characters.Add(c);
                _s.Append(CultureInfo.InvariantCulture, $"{(int)c:X4}");
            }
            _s.Append("> Tj\n");
        }

        public OcrContent End() => new(_s.Append("ET Q\nEMC\n").ToString(), _widths, _characters);
    }

    static double Above(string text) => text.Any(c => char.IsUpper(c) || char.IsDigit(c) || TallLetters.Contains(c, StringComparison.Ordinal) || c > 0x7f && char.IsLetter(c)) ? Tall : Short;
    static double Below(string text) => text.Any(c => DeepLetters.Contains(c, StringComparison.Ordinal)) ? Deep : 0;

    // Characters only: no control, no lone surrogate.
    static string Clean(string text) => string.Concat(text.EnumerateRunes().Where(r => r.Value != 0xfffd && !Rune.IsControl(r) && !Rune.IsWhiteSpace(r)).Select(r => r.ToString()));

    sealed class Placement(int width, int height, int turns, double angle, PageBox box)
    {
        readonly double _cos = Math.Cos(angle * Math.PI / 180), _sin = Math.Sin(angle * Math.PI / 180);
        readonly double _readWidth = turns % 2 == 0 ? width : height, _readHeight = turns % 2 == 0 ? height : width;

        public (double X, double Y) ToPage(double x, double y)
        {
            // The straightened picture back to the one that was read: turned clockwise by the lean, around the centre.
            var (dx, dy) = (x - _readWidth / 2, y - _readHeight / 2);
            var (u, v) = (_readWidth / 2 + dx * _cos - dy * _sin, _readHeight / 2 + dx * _sin + dy * _cos);
            // Back to the page as it is shown.
            (u, v) = turns switch
            {
                1 => (v, height - u),
                2 => (width - u, height - v),
                3 => (width - v, u),
                _ => (u, v),
            };
            var (right, down) = (u / width, v / height);
            var (w, h) = (box.X1 - box.X0, box.Y1 - box.Y0);
            return box.Rotate switch
            {
                90 => (box.X0 + down * w, box.Y0 + right * h),
                180 => (box.X1 - right * w, box.Y0 + down * h),
                270 => (box.X1 - down * w, box.Y1 - right * h),
                _ => (box.X0 + right * w, box.Y1 - down * h),
            };
        }
    }
}
