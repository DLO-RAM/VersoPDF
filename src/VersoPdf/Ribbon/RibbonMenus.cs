using System.Windows.Forms.Layout;
using VersoPdf.Localization;
using VersoPdf.Resilience;
using VersoPdf.Theme;
using VersoPdf.Windowing;

namespace VersoPdf.Ribbon;

// F29: a drop-down of the ribbon, whose items are placed by Arrange and draw themselves. Rounded by Windows 11, as the other menus (F18).
abstract class RibbonDropDown : ToolStripDropDown
{
    Placer? _placer;

    protected RibbonDropDown()
    {
        BackColor = Back;
        AutoSize = false;
        DropShadowEnabled = true;
        Padding = Padding.Empty;
        Renderer = new RibbonNoRenderer();
    }

    public static Color Back => Graphite.Pick(Graphite.MenuSurface, SystemColors.Menu);

    public override LayoutEngine LayoutEngine => _placer ??= new Placer();

    protected abstract void Arrange();

    // The size its items need, at the scaling of the screen it is on: known once its window exists, that of the first screen before.
    protected abstract Size Measure();

    public int Scaled(int logical) => LogicalToDeviceUnits(logical);

    protected void Place(ToolStripItem item, Rectangle bounds)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.AutoSize = false;
        item.Margin = Padding.Empty;
        if (item.Size != bounds.Size) item.Size = bounds.Size;
        SetItemLocation(item, bounds.Location);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Size = Measure();
        if (!Graphite.Applied) return;
        var failed = NativeWindows.UseRoundedPopup(Handle, Graphite.ToColorRef(Graphite.MenuBorder));
        if (failed.Count > 0) Log.Write("ribbon menu corners not set: " + string.Join(", ", failed));
    }

    sealed class Placer : LayoutEngine
    {
        bool _arranging;

        public override bool Layout(object container, LayoutEventArgs layoutEventArgs)
        {
            if (_arranging || container is not RibbonDropDown { IsDisposed: false } menu) return false;
            _arranging = true;
            try
            {
                menu.Arrange();
            }
            finally
            {
                _arranging = false;
            }
            return false;
        }
    }
}

// A line of a menu: an icon or a check mark, the label, and at the right its shortcut or a hint.
sealed class RibbonMenuItem : ToolStripButton
{
    readonly string _icon;
    readonly string _right;

    public RibbonMenuItem(string id, string icon, string label, string right)
    {
        Name = id;
        _icon = icon;
        _right = right;
        Text = label;
        AccessibleName = label;
        AccessibleRole = AccessibleRole.MenuItem;
        ToolTipText = "";
    }

    // A setting: the check mark shows only when it is on.
    internal bool IsSetting { get; init; }

    public int NeededWidth(Control menu) => menu.LogicalToDeviceUnits(9 + 17 + 11 + 12) + RibbonPainter.TextWidth(Text ?? "", RibbonPainter.Font(menu, 13f))
        + (_right.Length > 0 ? menu.LogicalToDeviceUnits(26) + RibbonPainter.TextWidth(_right, RibbonPainter.Font(menu, 12f)) : 0);

    protected override void OnPaint(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (Owner is not { } menu) return;
        int Scaled(int logical) => menu.LogicalToDeviceUnits(logical);
        if (Enabled && (Selected || Pressed)) RibbonPainter.FillRounded(e.Graphics, new Rectangle(Point.Empty, Size), Scaled(5), RibbonPainter.Hover);
        var ink = Enabled ? Graphite.Pick(Graphite.Text, SystemColors.MenuText) : RibbonPainter.Disabled;
        var side = Scaled(17);
        if (!IsSetting || Checked)
            RibbonIcons.Draw(e.Graphics, _icon, new Rectangle(Scaled(9), (Height - side) / 2, side, side), IsSetting ? RibbonPainter.Accent : ink, Enabled ? RibbonPainter.Accent : ink, 1.6f);
        var left = Scaled(9 + 17 + 11);
        TextRenderer.DrawText(e.Graphics, Text, RibbonPainter.Font(menu, 13f), new Rectangle(left, 0, Width - left, Height), ink, RibbonPainter.OneLine | TextFormatFlags.VerticalCenter);
        if (_right.Length > 0)
            TextRenderer.DrawText(e.Graphics, _right, RibbonPainter.Font(menu, 12f), new Rectangle(0, 0, Width - Scaled(12), Height), RibbonPainter.Muted,
                RibbonPainter.OneLine | TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
    }
}

// A recent file: its name, and its folder below.
sealed class RibbonRecentItem : ToolStripButton
{
    readonly string _folder;

