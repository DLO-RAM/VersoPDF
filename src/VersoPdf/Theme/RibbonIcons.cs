using System.Drawing.Drawing2D;
using System.Globalization;

namespace VersoPdf.Theme;

// F29: the icons of the ribbon, drawn at the device size from paths (no image file, sharp at every DPI). On a 24 x 24 grid, round caps and joins.
// Written as SVG path data: plain, then "a:" in the accent colour, or "f:" filled with it.
public static class RibbonIcons
{
    const float Grid = 24f;

    static readonly Dictionary<string, string[]> s_icons = new(StringComparer.Ordinal)
    {
        ["open"] = ["M3.5 18.3V6.2A1.4 1.4 0 0 1 4.9 4.8h4.2l2 2.3h6.8a1.4 1.4 0 0 1 1.4 1.4v1.7", "a:M3.7 19l2.5-7.6a1.3 1.3 0 0 1 1.2-.9h12.9a.9.9 0 0 1 .9 1.2l-2.1 6.4a1.3 1.3 0 0 1-1.2.9z"],
        ["save"] = ["M5 4h11.2L20 7.8V19a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V5a1 1 0 0 1 1-1z", "a:M8 4.2V9h7V4.2M7.5 19.8v-6h9v6"],
        ["saveAs"] = ["M11 20H5a1 1 0 0 1-1-1V5a1 1 0 0 1 1-1h11.2L20 7.8v2.4M8 4.2V9h7V4.2", "a:M13.6 20.6l.7-2.9 5.2-5.2 2.2 2.2-5.2 5.2z"],
        ["print"] = ["M7 9V4h10v5M7 17H5a1.5 1.5 0 0 1-1.5-1.5v-5A1.5 1.5 0 0 1 5 9h14a1.5 1.5 0 0 1 1.5 1.5v5A1.5 1.5 0 0 1 19 17h-2", "a:M7 13.5h10v7H7z"],
        ["select"] = ["M6.5 4l11.8 8.4-5.4.9-3 4.7z", "a:M13.2 13.6l3.3 5.6"],
        ["hand"] = ["M8 12.5V6.3a1.35 1.35 0 0 1 2.7 0V11M10.7 10.8V5a1.35 1.35 0 0 1 2.7 0v6M13.4 11V6.3a1.35 1.35 0 0 1 2.7 0V12M16.1 11.6V8.8a1.35 1.35 0 0 1 2.7 0v5.4c0 3.8-2.4 6.4-6 6.4-2.9 0-4.4-1.3-5.7-3.6l-2.3-4a1.35 1.35 0 0 1 2.3-1.4L8 13.2"],
        ["find"] = ["M10.5 17a6.5 6.5 0 1 0 0-13 6.5 6.5 0 0 0 0 13z", "a:M15.3 15.3l5 5"],
        ["highlight"] = ["M9.2 12.7l7.4-8.2 3.4 3.1-7.4 8.2zM9.2 12.7L7.8 16l1.5 1.4 3.3-1.6", "a:M4 20.8h16"],
        ["text"] = ["M5.5 7.2V4.6h13v2.6M12 4.6V19", "a:M9 19.2h6"],
        ["draw"] = ["M5.2 14.6L15.4 4.4a1.7 1.7 0 0 1 2.4 0l1 1a1.7 1.7 0 0 1 0 2.4L8.6 18l-4.3 1z", "a:M12 20.6c1.8-1.7 2.9-1.7 3.8-.3.9 1.3 2.3 1.1 4.6-.6"],
        ["image"] = ["M4.7 5h14.6a1.2 1.2 0 0 1 1.2 1.2v11.6a1.2 1.2 0 0 1-1.2 1.2H4.7a1.2 1.2 0 0 1-1.2-1.2V6.2A1.2 1.2 0 0 1 4.7 5zM15.5 10.3a1.2 1.2 0 1 0 0-2.4 1.2 1.2 0 0 0 0 2.4z", "a:M3.8 17.2l5.2-5 4 3.8 2.6-2.3 4.7 4"],
        ["edit"] = ["M4 7V5h10.5v2M9.2 5v12.5M7.2 17.5h4", "a:M13.4 20l.7-2.9 5.6-5.6 2.2 2.2-5.6 5.6z"],
        ["ocr"] = ["M4 8.2V5a1 1 0 0 1 1-1h3.2M15.8 4H19a1 1 0 0 1 1 1v3.2M20 15.8V19a1 1 0 0 1-1 1h-3.2M8.2 20H5a1 1 0 0 1-1-1v-3.2", "a:M8.3 9.8V8.3h7.4v1.5M12 8.3v7.7M10.5 16h3"],
        ["comment"] = ["M5 4.5h14A1.5 1.5 0 0 1 20.5 6v9a1.5 1.5 0 0 1-1.5 1.5h-6.8L7.8 20v-3.5H5A1.5 1.5 0 0 1 3.5 15V6A1.5 1.5 0 0 1 5 4.5z", "a:M8 9h8M8 12.3h5"],
        ["eye"] = ["M2.8 12S6.2 5.8 12 5.8 21.2 12 21.2 12 17.8 18.2 12 18.2 2.8 12 2.8 12z", "a:M12 14.7a2.7 2.7 0 1 0 0-5.4 2.7 2.7 0 0 0 0 5.4z"],
        ["sign"] = ["M3.5 15.5C5.6 11 7.2 5 9.5 5c2.1 0 .2 10.5 2 10.5 1.5 0 2-4.2 3.7-4.2 1.5 0 .7 3 2 3 .9 0 1.5-.8 3.3-1.4", "a:M4 20h16"],
        ["signs"] = ["M3.5 9.5C5 6.5 6 3.5 7.5 3.5c1.5 0 .2 6 1.5 6 1 0 1.4-2.4 2.6-2.4 1 0 .5 1.7 1.4 1.7M4 14h16", "a:M4 18h10"],
        ["redact"] = ["M6 3.5h8.3L19 8.2v12.3H6zM14.3 3.5v4.7H19M8.7 17.3h4.6", "f:M8.7 11.3h7.6v2.6H8.7z"],
        ["lock"] = ["M6.5 10.5h11a1 1 0 0 1 1 1V19a1 1 0 0 1-1 1h-11a1 1 0 0 1-1-1v-7.5a1 1 0 0 1 1-1zM8.4 10.5V7.8a3.6 3.6 0 0 1 7.2 0v2.7", "a:M12 14v2.6"],
        ["flatten"] = ["M4.2 12.3l7.8 3.9 7.8-3.9M4.2 16.3l7.8 3.9 7.8-3.9", "a:M12 4l7.8 3.9L12 11.8 4.2 7.9z"],
        ["insert"] = ["M11 20.5H6v-17h8.3L19 8.2v3M14.3 3.5v4.7H19", "a:M17 14.3v6.4M13.8 17.5h6.4"],
        ["del"] = ["M5 6.8h14M9.5 6.8V4.5h5v2.3M6.7 6.8l.9 12.2a1.2 1.2 0 0 0 1.2 1.1h6.4a1.2 1.2 0 0 0 1.2-1.1l.9-12.2", "a:M10.3 10.5v6M13.7 10.5v6"],
        ["rotL"] = ["M9 10.5h10.5v10H9z", "a:M13.5 5H9.2a4.7 4.7 0 0 0-4.7 4.7v4.5M2.2 12l2.3 2.5L6.8 12"],
        ["rotR"] = ["M4.5 10.5H15v10H4.5z", "a:M10.5 5h4.3a4.7 4.7 0 0 1 4.7 4.7v4.5M17.2 12l2.3 2.5 2.3-2.5"],
        ["copy"] = ["M8.5 8.5h11v12h-11z", "a:M5.5 15.5h-1v-12h11v2"],
        ["cut"] = ["M6.5 4l9.3 12.3M17.5 4L8.2 16.3", "a:M6.3 20a2.3 2.3 0 1 0 0-4.6 2.3 2.3 0 0 0 0 4.6zM17.7 20a2.3 2.3 0 1 0 0-4.6 2.3 2.3 0 0 0 0 4.6z"],
        ["paste"] = ["M8 5.5H5.5v15h6M16 5.5h2.5V9M8.5 3.5h7v4h-7z", "a:M12 11.5h7.5v9H12z"],
        ["export"] = ["M13 20.5H6v-17h8.3L19 8.2v3.3M14.3 3.5v4.7H19", "a:M12.5 16.5h8M17.5 13.3l3.2 3.2-3.2 3.2"],
        ["combine"] = ["M3.5 4h7.5v9.5H3.5zM13 4h7.5v9.5H13z", "a:M7.2 16v1.5a2 2 0 0 0 2 2h5.6a2 2 0 0 0 2-2V16M12 19.5V22"],
        ["pages"] = ["M4 4h6.5v7H4zM13.5 4H20v7h-6.5zM4 14h6.5v6.5H4z", "a:M13.5 14H20v6.5h-6.5z"],
        ["outline"] = ["M9 6.5h11M12 12h8M12 17.5h8", "a:M4.2 6.5h.6M7.2 12h.6M7.2 17.5h.6"],
        ["attach"] = ["M19.5 11.5l-7.6 7.6a4.7 4.7 0 0 1-6.7-6.7l8-8a3.1 3.1 0 0 1 4.5 4.5l-7.9 7.8a1.6 1.6 0 0 1-2.2-2.2l7-7"],
        ["layers"] = ["M4.2 13.3l7.8 3.9 7.8-3.9", "a:M12 5l7.8 3.9L12 12.8 4.2 8.9z"],
        ["single"] = ["M6.5 3.5h11v17h-11z", "a:M9.5 8h5M9.5 11h5"],
        ["cont"] = ["M6 2.5V8h12V2.5M6 21.5V16h12v5.5", "a:M9.5 12h5"],
        ["horiz"] = ["M2.5 6H8v12H2.5M21.5 6H16v12h5.5", "a:M12 9.5v5"],
        ["wrap"] = ["M4 4h7v7H4zM13.5 4h7v7h-7zM4 13.5h7v7H4z", "a:M13.5 13.5h7v7h-7z"],
        ["one"] = ["M7 4h10v16H7z"],
        ["odd"] = ["M3 5h8.7v14H3zM12.3 5H21v14h-8.7z", "a:M7.3 9.5v5"],
        ["even"] = ["M3 5h8.7v14H3zM12.3 5H21v14h-8.7z", "a:M16.7 9.5v5"],
        ["viewL"] = ["M4.5 12A7.5 7.5 0 1 0 7 6.4", "a:M6.5 2.8v4h4"],
        ["viewR"] = ["M19.5 12A7.5 7.5 0 1 1 17 6.4", "a:M17.5 2.8v4h-4"],
        ["present"] = ["M3.5 4.5h17v11h-17zM12 15.5V20M8.5 20h7", "a:M10.3 7.5l4 2.5-4 2.5z"],
        ["fitW"] = ["M5 4v16M19 4v16", "a:M8 12h8M10 9.7L7.7 12l2.3 2.3M14 9.7l2.3 2.3-2.3 2.3"],
        ["fitP"] = ["M6 3.5h12v17H6z", "a:M12 7v10M9.8 9L12 6.8 14.2 9M9.8 15l2.2 2.2 2.2-2.2"],
        ["undo"] = ["M8.5 5L4.5 9l4 4M4.8 9h9.2a5.5 5.5 0 0 1 0 11h-4"],
        ["redo"] = ["M15.5 5l4 4-4 4M19.2 9H10a5.5 5.5 0 0 0 0 11h4"],
        ["down"] = ["M6 9.5l6 6 6-6"],
        ["up"] = ["M6 14.5l6-6 6 6"],
        ["x"] = ["M5 5l14 14M19 5L5 19"],
        ["check"] = ["M5 12.5l4.5 4.5L19 7.5"],
        ["info"] = ["M12 20.5a8.5 8.5 0 1 0 0-17 8.5 8.5 0 0 0 0 17z", "a:M12 11v5.5M12 7.7v.1"],
        ["first"] = ["M6 5h12", "M6.5 15L12 9.5l5.5 5.5"],
        ["last"] = ["M6 19h12", "M6.5 9L12 14.5 17.5 9"],
        ["prev"] = ["M6 15l6-6 6 6"],
        ["next"] = ["M6 9l6 6 6-6"],
        ["minus"] = ["M6 12h12"],
        ["plus"] = ["M12 6v12M6 12h12"],
        ["exit"] = ["M10 4H5v16h5", "a:M10 12h10M16.5 8.5L20 12l-3.5 3.5"],
    };

