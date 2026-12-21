using VersoPdf.Localization;
using VersoPdf.Theme;

namespace VersoPdf.Ribbon;

// The size the user chose; Auto: full when the window has the room, else on one line.
public enum RibbonSize
{
    Auto,
    Full,
    Line,
    Tabs,
}

// F29: the ribbon: the row of tabs and the groups of the tab shown. With "tabs only", a click on a tab shows its groups over the documents.
sealed class RibbonBar : Control
{
    // Below this height of the window (logical pixels), Auto is one line: the document needs the room.
    const int LowWindow = 700;

    readonly IRibbonHost _host;
    readonly RibbonTabs _tabs;
    readonly RibbonBody _body;
    readonly ToolStripDropDownMenu _sizes = new();
    RibbonSize _size;
    bool _peek;
    string _beforeRedact = RibbonCommands.Home;

    public RibbonBar(IRibbonHost host, RibbonSize size)
    {
        _host = host;
        _size = size;
        Dock = DockStyle.Top;
        BackColor = RibbonPainter.Bar;
        SetStyle(ControlStyles.Selectable, false);
        _tabs = new RibbonTabs(host) { Dock = DockStyle.None };
        _body = new RibbonBody(host) { Dock = DockStyle.None };
        Controls.Add(_tabs);
        Controls.Add(_body);
        _tabs.TabRequested += (_, id) => OnTab(id);
        _tabs.FileRequested += (_, _) => FileRequested?.Invoke(this, EventArgs.Empty);
        _tabs.SizeRequested += (_, at) => ShowSizes(at);
        _tabs.Search.Finished += (_, _) => FocusDocument?.Invoke(this, EventArgs.Empty);
        _body.SignMenuRequested += (_, at) => SignMenuRequested?.Invoke(_body, at);
        _tabs.KeyLeft += (_, key) => MoveFocus(key);
        _body.KeyLeft += (_, key) => MoveFocus(key);
        _tabs.DpiTaken += (_, _) => Fit();
        _body.DpiTaken += (_, _) => Fit();
        if (Graphite.Applied) GraphiteRenderer.StyleDropDown(_sizes);
        _body.ShowTab(RibbonCommands.Home);
        _tabs.Selected = RibbonCommands.Home;
    }

    public event EventHandler? FileRequested;
    public event EventHandler? FocusDocument;
    // The control the point belongs to is the sender.
    public event EventHandler<Point>? SignMenuRequested;
    public event EventHandler<string>? TabShown;
    public event EventHandler<RibbonSize>? SizeChosen;

    public Control FileMenuOwner => _tabs;
    // For the menu of the signatures asked by the button itself, or by the search from another tab.
    public Point SignMenuAt => _body.ItemsNow().FirstOrDefault(i => i.Shown && i.Item.Name == "signMenu").Item is { } arrow
        ? new Point(arrow.Bounds.Right - _body.Scaled(60), _body.Top + arrow.Bounds.Bottom + _body.Scaled(6))
        : new Point(_tabs.Scaled(8), _body.Bottom);
    public Point FileMenuAt => _tabs.FileMenuAt;
    public string Tab => _body.Tab;
    public IEnumerable<string> TabsShown => _tabs.TabsShown;
    public bool OneLine => _body.Compact;
    public bool GroupsShown => _body.Visible;

    internal bool FileOpen
    {
        set => _tabs.FileOpen = value;
    }

    // Test mode.
    public IEnumerable<(ToolStripItem Item, bool Shown)> ItemsNow() => _tabs.Items.Cast<ToolStripItem>().Where(i => i.Name is "save" or "undo" or "redo").Select(i => (i, true)).Concat(_body.ItemsNow());

    public void ShowTab(string id)
    {
        if (_body.Tab == id) return;
        _tabs.Selected = id;
        _body.ShowTab(id);
        TabShown?.Invoke(this, id);
    }

    void OnTab(string id)
    {
        var again = _body.Tab == id;
        ShowTab(id);
        if (_size != RibbonSize.Tabs) return;
        Peek(!again || !_peek);
    }

