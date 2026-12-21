using VersoPdf.Windowing;

namespace VersoPdf.Theme;

// The application's own dialogs (F19) in Graphite (F18), with the font of the menus; Windows colours in high contrast.
public class GraphiteDialog : Form
{
    public GraphiteDialog()
    {
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ShowIcon = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        BackColor = Graphite.Pick(Graphite.PdfBar, SystemColors.Control);
        ForeColor = Graphite.Pick(Graphite.Text, SystemColors.ControlText);
        if (Graphite.Applied) Font = new Font(GraphiteRenderer.MenuFamily, 9f);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (Graphite.Applied)
            _ = NativeWindows.UseDarkTitleBar(Handle, Graphite.ToColorRef(Graphite.Title), Graphite.ToColorRef(Graphite.TitleText), Graphite.ToColorRef(Graphite.Separator));
    }

    // Banner, error panel and dialog buttons (F18); standard buttons in high contrast.
    public static Button ThemedButton(string text) => Themed(new Button(), text);

    public static Button Themed(Button b, string text)
    {
        ArgumentNullException.ThrowIfNull(b);
        b.Text = text;
        b.AutoSize = true;
        if (!Graphite.Applied) return b;
        b.BackColor = Graphite.Hover;
        b.ForeColor = Graphite.Text;
        GraphiteButtons.Attach(b);
        return b;
    }

    // An item of a dialog's owner-drawn list: a rounded Hover rectangle when selected, the text, and a detail (Muted, right-aligned)
    // when given; no dotted focus rectangle (the selection shows where the keyboard is).
    public static void DrawListItem(DrawItemEventArgs e, string text, string? detail = null)
    {
        ArgumentNullException.ThrowIfNull(e);
        var selected = (e.State & DrawItemState.Selected) != 0;
        var control = e.Graphics;
        var back = Graphite.Pick(Graphite.Field, SystemColors.Window);
        using (var brush = new SolidBrush(back)) control.FillRectangle(brush, e.Bounds);
        var inset = Math.Max(1, e.Bounds.Height / 10);
        var r = Rectangle.Inflate(e.Bounds, -inset, -inset / 2);
        if (selected)
        {
            if (Graphite.Applied)
            {
                var smoothing = control.SmoothingMode;
                control.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using var path = GraphiteRenderer.Rounded(r, Graphite.Radius * e.Bounds.Height / 30);
                using var brush = new SolidBrush(Graphite.Hover);
                control.FillPath(brush, path);
                control.SmoothingMode = smoothing;
            }
            else
                control.FillRectangle(SystemBrushes.Highlight, e.Bounds);
        }
        var textColor = Graphite.Pick(Graphite.Text, selected ? SystemColors.HighlightText : SystemColors.WindowText);
        var pad = e.Bounds.Height / 3;
        var area = new Rectangle(r.X + pad, r.Y, r.Width - 2 * pad, r.Height);
        const TextFormatFlags Flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        var font = e.Font ?? Control.DefaultFont;
        if (detail is not null)
        {
            var detailColor = Graphite.Pick(Graphite.Muted, selected ? SystemColors.HighlightText : SystemColors.GrayText);
            var width = TextRenderer.MeasureText(detail, font, Size.Empty, Flags).Width;
            TextRenderer.DrawText(control, detail, font, area, detailColor, Flags | TextFormatFlags.Right);
            area.Width = Math.Max(0, area.Width - width - pad);
        }
        TextRenderer.DrawText(control, text, font, area, textColor, Flags | TextFormatFlags.Left);
        if (!Graphite.Applied && (e.State & DrawItemState.Focus) != 0) e.DrawFocusRectangle();
    }
}
