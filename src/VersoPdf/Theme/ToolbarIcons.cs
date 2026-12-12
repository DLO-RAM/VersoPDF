using System.Drawing.Drawing2D;

namespace VersoPdf.Theme;

// F18: the mockup's Sign and Flatten icons, drawn at the device size (no image file, sharp at every DPI).
// Paths on a 20 x 20 grid, stroke 1.6, round caps and joins, as in the mockup's SVG.
public static class ToolbarIcons
{
    // M3 14 c2-4 3-8 5-8 s-1 8 1 8 2-4 4-4 1 3 4 3 (smooth curves made explicit).
    static readonly PointF[] s_sign =
    [
        new(3, 14), new(5, 10), new(6, 6), new(8, 6),
        new(10, 6), new(7, 14), new(9, 14),
        new(11, 14), new(11, 10), new(13, 10),
        new(15, 10), new(14, 13), new(17, 13),
    ];

    // M5 3 h7 l3 3 v11 H5 z, and the folded corner M12 3 v3 h3.
    static readonly PointF[] s_page = [new(5, 3), new(12, 3), new(15, 6), new(15, 17), new(5, 17)];
    static readonly PointF[] s_corner = [new(12, 3), new(12, 6), new(15, 6)];

    public static Bitmap Sign(int size, Color color) => Draw(size, color, path => path.AddBeziers(s_sign));

    public static Bitmap Flatten(int size, Color color) => Draw(size, color, path =>
    {
        path.AddPolygon(s_page);
        path.StartFigure();
        path.AddLines(s_corner);
    });

    static Bitmap Draw(int size, Color color, Action<GraphicsPath> shape)
    {
        var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        using var path = new GraphicsPath();
        shape(path);
        using var scale = new Matrix();
        scale.Scale(size / 20f, size / 20f);
        path.Transform(scale);
        using var pen = new Pen(color, 1.6f * size / 20f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawPath(pen, path);
        return bitmap;
    }
}