    public RibbonRecentItem(int index, string name, string folder)
    {
        Name = "recent:" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Text = name;
        AccessibleName = name;
        AccessibleDescription = folder;
        AccessibleRole = AccessibleRole.MenuItem;
        ToolTipText = "";
        _folder = folder;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (Owner is not { } menu) return;
        int Scaled(int logical) => menu.LogicalToDeviceUnits(logical);
        if (Enabled && (Selected || Pressed)) RibbonPainter.FillRounded(e.Graphics, new Rectangle(Point.Empty, Size), Scaled(5), RibbonPainter.Hover);
        const TextFormatFlags flags = RibbonPainter.OneLine | TextFormatFlags.VerticalCenter;
        var width = Width - 2 * Scaled(10);
        var middle = Height / 2;
        TextRenderer.DrawText(e.Graphics, Text, RibbonPainter.Font(menu, 13f), new Rectangle(Scaled(10), middle - Scaled(19), width, Scaled(20)), Graphite.Pick(Graphite.Text, SystemColors.MenuText), flags | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(e.Graphics, _folder, RibbonPainter.Font(menu, 11.5f), new Rectangle(Scaled(10), middle, width, Scaled(18)), RibbonPainter.Muted, flags | TextFormatFlags.PathEllipsis);
    }
}

// The File menu of the ribbon: the commands at the left, the recent files at the right.
sealed class RibbonFileMenu : RibbonDropDown
{
    const string Line = "-";
    const int RecentWidth = 300;
    const int Edge = 6;
    const int Row = 32;
    const int LowRow = 26;
    const int LineRow = 11;
    const int RecentRow = 44;
    const int RecentTop = 30;

    // "-" is a line; a setting has its check mark.
    static readonly string[] s_rows =
        ["open", "reload", Line, "save", "saveAs", "flatten", "print", Line, "properties", "closeTab", Line, "restoreSession", "register", "unregister", "about", Line, "exit"];

    const string ClearRecent = "clearRecent"; // beside the title of the recent files

    public static IEnumerable<string> Commands => [.. s_rows.Where(r => r != Line), ClearRecent];

    readonly List<(ToolStripItem? Item, int Height)> _left = [];
    readonly List<RibbonRecentItem> _recent = [];
    readonly RibbonMenuItem? _clear;
    readonly List<int> _lines = [];
    int _split;

    // room: the height of the screen, device pixels; a low one gets closer rows, and fewer recent files.
    public RibbonFileMenu(IRibbonHost host, IReadOnlyList<(string Name, string Folder)> recent, Action<int> openRecent, int room = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(recent);
        int HeightWith(int row) => 2 * Scaled(Edge) + s_rows.Sum(r => Scaled(r == Line ? LineRow : row));
        var rowHeight = HeightWith(Row) <= room ? Row : LowRow;
        var height = Math.Max(HeightWith(rowHeight), Math.Min(room, 2 * Scaled(Edge) + Scaled(RecentTop) + Scaled(RecentRow) * recent.Count));
        var recentShown = Math.Min(recent.Count, (height - 2 * Scaled(Edge) - Scaled(RecentTop)) / Scaled(RecentRow));
        foreach (var row in s_rows)
        {
            if (row == Line)
            {
                _left.Add((null, LineRow));
                continue;
            }
            var command = RibbonCommands.Get(row);
            var state = host.StateOf(row);
            var item = new RibbonMenuItem(row, command.Icon, LabelOf(command), command.Shortcut?.Invoke() ?? "") { IsSetting = row == "restoreSession", Enabled = state.Enabled, Checked = state.On };
            item.Click += (_, _) => host.Run(row);
            _left.Add((item, rowHeight));
            Items.Add(item);
        }
        for (var i = 0; i < recentShown; i++)
        {
            var index = i;
            var item = new RibbonRecentItem(i, recent[i].Name, recent[i].Folder);
            item.Click += (_, _) => openRecent(index);
            _recent.Add(item);
            Items.Add(item);
        }
        if (_recent.Count > 0)
        {
            _clear = new RibbonMenuItem(ClearRecent, RibbonCommands.Get(ClearRecent).Icon, Strings.RibbonFileClearRecent, "") { AccessibleName = Strings.RibbonClearRecent };
            _clear.Click += (_, _) => host.Run(ClearRecent);
            Items.Add(_clear);
        }
        Size = Measure();
    }

    protected override Size Measure()
    {
        _split = Scaled(Edge) + _left.Max(l => (l.Item as RibbonMenuItem)?.NeededWidth(this) ?? 0) + Scaled(6);
        var rows = _left.Sum(l => Scaled(l.Height));
        var recent = _recent.Count == 0 ? 0 : Scaled(RecentTop) + Scaled(RecentRow) * _recent.Count;
        return new Size(_split + Scaled(RecentWidth), 2 * Scaled(Edge) + Math.Max(rows, recent));
    }

