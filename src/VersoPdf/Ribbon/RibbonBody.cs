using VersoPdf.Localization;
using VersoPdf.Theme;

namespace VersoPdf.Ribbon;

// F29: the groups of the tab shown: full (icons over labels, the names of the groups below) or on one line. When the window is too narrow, in this
// order: the options of the tool become one button, the labels marked "!" go, the items come closer, the other labels go, and what still does not
// fit is in a menu at the end.
sealed class RibbonBody : RibbonStrip
{
    const int FullCard = 90;
    const int LineCard = 42;
    const int SideMargin = 8;
    const int BottomMargin = 6;
    const int Pad = 4;
    const int GroupPad = 5;
    const int CaptionHeight = 15;
    const int CloseGroupPad = 3;
    // Levels of Measure: 0 everything, 1 the options as one button, 2 without the optional labels, 3 closer, 4 without labels.
    const int CloseLevel = 3;
    const int LastLevel = 4;
    const string OneColor = "colour";

    readonly IRibbonHost _host;
    readonly Dictionary<string, List<Group>> _groups = new(StringComparer.Ordinal);
    readonly RibbonGlyph _more = new("more", "down", Strings.RibbonMore, null, null, 16);
    readonly ToolStripDropDownMenu _moreMenu = new();
    readonly List<RibbonButton> _hidden = [];
    readonly Dictionary<int, int> _fullWidth = [];
    List<Group> _shown = [];
    string _optionsKey = "";
    bool _compact;

    sealed class Group(string caption)
    {
        public string Caption { get; } = caption;
        public List<Cell> Cells { get; } = [];
        public bool Options { get; init; }
        public Rectangle Bounds { get; set; }
        public int Width { get; set; }
    }

    // One item (two for the split button), or small ones above each other.
    sealed record Cell(ToolStripItem[] Items, bool Stacked = false);

    public RibbonBody(IRibbonHost host)
    {
        _host = host;
        _more.Click += (_, _) => ShowMore();
        if (Graphite.Applied) GraphiteRenderer.StyleDropDown(_moreMenu);
    }

    public string Tab { get; private set; } = "";

    // The arrow of Sign: where its menu opens.
    public event EventHandler<Point>? SignMenuRequested;

    public static Color OptionsBack => Graphite.Pick(Graphite.RibbonOptions, SystemColors.Control);

    internal bool Compact
    {
        get => _compact;
        set
        {
            if (_compact == value) return;
            _compact = value;
            PerformLayout();
            Invalidate();
        }
    }

    int CardHeight => Scaled(_compact ? LineCard : FullCard);

    public int NeededHeight => CardHeight + Scaled(BottomMargin);

    public void ShowTab(string id)
    {
        if (Tab == id) return;
        Tab = id;
        _shown = GroupsOf(id);
        Rebuild();
    }

    // The states of the items shown; the options of the tool when it changed.
    public void RefreshItems()
    {
        if (OptionsKey() != _optionsKey && _shown.Exists(g => g.Options))
            Rebuild();
        else
            ApplyStates();
    }

    // Up from the top row: back to the tabs.
    protected override bool ProcessCmdKey(ref Message m, Keys keyData)
    {
        if (keyData != Keys.Up || SelectedItem is { } item && Items.OfType<RibbonButton>().Any(i => i.Bounds.X == item.Bounds.X && i.Bounds.Bottom <= item.Bounds.Top)) return base.ProcessCmdKey(ref m, keyData);
        LeaveBy(Keys.Up);
        return true;
    }

    // Test mode: the items of the tab, those hidden for want of room included.
    public IEnumerable<(ToolStripItem Item, bool Shown)> ItemsNow() => Items.Cast<ToolStripItem>().Select(i => (i, i.Bounds.X >= 0 && i.Bounds.Right <= Width));

    public IEnumerable<string> InMoreMenu => _hidden.Select(h => h.Spec.Id);

    string OptionsKey() => _host.Options is { } o ? o.Tool + "|" + string.Join(',', o.Sliders.Select(s => s.Id)) : "";

    // ---- Items ----

    void Rebuild()
    {
        SuspendLayout();
        Items.Clear();
        _optionsKey = OptionsKey();
        var at = _shown.FindIndex(g => g.Options);
        if (at >= 0)
        {
            foreach (var item in _shown[at].Cells.SelectMany(c => c.Items)) item.Dispose();
            _shown[at] = _host.Options is { } options ? BuildOptions(options) : new Group("") { Options = true };
        }
        foreach (var cell in _shown.SelectMany(g => g.Cells)) Items.AddRange(cell.Items);
        Items.Add(_more);
        ApplyStates();
        ResumeLayout();
        PerformLayout();
        Invalidate();
    }

