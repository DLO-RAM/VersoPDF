using VersoPdf.Localization;
using VersoPdf.Theme;

namespace VersoPdf.Ribbon;

// F29: the first row: File, the tabs, then Save, Undo, Redo, the search of a tool and the size of the ribbon.
sealed class RibbonTabs : RibbonStrip
{
    const int RowHeight = 38;
    const int SearchWidth = 210;
    const int SearchNarrow = 150;

    public static IReadOnlyList<string> QuickCommands { get; } = ["save", "undo", "redo"];

    readonly IRibbonHost _host;
    readonly RibbonTab _file;
    readonly List<RibbonTab> _tabs = [];
    readonly RibbonButton[] _quick;
    readonly RibbonGlyph _size;
    readonly ToolStripControlHost _searchHost;
    string _selected = RibbonCommands.Home;

    public RibbonTabs(IRibbonHost host)
    {
        _host = host;
        _file = new RibbonTab("file", Strings.RibbonFile) { IsFile = true };
        _file.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) FileRequested?.Invoke(this, EventArgs.Empty);
        };
        _file.Click += (_, _) =>
        {
            if (!_byMouse) FileRequested?.Invoke(this, EventArgs.Empty); // Enter or space
        };
        foreach (var spec in RibbonCommands.Tabs)
        {
            var tab = new RibbonTab(spec.Id, spec.Label()) { IsContext = spec.Id == RibbonCommands.RedactTab };
            tab.Click += (_, _) => TabRequested?.Invoke(this, spec.Id);
            _tabs.Add(tab);
        }
        _quick = [.. QuickCommands.Select(Quick)];
        Search = new RibbonSearch(host);
        _searchHost = new ToolStripControlHost(Search) { Name = "search", AccessibleName = Strings.RibbonFindTool, ToolTipText = RibbonToolTip.Text(Strings.RibbonFindTool, Strings.ShortcutFindTool, Strings.RibbonFindToolTip) };
        Search.WidthChanged += (_, _) => PerformLayout();
        _size = new RibbonGlyph("ribbonSize", "up", Strings.RibbonSize, Strings.ShortcutRibbonSize, Strings.RibbonSizeTip, 16);
        _size.Click += (_, _) => SizeRequested?.Invoke(this, new Point(_size.Bounds.Right, _size.Bounds.Bottom + Scaled(6)));
        Items.AddRange([_file, .. _tabs, .. _quick, _searchHost, _size]);
        ShowRedact(false);
    }

    bool _byMouse;

    protected override void OnMouseDown(MouseEventArgs mea)
    {
        _byMouse = true;
        base.OnMouseDown(mea);
    }

    // The arrows show the tab they reach, as a ribbon does; down, or Enter on a tab, goes to its groups.
    protected override bool ProcessCmdKey(ref Message m, Keys keyData)
    {
        _byMouse = false;
        if (!Search.ContainsFocus && keyData is Keys.Down || keyData is Keys.Enter && SelectedItem is RibbonTab { IsFile: false })
        {
            LeaveBy(Keys.Down);
            return true;
        }
        var done = base.ProcessCmdKey(ref m, keyData);
        if (keyData is Keys.Left or Keys.Right && !Search.ContainsFocus) BeginInvoke(ShowSelected);
        return done;
    }

    void ShowSelected()
    {
        if (SelectedItem is RibbonTab { IsFile: false, Checked: false } tab) TabRequested?.Invoke(this, tab.Name!);
    }

    public event EventHandler? FileRequested;
    public event EventHandler<string>? TabRequested;
    // Where the menu of the sizes opens (its right edge).
    public event EventHandler<Point>? SizeRequested;

    public RibbonSearch Search { get; }
    public int NeededHeight => Scaled(RowHeight);
    public Point FileMenuAt => new(_file.Bounds.Left, _file.Bounds.Bottom + Scaled(6));
    public IEnumerable<string> TabsShown => _tabs.Where(t => t.Available).Select(t => t.Name!);

    internal bool FileOpen
    {
        set
        {
            _file.Checked = value;
            _file.Invalidate();
        }
    }

    internal string Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            foreach (var tab in _tabs) tab.Checked = tab.Name == value;
            Invalidate();
        }
    }

    public void ShowSize(bool full)
    {
        _size.Glyph = full ? "up" : "down";
        _size.Invalidate();
    }

    public void ShowRedact(bool show)
    {
        var tab = _tabs[^1];
        if (tab.Available == show) return;
        tab.Available = show;
        PerformLayout();
    }

    public void RefreshItems(bool dirty)
    {
        foreach (var button in _quick) button.Apply(_host.StateOf(button.Spec.Id));
        if (_quick[0].Dot == dirty) return;
        _quick[0].Dot = dirty;
        _quick[0].Invalidate();
    }

    // From the keyboard: the focus on the tab shown; the arrows and Enter do the rest (ToolStrip).
    public void FocusTab()
    {
        Focus();
        _tabs.FirstOrDefault(t => t.Checked)?.Select();
    }

    RibbonButton Quick(string id)
    {
        var button = new RibbonButton(RibbonCommands.Get(id)) { Small = true };
        button.Click += (_, _) => _host.Run(id);
        return button;
    }

    protected override void Arrange()
    {
        var top = Scaled(4);
        var height = Scaled(30);
        var x = Scaled(8);
        foreach (var tab in _tabs.Prepend(_file).Where(t => t.Available))
        {
            var width = tab.NeededWidth();
            Place(tab, new Rectangle(x, top, width, height));
            x += width + Scaled(tab.IsFile ? 6 : 2);
        }
        var button = Scaled(30);
        var right = Width - Scaled(8) - button;
        Place(_size, new Rectangle(right, top, button, height));
        var logical = Width * 96 / Math.Max(96, DeviceDpi);
        Search.Narrow = logical < 860;
        var search = Scaled(Search.Narrow ? Search.Expanded ? SearchNarrow : 30 : logical < 1100 ? SearchNarrow : SearchWidth);
        right -= search + Scaled(4);
        Place(_searchHost, new Rectangle(right, top + Scaled(1), search, height - Scaled(2)));
        right -= Scaled(6);
        foreach (var quick in _quick.Reverse())
        {
            right -= button + 1;
            // The narrowest windows keep the tabs.
            if (right < x) PlaceNowhere(quick);
            else Place(quick, new Rectangle(right, top, button, height));
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        e.Graphics.Clear(RibbonPainter.Bar);
    }
}

