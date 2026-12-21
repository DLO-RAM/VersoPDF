using System.Drawing.Drawing2D;
using VersoPdf.Theme;

namespace VersoPdf.Ribbon;

// The strips and menus of the ribbon draw everything themselves: no border nor background of Windows.
sealed class RibbonNoRenderer : ToolStripRenderer;

// F29: colours, fonts and shapes of the ribbon; Windows' own colours in high contrast (F18).
static class RibbonPainter
{
    public const TextFormatFlags OneLine = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    public static Color Bar => Graphite.Pick(Graphite.Bar, SystemColors.Control);
    public static Color Card => Graphite.Pick(Graphite.PdfBar, SystemColors.Control);
    public static Color Line => Graphite.Pick(Graphite.Separator, SystemColors.ControlDark);
    public static Color Text => Graphite.Pick(Graphite.BarText, SystemColors.ControlText);
    public static Color Bright => Graphite.Pick(Graphite.TabActiveText, SystemColors.ControlText);
    public static Color Muted => Graphite.Pick(Graphite.Muted, SystemColors.ControlText);
    public static Color Accent => Graphite.Pick(Graphite.Accent, SystemColors.Highlight);
    public static Color Hover => Graphite.Pick(Graphite.Hover, SystemColors.ControlLight);
    public static Color Disabled => Graphite.Pick(Graphite.RibbonDisabled, SystemColors.GrayText);

    static readonly Dictionary<(int Size, bool Bold), Font> s_fonts = [];

    // pixels: at 96 DPI.
    public static Font Font(Control control, float pixels, bool bold = false)
    {
        var size = (int)Math.Round(pixels * control.DeviceDpi / 96f * 4);
        if (!s_fonts.TryGetValue((size, bold), out var font))
        {
            font = new Font(GraphiteRenderer.MenuFamily, size / 4f, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            s_fonts[(size, bold)] = font;
        }
        return font;
    }

    public static int TextWidth(string text, Font font) => TextRenderer.MeasureText(text, font, Size.Empty, OneLine).Width;

    public static void FillRounded(Graphics g, Rectangle r, int radius, Color fill, Color? border = null)
    {
        if (r.Width <= 1 || r.Height <= 1) return;
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = GraphiteRenderer.Rounded(r, Math.Min(radius, Math.Min(r.Width, r.Height) / 2)))
        using (var brush = new SolidBrush(fill))
            g.FillPath(brush, path);
        if (border is { } line)
        {
            using var inner = GraphiteRenderer.Rounded(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), radius);
            using var pen = new Pen(line);
            g.DrawPath(pen, inner);
        }
        g.SmoothingMode = smoothing;
    }

    // The background of an item for its state, then the colours of its icon and text.
    public static (Color Text, Color Accent) Back(Graphics g, ToolStripItem item, Rectangle r, bool on, bool primary, bool dimmed)
    {
        var strip = (RibbonStrip)item.Owner!;
        var hot = item.Enabled && (item.Selected || item.Pressed);
        var radius = strip.Scaled(6);
        if (primary && item.Enabled)
            FillRounded(g, r, radius, hot ? Graphite.Pick(Graphite.AccentHover, SystemColors.HotTrack) : Accent);
        else if (on)
            FillRounded(g, r, radius, hot ? Graphite.Pick(Graphite.RibbonOnHover, SystemColors.ControlLight) : Graphite.Pick(Graphite.RibbonOn, SystemColors.ControlLight), Graphite.Pick(Graphite.RibbonOnBorder, SystemColors.Highlight));
        else if (hot)
            FillRounded(g, r, radius, item.Pressed ? Graphite.Pick(Graphite.RibbonPressed, SystemColors.ControlLight) : Hover);
        // The keyboard is in the ribbon: the item it is on.
        if (item.Selected && strip.ContainsFocus)
        {
            var smoothing = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var ring = GraphiteRenderer.Rounded(new Rectangle(r.X + 1, r.Y + 1, r.Width - 3, r.Height - 3), radius);
            using var pen = new Pen(Accent, strip.Scaled(1));
            g.DrawPath(pen, ring);
            g.SmoothingMode = smoothing;
        }
        if (!item.Enabled || dimmed) return (Disabled, Disabled);
        if (primary)
        {
            var ink = Graphite.Pick(Graphite.AccentText, SystemColors.HighlightText);
            return (ink, ink);
        }
        return on ? (Accent, Accent) : (hot ? Bright : Text, Accent);
    }
}