    void ApplyStates()
    {
        var resized = false;
        foreach (var item in Items)
        {
            if (item is RibbonButton button)
                button.Apply(_host.StateOf(button.Spec.Id));
            else if (item is RibbonInfo info)
            {
                var (title, text) = _host.InfoOf(info.Name ?? "");
                resized |= info.Set(title, text);
            }
        }
        if (_host.Options is { } options) ApplyOptions(options);
        if (!resized) return;
        PerformLayout();
        Invalidate();
    }

    void ApplyOptions(RibbonOptions options)
    {
        foreach (var swatch in Items.OfType<RibbonSwatch>())
        {
            if (swatch.Any || swatch.Name == OneColor) swatch.Color = options.Current;
            if (swatch.Name != OneColor) swatch.Checked = swatch.Any ? !options.Colors.Any(c => Same(c, options.Current)) : Same(swatch.Color, options.Current);
            swatch.Invalidate();
        }
        foreach (var slider in Items.OfType<RibbonSliderItem>())
            if (options.Sliders.FirstOrDefault(s => s.Id == slider.Name) is { } spec) slider.Set(spec.Min, spec.Max, spec.Value);
    }

    public static bool Same(Color a, Color b) => (a.ToArgb() & 0xffffff) == (b.ToArgb() & 0xffffff);

    List<Group> GroupsOf(string id)
    {
        if (_groups.TryGetValue(id, out var groups)) return groups;
        groups = [];
        foreach (var spec in RibbonCommands.Tabs.First(t => t.Id == id).Groups)
        {
            var group = new Group(spec.Caption()) { Options = spec.Cells is ["@"] };
            if (!group.Options) group.Cells.AddRange(spec.Cells.Select(CellOf));
            groups.Add(group);
        }
        _groups[id] = groups;
        return groups;
    }

    Cell CellOf(string cell)
    {
        if (cell[0] == '#') return new Cell([new RibbonInfo(cell[1..])]);
        var ids = RibbonCommands.IdsOf(cell);
        if (cell[0] == '$')
        {
            var arrow = new RibbonGlyph(ids[0] + "Menu", "down", Strings.RibbonSignMenu, null, null, 11);
            arrow.Click += (_, _) => SignMenuRequested?.Invoke(this, new Point(arrow.Bounds.Right - Scaled(60), arrow.Bounds.Bottom + Scaled(6)));
            return new Cell([Button(ids[0]), arrow]);
        }
        if (char.IsAsciiLetter(cell[0])) return new Cell([.. ids.Select(i => Button(i, small: true))], Stacked: true);
        return new Cell([Button(ids[0], optional: cell[0] == '!', primary: cell[0] == '^')]);
    }

    RibbonButton Button(string id, bool small = false, bool optional = false, bool primary = false)
    {
        var button = new RibbonButton(RibbonCommands.Get(id)) { Small = small, Optional = optional, Primary = primary };
        button.Click += (_, _) => _host.Run(id);
        return button;
    }

    Group BuildOptions(RibbonOptions options)
    {
        var group = new Group(options.Caption) { Options = true };
        for (var i = 0; i < options.Colors.Count; i++)
        {
            var color = options.Colors[i];
            var swatch = new RibbonSwatch("colour" + (i + 1), $"{Strings.RibbonColor} {i + 1}", color);
            swatch.Click += (_, _) => _host.SetColor(color);
            group.Cells.Add(new Cell([swatch]));
        }
        if (options.AnyColor)
        {
            var any = new RibbonSwatch("colourAny", Strings.RibbonOtherColor, options.Current) { Any = true };
            any.Click += (_, _) => ChooseColor();
            group.Cells.Add(new Cell([any]));
        }
        if (options.Sliders.Count > 0) group.Cells.Add(new Cell([.. options.Sliders.Select(SliderOf)], Stacked: true));
        if (options.Toggle is { } toggle) group.Cells.Add(new Cell([Button(toggle, optional: true)]));
        // The whole group as one button, when there is no room.
        var one = new RibbonSwatch(OneColor, Strings.RibbonColor, options.Current);
        one.Click += (_, _) => ShowColors(one);
        group.Cells.Add(new Cell([one]));
        return group;
    }

    RibbonSliderItem SliderOf(RibbonSlider slider)
    {
        var item = new RibbonSliderItem(slider.Id, slider.Label) { BackColor = OptionsBack };
        item.Set(slider.Min, slider.Max, slider.Value);
        item.ValueChanged += (_, value) => _host.SetSlider(slider.Id, value);
        return item;
    }