// File, or a tab: its name, underlined in the accent colour when it is shown.
sealed class RibbonTab : ToolStripButton
{
    public RibbonTab(string id, string label)
    {
        Name = id;
        Text = label;
        AccessibleName = label;
        AccessibleRole = AccessibleRole.PageTab;
        ToolTipText = "";
    }

    internal bool IsFile { get; init; }
    // Shown only while it is of use (Redact): in the accent colour.
    internal bool IsContext { get; init; }

    Font LabelFont(bool bold) => RibbonPainter.Font((Control)Owner!, 13f, bold);

    // As wide with the bold name, so that the tabs do not move.
    public int NeededWidth() => RibbonPainter.TextWidth(Text ?? "", LabelFont(bold: true)) + ((RibbonStrip)Owner!).Scaled(IsFile ? 42 : 24);

    protected override void OnPaint(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (Owner is not RibbonStrip strip) return;
        var g = e.Graphics;
        var r = new Rectangle(Point.Empty, Size);
        var hot = Selected || Pressed;
        if (IsFile || hot)
        {
            var still = Graphite.Pick(Graphite.TabActive, SystemColors.ControlLight);
            RibbonPainter.FillRounded(g, r, strip.Scaled(6), hot || Checked ? RibbonPainter.Hover : still);
        }
        var ink = IsContext ? RibbonPainter.Accent : Checked || hot || IsFile ? RibbonPainter.Bright : RibbonPainter.Text;
        var bold = Checked && !IsFile;
        if (IsFile)
        {
            var left = strip.Scaled(13);
            TextRenderer.DrawText(g, Text, LabelFont(bold: false), new Rectangle(left, 0, r.Width - left, r.Height), ink, RibbonPainter.OneLine | TextFormatFlags.VerticalCenter);
            var side = strip.Scaled(12);
            RibbonIcons.Draw(g, "down", new Rectangle(r.Width - side - strip.Scaled(10), (r.Height - side) / 2, side, side), RibbonPainter.Muted, RibbonPainter.Muted, 2f);
            return;
        }
        TextRenderer.DrawText(g, Text, LabelFont(bold), r, ink, RibbonPainter.OneLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        if (!Checked) return;
        var inset = strip.Scaled(12);
        var line = strip.Scaled(3);
        RibbonPainter.FillRounded(g, new Rectangle(inset, r.Height - line - strip.Scaled(1), r.Width - 2 * inset, line), line / 2, RibbonPainter.Accent);
    }
}

// "Find a tool": types, and the tools found are listed below with the tab they are in; Enter runs the first one.
sealed class RibbonSearch : Control
{
    const int MaxFound = 8;