    // redact: the tab comes with the mode and goes with it, back to the tab shown before.
    public void RefreshItems(bool dirty, bool redact)
    {
        _tabs.ShowRedact(redact);
        if (redact && _tabs.Selected != RibbonCommands.RedactTab && !_redact)
        {
            _beforeRedact = _tabs.Selected;
            ShowTab(RibbonCommands.RedactTab);
        }
        else if (!redact && _tabs.Selected == RibbonCommands.RedactTab)
            ShowTab(_beforeRedact);
        _redact = redact;
        _tabs.RefreshItems(dirty);
        _body.RefreshItems();
    }

    bool _redact;

    public void BeginSearch() => _tabs.Search.Begin();

    internal RibbonSearch Search => _tabs.Search;

    // Alt and a letter: the tab, and the keyboard on it.
    public void FocusTab(string id)
    {
        ShowTab(id);
        if (_size == RibbonSize.Tabs) Peek(true);
        _tabs.FocusTab();
    }

    void MoveFocus(Keys key)
    {
        switch (key)
        {
            case Keys.Down:
                if (_size == RibbonSize.Tabs) Peek(true);
                _body.FocusItem(0);
                break;
            case Keys.Up:
                _tabs.FocusTab();
                break;
            default:
                EndPeek();
                FocusDocument?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    // ---- Size ----

    internal RibbonSize SizeNow
    {
        get => _size;
        set
        {
            _size = value;
            Peek(false);
            Fit();
        }
    }

    public void ToggleSize()
    {
        var full = _size == RibbonSize.Full || _size == RibbonSize.Auto && !_body.Compact;
        Choose(full ? RibbonSize.Line : RibbonSize.Full);
    }

    void Choose(RibbonSize size)
    {
        SizeNow = size;
        SizeChosen?.Invoke(this, size);
    }

    void ShowSizes(Point right)
    {
        var old = _sizes.Items.Cast<ToolStripItem>().ToList();
        _sizes.Items.Clear();
        foreach (var item in old) item.Dispose();
        foreach (var (size, label, hint) in new[] { (RibbonSize.Auto, Strings.RibbonSizeAuto, Strings.RibbonSizeAutoHint), (RibbonSize.Full, Strings.RibbonSizeFull, ""),
            (RibbonSize.Line, Strings.RibbonSizeLine, ""), (RibbonSize.Tabs, Strings.RibbonSizeTabs, "") })
        {
            var item = new ToolStripMenuItem(label) { Checked = _size == size, ShortcutKeyDisplayString = hint };
            item.Click += (_, _) => Choose(size);
            _sizes.Items.Add(item);
        }
        _sizes.Show(_tabs, new Point(right.X - _sizes.PreferredSize.Width, right.Y));
    }

    // The groups over the documents, until a command or a click elsewhere.
    void Peek(bool show)
    {
        if (_peek == show || show && _size != RibbonSize.Tabs) return;
        _peek = show;
        if (Parent is not { } window) return;
        SuspendLayout();
        if (show)
        {
            Controls.Remove(_body);
            window.Controls.Add(_body);
            _body.Bounds = new Rectangle(0, Bounds.Bottom, Width, _body.NeededHeight);
            _body.Visible = true;
            _body.BringToFront();
        }
        else
        {
            window.Controls.Remove(_body);
            Controls.Add(_body);
            _body.Visible = _size != RibbonSize.Tabs;
        }
        ResumeLayout();
        Fit();
    }

    public void EndPeek() => Peek(false);

    // The height of the ribbon for the window it is in.
    public void Fit()
    {
        if (FindForm() is not { } window || Width == 0) return;
        var tabs = _tabs.NeededHeight;
        var full = _size == RibbonSize.Full || _size != RibbonSize.Line && Width >= _body.FullWidth() && window.ClientSize.Height >= LogicalToDeviceUnits(LowWindow);
        _body.Compact = !full;
        _tabs.ShowSize(full && _size != RibbonSize.Tabs);
        _tabs.Bounds = new Rectangle(0, 0, Width, tabs);
        if (!_peek)
        {
            _body.Visible = _size != RibbonSize.Tabs;
            _body.Bounds = new Rectangle(0, tabs, Width, _body.NeededHeight);
        }
        else
            _body.Bounds = new Rectangle(0, Bounds.Bottom, Width, _body.NeededHeight);
        var height = tabs + (_size == RibbonSize.Tabs ? 0 : _body.NeededHeight);
        if (Height != height) Height = height;
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (_body is not null) Fit();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _sizes.Dispose();
            _body.Dispose();
        }
        base.Dispose(disposing);
    }
}