    static readonly Dictionary<string, (GraphicsPath Path, char Kind)[]> s_paths = new(StringComparer.Ordinal);

    public static IReadOnlyCollection<string> Names => s_icons.Keys;

    // stroke: in units of the grid.
    public static void Draw(Graphics g, string name, RectangleF bounds, Color color, Color accent, float stroke)
    {
        ArgumentNullException.ThrowIfNull(g);
        var saved = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TranslateTransform(bounds.X, bounds.Y);
        g.ScaleTransform(bounds.Width / Grid, bounds.Height / Grid);
        foreach (var (path, kind) in Paths(name))
        {
            var ink = kind == ' ' ? color : accent;
            if (kind == 'f')
            {
                using var brush = new SolidBrush(ink);
                g.FillPath(brush, path);
            }
            using var pen = new Pen(ink, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawPath(pen, path);
        }
        g.Restore(saved);
    }

    // Parsed at the first drawing of each icon, on the UI thread.
    static (GraphicsPath Path, char Kind)[] Paths(string name)
    {
        if (s_paths.TryGetValue(name, out var parsed)) return parsed;
        parsed = [.. s_icons[name].Select(data => data.Length > 1 && data[1] == ':' ? (SvgPath.Parse(data[2..]), data[0]) : (SvgPath.Parse(data), ' '))];
        s_paths[name] = parsed;
        return parsed;
    }
}

// The path data of SVG used above: M, L, H, V, C, S, A, Z, absolute or relative.
public static class SvgPath
{
    public static GraphicsPath Parse(string data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var path = new GraphicsPath(FillMode.Alternate);
        var at = 0;
        var current = PointF.Empty;
        var start = PointF.Empty;
        var control = PointF.Empty;
        var command = ' ';
        while (Skip(data, ref at))
        {
            if (char.IsAsciiLetter(data[at])) command = data[at++];
            var relative = char.IsAsciiLetterLower(command);
            var origin = relative ? current : PointF.Empty;
            PointF Point() => new(Number(data, ref at) + origin.X, Number(data, ref at) + origin.Y);
            var last = current;
            switch (char.ToUpperInvariant(command))
            {
                case 'M':
                    current = start = Point();
                    path.StartFigure();
                    command = relative ? 'l' : 'L'; // the next points are lines
                    break;
                case 'L':
                    current = Point();
                    path.AddLine(last, current);
                    break;
                case 'H':
                    current = new PointF(Number(data, ref at) + origin.X, current.Y);
                    path.AddLine(last, current);
                    break;
                case 'V':
                    current = new PointF(current.X, Number(data, ref at) + origin.Y);
                    path.AddLine(last, current);
                    break;
                case 'C':
                {
                    var first = Point();
                    control = Point();
                    current = Point();
                    path.AddBezier(last, first, control, current);
                    continue;
                }
                case 'S':
                {
                    var first = new PointF(2 * last.X - control.X, 2 * last.Y - control.Y);
                    control = Point();
                    current = Point();
                    path.AddBezier(last, first, control, current);
                    continue;
                }
                case 'A':
                {
                    var radius = Math.Abs(Number(data, ref at));
                    _ = Number(data, ref at); // the icons have circles only: one radius, no rotation
                    _ = Number(data, ref at);
                    var large = Number(data, ref at) != 0;
                    var sweep = Number(data, ref at) != 0;
                    current = Point();
                    AddArc(path, last, current, radius, large, sweep);
                    break;
                }
                case 'Z':
                    path.CloseFigure();
                    current = start;
                    break;
                default:
                    throw new FormatException($"path command '{command}'");
            }
            control = current;
        }
        return path;
    }