    static string LabelOf(RibbonCommand command) => command.Id switch
    {
        "open" => Strings.RibbonFileOpen,
        "saveAs" => Strings.RibbonFileSaveAs,
        "flatten" => Strings.RibbonFileFlatten,
        "print" => Strings.RibbonFilePrint,
        _ => command.Label(),
    };

    protected override void Arrange()
    {
        _lines.Clear();
        var y = Scaled(Edge);
        foreach (var (item, height) in _left)
        {
            if (item is null)
                _lines.Add(y + Scaled(height) / 2);
            else
                Place(item, new Rectangle(Scaled(Edge), y, _split - Scaled(Edge) - Scaled(6), Scaled(height)));
            y += Scaled(height);
        }
        if (_clear is not null)
        {
            var width = _clear.NeededWidth(this);
            Place(_clear, new Rectangle(Width - Scaled(Edge) - width, Scaled(Edge), width, Scaled(RecentTop - 3)));
        }
        y = Scaled(Edge) + Scaled(RecentTop);
        foreach (var item in _recent)
        {
            Place(item, new Rectangle(_split + Scaled(6), y, Width - _split - Scaled(6 + Edge), Scaled(RecentRow)));
            y += Scaled(RecentRow);
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        e.Graphics.Clear(BackColor);
        using var pen = new Pen(RibbonPainter.Hover);
        foreach (var y in _lines) e.Graphics.DrawLine(pen, Scaled(Edge + 8), y, _split - Scaled(14), y);
        e.Graphics.DrawLine(pen, _split, Scaled(Edge), _split, Height - Scaled(Edge));
        var left = _split + Scaled(16);
        TextRenderer.DrawText(e.Graphics, Strings.RibbonFileRecent, RibbonPainter.Font(this, 12f, bold: true), new Rectangle(left, Scaled(Edge), Width - left, Scaled(28)), RibbonPainter.Muted,
            RibbonPainter.OneLine | TextFormatFlags.VerticalCenter);
        if (_recent.Count == 0)
            TextRenderer.DrawText(e.Graphics, Strings.RibbonFileNoRecent, RibbonPainter.Font(this, 13f), new Rectangle(left, Scaled(Edge + 30), Width - left, Scaled(28)), RibbonPainter.Muted,
                RibbonPainter.OneLine | TextFormatFlags.VerticalCenter);
    }
}

// The colours of the tool in one row, when the ribbon has no room for its options.
sealed class RibbonColorMenu : RibbonDropDown
{
    readonly List<ToolStripItem> _row = [];

    public RibbonColorMenu(RibbonOptions options, Action<Color> choose, Action other)
    {
        ArgumentNullException.ThrowIfNull(options);
        for (var i = 0; i < options.Colors.Count; i++)
        {
            var color = options.Colors[i];
            var item = new RibbonMenuColor($"{Strings.RibbonColor} {i + 1}", color, RibbonBody.Same(color, options.Current));
            item.Click += (_, _) => choose(color);
            _row.Add(item);
        }
        if (options.AnyColor)
        {
            var item = new RibbonMenuItem("colourAny", "plus", Strings.RibbonOtherColor, "");
            item.Click += (_, _) => BeginInvoke(other);
            _row.Add(item);
        }
        Items.AddRange([.. _row]);
        Size = Measure();
    }

    protected override Size Measure() => new(2 * Scaled(8) + _row.Sum(WidthOf), Scaled(48));

    int WidthOf(ToolStripItem item) => item is RibbonMenuItem text ? text.NeededWidth(this) : Scaled(34);

    protected override void Arrange()
    {
        var x = Scaled(8);
        foreach (var item in _row)
        {
            Place(item, new Rectangle(x, Scaled(8), WidthOf(item), Scaled(32)));
            x += WidthOf(item);
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        e.Graphics.Clear(BackColor);
    }
}

sealed class RibbonMenuColor : ToolStripButton
{
    readonly Color _color;
    readonly bool _current;

    public RibbonMenuColor(string name, Color color, bool current)
    {
        Text = name;
        AccessibleName = name;
        ToolTipText = "";
        _color = color;
        _current = current;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var side = Height * 5 / 8;
        var r = new Rectangle((Width - side) / 2, (Height - side) / 2, side, side);
        using var brush = new SolidBrush(_color);
        e.Graphics.FillEllipse(brush, r);
        if (!_current && !Selected) return;
        using var ring = new Pen(_current ? RibbonPainter.Bright : RibbonPainter.Muted, Math.Max(1f, Height / 16f));
        var gap = Math.Max(2, Height / 10);
        e.Graphics.DrawEllipse(ring, r.X - gap, r.Y - gap, side + 2 * gap, side + 2 * gap);
    }
}
