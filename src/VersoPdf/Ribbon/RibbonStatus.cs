using System.Globalization;
using VersoPdf.Localization;
using VersoPdf.Theme;

namespace VersoPdf.Ribbon;

// What the bottom bar shows. Zoom in percent; null values: no document is ready.
public sealed record RibbonStatusState(int? Page, int Pages, int Zoom, string Message);

// F29: the bar at the bottom: the page, what is not saved, the view and the zoom.
sealed class RibbonStatus : RibbonStrip
{
    const int BarHeight = 32;
    const int MinZoom = 25;
    const int MaxZoom = 300;

    static readonly string[] s_left = ["firstPage", "previousPage", "nextPage", "lastPage"];
    static readonly string[] s_right = ["continuous", "single", "fitWidth", "fitPage", "zoomOut", "zoomIn"];

    readonly IRibbonHost _host;
    readonly RibbonPageBox _page = new();
    readonly ToolStripControlHost _pageHost;
    readonly RibbonText _count = new("pageCount");
    readonly RibbonText _message = new("message") { Accent = true };
    readonly RibbonText _percent = new("zoomPercent") { Right = true };
    readonly RibbonSliderItem _zoom = new("zoom", Strings.RibbonZoom) { BackColor = RibbonPainter.Bar };
    readonly RibbonButton[] _left;
    readonly RibbonButton[] _right;
    readonly List<int> _lines = [];

    public RibbonStatus(IRibbonHost host)
    {
        _host = host;
        Dock = DockStyle.Bottom;
        _left = [.. s_left.Select(Button)];
        _right = [.. s_right.Select(Button)];
        _pageHost = new ToolStripControlHost(_page) { Name = "page", AccessibleName = Strings.RibbonPageBox };
        _page.PageChosen += (_, page) => PageChosen?.Invoke(this, page);
        _page.Finished += (_, _) => Finished?.Invoke(this, EventArgs.Empty);
        _zoom.ValueChanged += (_, value) =>
        {
            // The middle of the slider is 100 %: each half has its own step, and 100 % is easy to find.
            var zoom = FromSlider(value);
            _percent.Text = Percent(zoom);
            ZoomChosen?.Invoke(this, zoom);
        };
        DpiTaken += (_, _) => Height = NeededHeight;
        Items.AddRange([_left[0], _left[1], _pageHost, _count, _left[2], _left[3], _message, .. _right[..5], _zoom, _right[5], _percent]);
    }

    public static IEnumerable<string> Commands => s_left.Concat(s_right);

    public event EventHandler<int>? PageChosen;
    public event EventHandler<int>? ZoomChosen;
    public event EventHandler? Finished;

    public int NeededHeight => Scaled(BarHeight);

    internal TextBox PageBox => _page.Box;

    static string Percent(int zoom) => zoom.ToString(CultureInfo.CurrentCulture) + " %";

    // Slider: 0 to 200, 100 in the middle.
    public static int ToSlider(int zoom) => zoom <= 100
        ? (int)Math.Round((zoom - MinZoom) * 100.0 / (100 - MinZoom))
        : 100 + (int)Math.Round((zoom - 100) * 100.0 / (MaxZoom - 100));

    public static int FromSlider(int value) => Math.Abs(value - 100) <= 3 ? 100
        : value < 100 ? MinZoom + (int)Math.Round(value * (100 - MinZoom) / 100.0) : 100 + (int)Math.Round((value - 100) * (MaxZoom - 100) / 100.0);

    RibbonButton Button(string id)
    {
        var button = new RibbonButton(RibbonCommands.Get(id)) { Small = true };
        button.Click += (_, _) => _host.Run(id);
        return button;
    }

    public void RefreshItems(RibbonStatusState state)
    {
        foreach (var button in _left.Concat(_right)) button.Apply(_host.StateOf(button.Spec.Id));
        _page.Set(state.Page, state.Pages);
        var changed = _count.Set(state.Page is null ? "" : Strings.Format(Strings.RibbonPageCount, state.Pages));
        changed |= _message.Set(state.Message);
        changed |= _percent.Set(state.Page is null ? "" : Percent(state.Zoom));
        _zoom.Enabled = state.Page is not null;
        _zoom.Set(0, 200, ToSlider(Math.Clamp(state.Zoom, MinZoom, MaxZoom)));
        if (!changed) return;
        PerformLayout();
        Invalidate();
    }