    static void AddArc(GraphicsPath path, PointF from, PointF to, float radius, bool large, bool sweep)
    {
        double dx = to.X - from.X;
        double dy = to.Y - from.Y;
        var chord = Math.Sqrt(dx * dx + dy * dy);
        if (chord == 0) return;
        double r = Math.Max(radius, chord / 2);
        // The centre is on the perpendicular of the chord, on the side that the two flags choose.
        var height = Math.Sqrt(Math.Max(0, r * r - chord * chord / 4)) * (large == sweep ? -1 : 1);
        var cx = (from.X + to.X) / 2.0 - height * dy / chord;
        var cy = (from.Y + to.Y) / 2.0 + height * dx / chord;
        var begin = Math.Atan2(from.Y - cy, from.X - cx) * 180 / Math.PI;
        var angle = Math.Atan2(to.Y - cy, to.X - cx) * 180 / Math.PI - begin;
        if (sweep && angle < 0) angle += 360;
        if (!sweep && angle > 0) angle -= 360;
        path.AddArc((float)(cx - r), (float)(cy - r), (float)(2 * r), (float)(2 * r), (float)begin, (float)angle);
    }

    static bool Skip(string data, ref int at)
    {
        while (at < data.Length && data[at] is ' ' or ',') at++;
        return at < data.Length;
    }

    // "1.5-.2" is two numbers, "0 0 1" three.
    static float Number(string data, ref int at)
    {
        _ = Skip(data, ref at);
        var from = at;
        if (at < data.Length && data[at] is '-' or '+') at++;
        var dot = false;
        while (at < data.Length && (char.IsAsciiDigit(data[at]) || data[at] == '.' && !dot))
        {
            dot |= data[at] == '.';
            at++;
        }
        return float.Parse(data.AsSpan(from, at - from), NumberStyles.Float, CultureInfo.InvariantCulture);
    }
}