    void ChooseColor()
    {
        using var dialog = new ColorDialog { FullOpen = true, Color = _host.Options?.Current ?? Color.Black };
        if (dialog.ShowDialog(FindForm()) == DialogResult.OK) _host.SetColor(dialog.Color);
    }

    void ShowColors(ToolStripItem under)
    {
        if (_host.Options is not { } options) return;
        var menu = new RibbonColorMenu(options, _host.SetColor, ChooseColor);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(this, new Point(under.Bounds.Left - Scaled(60), under.Bounds.Bottom + Scaled(6)));
    }

    void ShowMore()
    {
        var old = _moreMenu.Items.Cast<ToolStripItem>().ToList();
        _moreMenu.Items.Clear();
        foreach (var item in old) item.Dispose();
        foreach (var command in _hidden.Select(h => h.Spec))
        {
            var state = _host.StateOf(command.Id);
            var item = new ToolStripMenuItem(command.Label().Replace("&", "&&", StringComparison.Ordinal)) { Enabled = state.Enabled, Checked = state.On };
            item.Click += (_, _) => _host.Run(command.Id);
            _moreMenu.Items.Add(item);
        }
        if (_moreMenu.Items.Count > 0) _moreMenu.Show(this, new Point(_more.Bounds.Right - _moreMenu.PreferredSize.Width, _more.Bounds.Bottom + Scaled(6)));
    }

    // ---- Placing ----

    protected override void Arrange()
    {
        if (Items.Count == 0 || Width < Scaled(60)) return;
        var available = Width - 2 * Scaled(SideMargin + Pad);
        var level = 0;
        while (level < LastLevel && Measure(level) > available) level++;
        var crowded = Measure(level) > available;
        if (crowded) available -= Scaled(28);
        var x = Scaled(SideMargin + Pad);
        var end = x + available;
        var height = CardHeight - 2 * Scaled(Pad);
        var full = false;
        _hidden.Clear();
        foreach (var group in _shown)
        {
            full |= x + group.Width > end;
            group.Bounds = full || group.Width == 0 ? Rectangle.Empty : new Rectangle(x, Scaled(Pad), group.Width, height);
            PlaceGroup(group, level);
            if (full)
                _hidden.AddRange(group.Cells.SelectMany(c => c.Items).OfType<RibbonButton>());
            else
                x += group.Width;
        }
        if (crowded)
            Place(_more, new Rectangle(Width - Scaled(SideMargin + Pad + 26), Scaled(Pad), Scaled(26), height));
        else
            PlaceNowhere(_more);
    }

    RibbonLook LookOf(RibbonButton button, int level)
    {
        var label = button.Primary || level < (button.Optional ? 2 : LastLevel);
        if (_compact) return label && !button.Small ? RibbonLook.Line : RibbonLook.LineIcon;
        if (button.Small) return RibbonLook.Small;
        return label ? RibbonLook.Large : RibbonLook.LargeIcon;
    }

    // The cells of a group at this level: for the options, their colours and sliders, or the one button.
    static List<Cell> CellsOf(Group group, int level) =>
        group.Options ? group.Cells.FindAll(c => c.Items[0].Name == OneColor == level >= 1) : group.Cells;

    int Measure(int level)
    {
        var total = 0;
        foreach (var group in _shown)
        {
            var cells = CellsOf(group, level);
            group.Width = cells.Count == 0 ? 0 : cells.Sum(c => WidthOf(c, level)) + 2 * Scaled(level >= CloseLevel ? CloseGroupPad : GroupPad);
            if (!_compact && cells.Count > 0)
                group.Width = Math.Max(group.Width, RibbonPainter.TextWidth(group.Caption, RibbonPainter.Font(this, 11f)) + 2 * Scaled(GroupPad));
            total += group.Width;
        }
        return total;
    }

    // On one line, what is above each other in the full ribbon is side by side.
    int WidthOf(Cell cell, int level)
    {
        var widths = cell.Items.Select(i => WidthOf(i, level)).ToList();
        return cell.Stacked && !_compact ? widths.Max() : widths.Sum();
    }

    int WidthOf(ToolStripItem item, int level)
    {
        switch (item)
        {
            case RibbonButton button:
                button.Look = LookOf(button, level);
                return button.WidthOf(button.Look) - (_compact && level >= CloseLevel ? Scaled(5) : 0);
            case RibbonSwatch:
                return Scaled(30);
            case RibbonSliderItem slider:
                var label = _compact ? 0 : Items.OfType<RibbonSliderItem>().Max(s => RibbonPainter.TextWidth(s.Label, RibbonPainter.Font(this, 12f)));
                slider.ShowLabel(!_compact, label);
                return label + Scaled(_compact ? 84 : 126);
            case RibbonInfo info:
                info.OneLine = _compact;
                return info.NeededWidth();
            default:
                return Scaled(18);
        }
    }