    protected override void Arrange()
    {
        _lines.Clear();
        var height = Scaled(26);
        var top = (Height - height) / 2;
        var button = Scaled(28);
        var narrow = Width * 96 / Math.Max(96, DeviceDpi) < 860;
        var x = Scaled(8);
        void Next(ToolStripItem item, int width)
        {
            Place(item, new Rectangle(x, top, width, height));
            x += width;
        }
        if (narrow) PlaceNowhere(_left[0]);
        else Next(_left[0], button);
        Next(_left[1], button);
        x += Scaled(5);
        Place(_pageHost, new Rectangle(x, (Height - Scaled(22)) / 2, Scaled(42), Scaled(22)));
        x += Scaled(47);
        Next(_count, _count.NeededWidth() + Scaled(4));
        Next(_left[2], button);
        if (narrow) PlaceNowhere(_left[3]);
        else Next(_left[3], button);
        x += Scaled(8);
        var from = x;

        x = Width - Scaled(8 + 50);
        Place(_percent, new Rectangle(x, top, Scaled(50), height));
        void Before(ToolStripItem item, int width)
        {
            x -= width;
            Place(item, new Rectangle(x, top, width, height));
        }
        void Line()
        {
            x -= Scaled(13);
            _lines.Add(x + Scaled(6));
        }
        Before(_right[5], button);
        if (narrow) PlaceNowhere(_zoom);
        else Before(_zoom, Scaled(104));
        Before(_right[4], button);
        Line();
        Before(_right[3], button);
        Before(_right[2], button);
        Line();
        Before(_right[1], button);
        Before(_right[0], button);
        var room = x - from - Scaled(8);
        if (_message.Text is { Length: > 0 } && room > Scaled(30)) Place(_message, new Rectangle(from, top, Math.Min(room, _message.NeededWidth() + Scaled(4)), height));
        else PlaceNowhere(_message);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        e.Graphics.Clear(RibbonPainter.Bar);
        using var edge = new Pen(RibbonPainter.Line);
        e.Graphics.DrawLine(edge, 0, 0, Width, 0);
        using var line = new Pen(RibbonPainter.Hover);
        foreach (var x in _lines) e.Graphics.DrawLine(line, x, Scaled(8), x, Height - Scaled(8));
    }
}

sealed class RibbonText : ToolStripLabel
{
    public RibbonText(string id)
    {
        Name = id;
        ToolTipText = "";
    }

    internal bool Accent { get; init; }
    internal bool Right { get; init; }

    public bool Set(string text)
    {
        if (Text == text) return false;
        Text = text;
        return true;
    }

    public int NeededWidth() => RibbonPainter.TextWidth(Text ?? "", RibbonPainter.Font((Control)Owner!, 12.5f));

    protected override void OnPaint(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (Owner is not RibbonStrip strip) return;
        TextRenderer.DrawText(e.Graphics, Text, RibbonPainter.Font(strip, 12.5f), new Rectangle(Point.Empty, Size), Accent ? RibbonPainter.Accent : RibbonPainter.Text,
            RibbonPainter.OneLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | (Right ? TextFormatFlags.Right : TextFormatFlags.Left));
    }
}

// The number of the page: typed, then Enter.
sealed class RibbonPageBox : Control
{
    readonly TextBox _box = new() { BorderStyle = BorderStyle.None, TextAlign = HorizontalAlignment.Center, MaxLength = 6 };
    string _shown = "";
    int _pages;

    public RibbonPageBox()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = RibbonPainter.Bar;
        _box.AccessibleName = Strings.RibbonPageBox;
        _box.BackColor = Field;
        _box.ForeColor = Graphite.Pick(Graphite.Text, SystemColors.WindowText);
        _box.KeyDown += OnBoxKeyDown;
        _box.GotFocus += (_, _) =>
        {
            Invalidate();
            BeginInvoke(_box.SelectAll);
        };
        _box.LostFocus += (_, _) =>
        {
            _box.Text = _shown;
            Invalidate();
        };
        Controls.Add(_box);
    }

    static Color Field => Graphite.Pick(Graphite.Canvas, SystemColors.Window);

    public event EventHandler<int>? PageChosen;
    public event EventHandler? Finished;

    internal TextBox Box => _box;

    public void Set(int? page, int pages)
    {
        _pages = pages;
        _shown = page?.ToString(CultureInfo.CurrentCulture) ?? "";
        _box.Enabled = page is not null;
        if (!_box.Focused && _box.Text != _shown) _box.Text = _shown;
    }

    void OnBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode is not (Keys.Enter or Keys.Escape)) return;
        e.Handled = true;
        e.SuppressKeyPress = true;
        var typed = int.TryParse(_box.Text, NumberStyles.None, CultureInfo.CurrentCulture, out var page);
        Finished?.Invoke(this, EventArgs.Empty);
        if (e.KeyCode == Keys.Enter && typed && _pages > 0) PageChosen?.Invoke(this, Math.Clamp(page, 1, _pages));
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (_box is null) return;
        _box.Font = RibbonPainter.Font(this, 12.5f);
        var inset = LogicalToDeviceUnits(4);
        _box.Bounds = new Rectangle(inset, (Height - _box.PreferredHeight) / 2, Math.Max(1, Width - 2 * inset), _box.PreferredHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        e.Graphics.Clear(BackColor);
        RibbonPainter.FillRounded(e.Graphics, new Rectangle(0, 0, Width, Height), LogicalToDeviceUnits(4), Field,
            _box.Focused ? RibbonPainter.Accent : Graphite.Pick(Graphite.FieldBorder, SystemColors.ControlDark));
    }
}