    readonly IRibbonHost _host;
    readonly TextBox _box = new() { BorderStyle = BorderStyle.None };
    readonly ToolStripDropDownMenu _found = new() { AutoClose = false };
    bool _narrow;

    public RibbonSearch(IRibbonHost host)
    {
        _host = host;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Graphite.Pick(Graphite.Bar, SystemColors.Control);
        AccessibleName = Strings.RibbonFindTool;
        _box.AccessibleName = Strings.RibbonFindTool;
        _box.BackColor = Field;
        _box.ForeColor = Graphite.Pick(Graphite.Text, SystemColors.WindowText);
        _box.TextChanged += (_, _) => List();
        _box.KeyDown += OnBoxKeyDown;
        _box.GotFocus += (_, _) => FocusMoved();
        _box.LostFocus += (_, _) => FocusMoved();
        _box.Visible = false; // until it is used: its hint is drawn here
        Controls.Add(_box);
        if (Graphite.Applied) GraphiteRenderer.StyleDropDown(_found);
    }

    static Color Field => Graphite.Pick(Graphite.Canvas, SystemColors.Window);

    public event EventHandler? WidthChanged;
    // Esc or a tool chosen: the focus goes back to the document.
    public event EventHandler? Finished;

    // An icon only, until it has the focus.
    internal bool Narrow
    {
        get => _narrow;
        set
        {
            if (_narrow == value) return;
            _narrow = value;
            Invalidate();
            PerformLayout();
        }
    }

    public bool Expanded => _box.Focused;

    // The list below the box, and the box itself: the tests type in it.
    internal ToolStripDropDown Found => _found;
    internal TextBox Box => _box;

    public void Begin()
    {
        _box.Visible = true;
        _box.Focus();
        _box.SelectAll();
    }

    void FocusMoved()
    {
        if (!_box.Focused)
        {
            _found.Close();
            _box.Text = "";
            _box.Visible = false;
        }
        Invalidate();
        if (Narrow && IsHandleCreated) BeginInvoke(() => WidthChanged?.Invoke(this, EventArgs.Empty));
    }