    void PlaceGroup(Group group, int level)
    {
        var shown = group.Bounds.IsEmpty ? [] : CellsOf(group, level);
        foreach (var item in group.Cells.Except(shown).SelectMany(c => c.Items)) PlaceNowhere(item);
        var top = group.Bounds.Y;
        var height = group.Bounds.Height - (_compact ? 0 : Scaled(CaptionHeight));
        var x = group.Bounds.X + (group.Width - shown.Sum(c => WidthOf(c, level))) / 2;
        foreach (var cell in shown)
        {
            var width = WidthOf(cell, level);
            if (cell.Stacked && !_compact)
                PlaceStack(cell, new Rectangle(x, top, width, height));
            else
            {
                var at = x;
                foreach (var item in cell.Items)
                {
                    var own = WidthOf(item, level);
                    var r = new Rectangle(at, top, own, height);
                    if (item is RibbonSliderItem) r.Inflate(-Scaled(4), -(height - Scaled(22)) / 2);
                    Place(item, r);
                    at += own;
                }
            }
            x += width;
        }
    }

    void PlaceStack(Cell cell, Rectangle r)
    {
        var row = Math.Min(Scaled(22), r.Height / cell.Items.Length);
        var y = r.Y + (r.Height - row * cell.Items.Length) / 2;
        foreach (var item in cell.Items)
        {
            var place = new Rectangle(r.X, y, r.Width, row);
            if (item is RibbonSliderItem) place.Inflate(-Scaled(4), 0);
            Place(item, place);
            y += row;
        }
    }

    // The width that shows every tab with all its labels: below it the ribbon is on one line (the full one never loses a label).
    public int FullWidth()
    {
        if (_fullWidth.TryGetValue(DeviceDpi, out var known)) return known;
        var font = RibbonPainter.Font(this, 12f);
        int Label(string id) => RibbonPainter.TextWidth(RibbonCommands.Get(id).Label(), font);
        int WidthOfCell(string cell)
        {
            if (cell[0] == '@') return Scaled(40);
            if (cell[0] == '#') return Scaled(140);
            var ids = RibbonCommands.IdsOf(cell);
            if (char.IsAsciiLetter(cell[0])) return ids.Max(Label) + Scaled(38);
            return Math.Max(Scaled(58), Label(ids[0]) + Scaled(14)) + (cell[0] == '$' ? Scaled(18) : 0);
        }
        var widest = RibbonCommands.Tabs.Max(t => t.Groups.Sum(g => g.Cells.Sum(WidthOfCell) + 2 * Scaled(GroupPad)));
        return _fullWidth[DeviceDpi] = widest + 2 * Scaled(SideMargin + Pad);
    }

    // ---- Drawing: the card, the lines between the groups and their names ----

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var g = e.Graphics;
        g.Clear(RibbonPainter.Bar);
        RibbonPainter.FillRounded(g, new Rectangle(Scaled(SideMargin), 0, Width - 2 * Scaled(SideMargin), CardHeight), Scaled(8), RibbonPainter.Card, RibbonPainter.Line);
        var line = false; // not before the first group, nor beside the options, which have their own background
        foreach (var group in _shown.Where(x => !x.Bounds.IsEmpty))
        {
            var r = group.Bounds;
            if (group.Options)
                RibbonPainter.FillRounded(g, new Rectangle(r.X + Scaled(2), r.Y, r.Width - Scaled(4), r.Height), Scaled(6), OptionsBack);
            else if (line)
            {
                using var pen = new Pen(RibbonPainter.Hover);
                g.DrawLine(pen, r.X, r.Y + Scaled(5), r.X, r.Bottom - Scaled(5));
            }
            line = !group.Options;
            if (_compact || group.Caption.Length == 0) continue;
            TextRenderer.DrawText(g, group.Caption, RibbonPainter.Font(this, 11f), new Rectangle(r.X, r.Bottom - Scaled(CaptionHeight), r.Width, Scaled(CaptionHeight)), RibbonPainter.Muted,
                RibbonPainter.OneLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _moreMenu.Dispose();
            _shown = []; // each item disposed of asks for a layout
            foreach (var item in _groups.Values.SelectMany(g => g).SelectMany(g => g.Cells).SelectMany(c => c.Items)) item.Dispose();
        }
        base.Dispose(disposing);
    }
}
