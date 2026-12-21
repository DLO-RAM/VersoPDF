using System.Drawing.Drawing2D;
using VersoPdf.Localization;
using VersoPdf.Theme;

namespace VersoPdf.App;

// Owner-drawn tab bar (F2): title, close cross on hover, middle-click closes, tooltip = full path,
// tabs shrink to 80 px, then an overflow button lists every tab. Graphite (F18): rounded top corners, the active tab
// lighter with a 2 px accent line on top.
public sealed class TabStrip : Control
{
    const int MinTabWidth = 80, MaxTabWidth = 220, BarHeight = 30, OverflowWidth = 28, CloseSize = 16;
    const int TopGap = 4;
    const int TabGap = 2;
    const int AccentLine = 2;
    readonly ToolTip _toolTip = new();
    readonly ContextMenuStrip _overflowMenu = new();
    IReadOnlyList<(string Title, string Path)> _tabs = [];
    int _selected = -1, _hover = -1, _first;
    string? _tipShown;

    public TabStrip()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Height = LogicalToDeviceUnits(BarHeight);
        TabStop = false;
        if (Graphite.Applied) GraphiteRenderer.StyleDropDown(_overflowMenu);
    }

    public event EventHandler<int>? TabSelected;
    public event EventHandler<int>? TabCloseRequested;

    public void SetTabs(IReadOnlyList<(string Title, string Path)> tabs, int selected)
    {
        _tabs = tabs;
        _selected = selected;
        Invalidate();
    }

    // Until its window exists, a control has the DPI of the first screen, not of the one it is on.
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Height = LogicalToDeviceUnits(BarHeight);
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Height = LogicalToDeviceUnits(BarHeight);
    }

    // Visible window of tabs (keeps the selected one visible) and their rectangles.
    (List<(int Index, Rectangle Rect)> Visible, Rectangle Overflow) ComputeLayout()
    {
        var overflow = Rectangle.Empty;
        var n = _tabs.Count;
        if (n == 0) return ([], overflow);
        var min = LogicalToDeviceUnits(MinTabWidth);
        var available = Width;
        var fit = Math.Max(1, available / min);
        if (n > fit)
        {
            var ow = LogicalToDeviceUnits(OverflowWidth);
            overflow = new Rectangle(Width - ow, 0, ow, Height);
            available -= ow;
            fit = Math.Max(1, available / min);
            if (_selected >= 0 && _selected < _first) _first = _selected;
            if (_selected >= _first + fit) _first = _selected - fit + 1;
            _first = Math.Clamp(_first, 0, n - fit);
        }
        else
            _first = 0;
        var count = Math.Min(n - _first, fit);
        var width = Math.Clamp(available / count, min, LogicalToDeviceUnits(MaxTabWidth));
        var list = new List<(int, Rectangle)>();
        for (var i = 0; i < count; i++) list.Add((_first + i, new Rectangle(i * width, 0, width, Height)));
        return (list, overflow);
    }

    Rectangle CloseRect(Rectangle tab)
    {
        var s = LogicalToDeviceUnits(CloseSize);
        return new Rectangle(tab.Right - s - LogicalToDeviceUnits(6), tab.Y + (tab.Height - s) / 2, s, s);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var g = e.Graphics;
        g.Clear(Graphite.Pick(Graphite.Title, SystemColors.Control));
        var (visible, overflow) = ComputeLayout();
        foreach (var (i, r) in visible)
        {
            var selected = i == _selected;
            var shape = new Rectangle(r.X + LogicalToDeviceUnits(TabGap), r.Y + LogicalToDeviceUnits(TopGap), r.Width - LogicalToDeviceUnits(TabGap), r.Height - LogicalToDeviceUnits(TopGap));
            FillTab(g, shape, TabColor(selected, i == _hover), selected);
            var foreground = selected ? Graphite.Pick(Graphite.TabActiveText, SystemColors.ControlText) : Graphite.Pick(Graphite.TabText, SystemColors.ControlText);
            var close = CloseRect(r);
            var text = new Rectangle(shape.X + LogicalToDeviceUnits(8), shape.Y, close.X - shape.X - LogicalToDeviceUnits(10), shape.Height);
            TextRenderer.DrawText(g, _tabs[i].Title, Font, text, foreground,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            if (i == _hover || selected) DrawCross(g, close, foreground);
        }
        if (!overflow.IsEmpty) DrawChevron(g, overflow);
    }

    // Graphite, or the Windows colours in high contrast (F18).
    static Color TabColor(bool selected, bool hover)
    {
        if (selected) return Graphite.Pick(Graphite.TabActive, SystemColors.Window);
        return hover ? Graphite.Pick(Graphite.Hover, SystemColors.ControlLight) : Graphite.Pick(Graphite.Tab, SystemColors.Control);
    }

    // Rounded top corners. The active tab: the whole shape in the accent colour, then its body 2 px lower with the same rounded
    // top, which leaves an anti-aliased accent line along the top edge.
    void FillTab(Graphics g, Rectangle shape, Color color, bool accent)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var radius = Math.Min(LogicalToDeviceUnits(Graphite.TabRadius), shape.Height / 2);
        var body = shape;
        if (accent)
        {
            using var outer = GraphiteRenderer.Rounded(shape, radius, bottom: false);
            using var line = new SolidBrush(Graphite.Pick(Graphite.Accent, SystemColors.Highlight));
            g.FillPath(line, outer);
            var inset = LogicalToDeviceUnits(AccentLine);
            body = new Rectangle(shape.X, shape.Y + inset, shape.Width, shape.Height - inset);
        }
        using (var path = GraphiteRenderer.Rounded(body, radius, bottom: false))
        using (var brush = new SolidBrush(color))
            g.FillPath(brush, path);
        g.SmoothingMode = SmoothingMode.Default;
    }

    void DrawCross(Graphics g, Rectangle r, Color color)
    {
        using var pen = new Pen(color, Math.Max(1, LogicalToDeviceUnits(1)));
        var p = r.Width / 4;
        g.DrawLine(pen, r.Left + p, r.Top + p, r.Right - p, r.Bottom - p);
        g.DrawLine(pen, r.Right - p, r.Top + p, r.Left + p, r.Bottom - p);
    }

    void DrawChevron(Graphics g, Rectangle r)
    {
        using var pen = new Pen(Graphite.Pick(Graphite.TabText, SystemColors.ControlText), Math.Max(1, LogicalToDeviceUnits(1)));
        int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, s = LogicalToDeviceUnits(4);
        g.DrawLines(pen, [new Point(cx - s, cy - s / 2), new Point(cx, cy + s / 2), new Point(cx + s, cy - s / 2)]);
    }

    int HitTab(Point p, out bool onClose)
    {
        onClose = false;
        foreach (var (i, r) in ComputeLayout().Visible)
            if (r.Contains(p))
            {
                onClose = CloseRect(r).Contains(p);
                return i;
            }
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseMove(e);
        var hit = HitTab(e.Location, out _);
        if (hit != _hover)
        {
            _hover = hit;
            Invalidate();
        }
        var tip = hit >= 0 ? _tabs[hit].Path : null;
        if (tip != _tipShown)
        {
            _tipShown = tip;
            _toolTip.SetToolTip(this, tip);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = -1;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseUp(e);
        var (_, overflow) = ComputeLayout();
        if (e.Button == MouseButtons.Left && overflow.Contains(e.Location))
        {
            ShowOverflow(overflow);
            return;
        }
        var hit = HitTab(e.Location, out var onClose);
        if (hit < 0) return;
        if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && onClose))
            TabCloseRequested?.Invoke(this, hit);
        else if (e.Button == MouseButtons.Left) TabSelected?.Invoke(this, hit);
    }

    void ShowOverflow(Rectangle at)
    {
        foreach (var old in _overflowMenu.Items.Cast<ToolStripItem>().ToList()) old.Dispose();
        _overflowMenu.Items.Clear();
        for (var i = 0; i < _tabs.Count; i++)
        {
            var index = i;
            // "&" would be read as a mnemonic marker.
            var item = new ToolStripMenuItem(_tabs[i].Title.Replace("&", "&&", StringComparison.Ordinal)) { Checked = i == _selected, ToolTipText = _tabs[i].Path };
            item.Click += (_, _) => TabSelected?.Invoke(this, index);
            _overflowMenu.Items.Add(item);
        }
        _overflowMenu.AccessibleName = Strings.AllTabs;
        _overflowMenu.Show(this, new Point(at.Right, at.Bottom), ToolStripDropDownDirection.BelowLeft);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _toolTip.Dispose();
            _overflowMenu.Dispose();
        }
        base.Dispose(disposing);
    }
}