    void List()
    {
        var old = _found.Items.Cast<ToolStripItem>().ToList();
        _found.Items.Clear();
        foreach (var item in old) item.Dispose();
        if (string.IsNullOrWhiteSpace(_box.Text))
        {
            _found.Close();
            return;
        }
        foreach (var command in RibbonCommands.Find(_box.Text).Take(MaxFound))
        {
            var item = new ToolStripMenuItem(command.Label().Replace("&", "&&", StringComparison.Ordinal))
            {
                Name = command.Id,
                ShortcutKeyDisplayString = RibbonCommands.PlaceOf(command.Id),
                Enabled = _host.StateOf(command.Id).Enabled,
            };
            item.Click += (_, _) => Choose(command.Id);
            _found.Items.Add(item);
        }
        if (_found.Items.Count == 0) _found.Items.Add(new ToolStripMenuItem(Strings.RibbonFindNothing) { Enabled = false });
        if (IsHandleCreated && Visible) _found.Show(this, new Point(Width - Math.Max(Width, _found.PreferredSize.Width), Height + LogicalToDeviceUnits(6)));
    }

    void Choose(string id)
    {
        _found.Close();
        _box.Text = "";
        Finished?.Invoke(this, EventArgs.Empty);
        _host.Run(id);
    }

    void OnBoxKeyDown(object? sender, KeyEventArgs e)
    {
        var items = _found.Items.OfType<ToolStripMenuItem>().Where(i => i.Enabled).ToList();
        var at = items.FindIndex(i => i.Selected);
        switch (e.KeyCode)
        {
            case Keys.Escape:
                Finished?.Invoke(this, EventArgs.Empty);
                break;
            case Keys.Enter when items.Count > 0:
                Choose(items[Math.Max(0, at)].Name ?? "");
                break;
            case Keys.Down when items.Count > 0:
                items[(at + 1) % items.Count].Select();
                break;
            case Keys.Up when items.Count > 0:
                items[(Math.Max(0, at) - 1 + items.Count) % items.Count].Select();
                break;
            default:
                return;
        }
        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Begin();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (_box is null) return; // the base constructor lays out too
        _box.Font = RibbonPainter.Font(this, 12.5f);
        var left = LogicalToDeviceUnits(29);
        var hint = ShowsHint ? RibbonPainter.TextWidth(Strings.ShortcutFindTool, RibbonPainter.Font(this, 11f)) + LogicalToDeviceUnits(10) : LogicalToDeviceUnits(6);
        _box.Bounds = new Rectangle(left, (Height - _box.PreferredHeight) / 2, Math.Max(1, Width - left - hint), _box.PreferredHeight);
    }

    bool ShowsHint => !Narrow && Width >= LogicalToDeviceUnits(190);

    protected override void OnPaint(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var g = e.Graphics;
        g.Clear(BackColor);
        var side = LogicalToDeviceUnits(Narrow && !Expanded ? 18 : 14);
        if (Narrow && !Expanded)
        {
            RibbonIcons.Draw(g, "find", new Rectangle((Width - side) / 2, (Height - side) / 2, side, side), RibbonPainter.Text, RibbonPainter.Text, 1.5f);
            return;
        }
        RibbonPainter.FillRounded(g, new Rectangle(0, 0, Width, Height), LogicalToDeviceUnits(6), Field, _box.Focused ? RibbonPainter.Accent : Graphite.Pick(Graphite.MenuBorder, SystemColors.ControlDark));
        RibbonIcons.Draw(g, "find", new Rectangle(LogicalToDeviceUnits(9), (Height - side) / 2, side, side), RibbonPainter.Muted, RibbonPainter.Muted, 2f);
        if (!_box.Visible)
            TextRenderer.DrawText(g, Strings.RibbonFindTool, RibbonPainter.Font(this, 12.5f), new Rectangle(LogicalToDeviceUnits(29), 0, Width - LogicalToDeviceUnits(29), Height), RibbonPainter.Muted,
                RibbonPainter.OneLine | TextFormatFlags.VerticalCenter);
        if (ShowsHint)
            TextRenderer.DrawText(g, Strings.ShortcutFindTool, RibbonPainter.Font(this, 11f), new Rectangle(0, 0, Width - LogicalToDeviceUnits(9), Height), RibbonPainter.Muted,
                RibbonPainter.OneLine | TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _found.Dispose();
        base.Dispose(disposing);
    }
}
