using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace VersoPdf.Signatures;

// F32: a signature made in the application, and the name it gets in the Sign menu.
public sealed record SignatureDraft(byte[] Png, string Name);

// F32: a signature made in the application, from strokes drawn on the pad (mouse, pen or finger) or from a typed name in a
// handwriting font of Windows (or of Office, when installed): a PNG with a transparent background, cropped to the ink, drawn at Scale
// times the pad from the recorded points (never a capture of the screen: F7 prints it 5 cm wide). The name is drawn by GDI+ in grey
// levels: TextRenderer (GDI) blends the glyphs' edges with black on a transparent bitmap and writes them opaque.
public static class SignatureDrawing
{
    // Output pixels per logical pixel of the pad; the largest side of an image.
    public const int Scale = 3;
    public const int MaxSide = 2400;

    // Logical pixels of the pad; output pixels for the name.
    public const float PenWidth = 2.4f;
    const float NameEm = 120f;

    static readonly string[] s_preferred = ["Segoe Script", "Brush Script MT", "Freestyle Script", "Lucida Handwriting", "Ink Free", "Segoe Print"];

    static readonly Lazy<IReadOnlyList<string>> s_fonts = new(() =>
    {
        using var installed = new System.Drawing.Text.InstalledFontCollection();
        var names = installed.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. s_preferred.Where(names.Contains)];
    });

    public static Color Black { get; } = Color.FromArgb(0x1a, 0x1a, 0x1a);

    public static Color Blue { get; } = Color.FromArgb(0x1f, 0x3f, 0x8f);

    public static IReadOnlyList<string> HandwritingFonts() => s_fonts.Value;

    // Strokes in pad coordinates (logical pixels). Null without ink.
    public static byte[]? FromStrokes(IReadOnlyList<IReadOnlyList<PointF>> strokes, Color ink)
    {
        ArgumentNullException.ThrowIfNull(strokes);
        var drawn = strokes.Where(s => s.Count > 0).ToList();
        if (drawn.Count == 0) return null;
        var all = drawn.SelectMany(s => s).ToList();
        var half = PenWidth / 2;
        var bounds = RectangleF.FromLTRB(all.Min(p => p.X) - half, all.Min(p => p.Y) - half, all.Max(p => p.X) + half, all.Max(p => p.Y) + half);
        return Draw(bounds, Scale, PenWidth * 2, g =>
        {
            using var pen = new Pen(ink, PenWidth) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            using var brush = new SolidBrush(ink);
            foreach (var stroke in drawn)
            {
                if (stroke.Count == 1)
                    g.FillEllipse(brush, stroke[0].X - half, stroke[0].Y - half, PenWidth, PenWidth);
                else if (stroke.Count == 2)
                    g.DrawLine(pen, stroke[0], stroke[1]);
                else
                    g.DrawCurve(pen, [.. stroke], 0.5f);
            }
        });
    }

    // Null for a blank name, or a font that is not installed.
    public static byte[]? FromName(string name, string fontFamily, Color ink)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(fontFamily);
        var text = name.Trim();
        if (text.Length == 0) return null;
        FontFamily family;
        try
        {
            family = new FontFamily(fontFamily);
        }
        catch (ArgumentException)
        {
            return null;
        }
        using (family)
        {
            // The outline gives the extent; the glyphs are drawn by the text rasterizer, in grey levels: a filled path shows seams where
            // the pieces of a script font's strokes meet.
            using var path = new GraphicsPath();
            path.AddString(text, family, (int)FontStyle.Regular, NameEm, PointF.Empty, StringFormat.GenericTypographic);
            var bounds = path.GetBounds();
            if (bounds.Width <= 0 || bounds.Height <= 0) return null;
            using var font = new Font(family, NameEm, FontStyle.Regular, GraphicsUnit.Pixel);
            return Draw(bounds, 1, NameEm / 10, g =>
            {
                using var brush = new SolidBrush(ink);
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.DrawString(text, font, brush, PointF.Empty, StringFormat.GenericTypographic);
            });
        }
    }

    // bounds: the ink, in drawing units; scale: output pixels per unit; margin: in units, around the ink. Shrunk to MaxSide.
    static byte[] Draw(RectangleF bounds, float scale, float margin, Action<Graphics> paint)
    {
        var area = RectangleF.Inflate(bounds, margin, margin);
        var factor = Math.Min(scale, MaxSide / Math.Max(area.Width, area.Height));
        var width = Math.Max(1, (int)Math.Ceiling(area.Width * factor));
        var height = Math.Max(1, (int)Math.Ceiling(area.Height * factor));
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.ScaleTransform(factor, factor);
            g.TranslateTransform(-area.X, -area.Y);
            paint(g);
        }
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }
}
