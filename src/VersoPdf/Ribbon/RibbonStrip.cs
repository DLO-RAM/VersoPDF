using System.Windows.Forms.Layout;
using VersoPdf.Theme;

namespace VersoPdf.Ribbon;

// F29: a ToolStrip (keyboard, accessibility, clicks that leave the focus in the document) whose items are placed and drawn by the ribbon.
public abstract class RibbonStrip : ClickThroughToolStrip
{
    const int TipDelayMs = 450;
    readonly RibbonToolTip _tip = new();
    readonly System.Windows.Forms.Timer _tipTimer = new() { Interval = TipDelayMs };
    Placer? _placer;
    ToolStripItem? _tipItem;
    bool _arranging;

    protected RibbonStrip()
    {
        AutoSize = false;
        GripStyle = ToolStripGripStyle.Hidden;
        CanOverflow = false;
        ShowItemToolTips = false;
        Padding = Padding.Empty;
        Renderer = new RibbonNoRenderer();
        _tipTimer.Tick += (_, _) => ShowTip();
    }

    // Read by the base constructor too.
    public override LayoutEngine LayoutEngine => _placer ??= new Placer();

    // Gives every item its place (Place), in device pixels; an item without one is not shown.
    protected abstract void Arrange();

    // Its own DPI has changed, after its parent's: what is sized after it is sized again.
    public event EventHandler? DpiTaken;

    public int Scaled(int logical) => LogicalToDeviceUnits(logical);

    protected void Place(ToolStripItem item, Rectangle bounds)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.AutoSize = false;
        item.Margin = Padding.Empty;
        if (item.Size != bounds.Size) item.Size = bounds.Size;
        SetItemLocation(item, bounds.Location);
    }

    protected void PlaceNowhere(ToolStripItem item) => Place(item, new Rectangle(Width + 10_000, 0, 1, 1));

    // Until its window exists, a control has the DPI of the first screen, not of the one it is on.
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        PerformLayout();
        DpiTaken?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        PerformLayout();
        Invalidate();
        DpiTaken?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseMove(MouseEventArgs mea)
    {
        ArgumentNullException.ThrowIfNull(mea);
        base.OnMouseMove(mea);
        var item = GetItemAt(mea.Location);
        if (ReferenceEquals(item, _tipItem)) return;
        HideTip();
        _tipItem = item;
        if (item is not null) _tipTimer.Start();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        HideTip();
        _tipItem = null;
    }

    protected override void OnMouseDown(MouseEventArgs mea)
    {
        HideTip();
        base.OnMouseDown(mea);
    }

    // The keyboard leaves this row for the one below or above, or for the document.
    public event EventHandler<Keys>? KeyLeft;

    protected void LeaveBy(Keys key) => KeyLeft?.Invoke(this, key);

    // From the other row: the item under or over `x`, else the first one.
    public void FocusItem(int x)
    {
        Focus();
        var usable = Items.Cast<ToolStripItem>().Where(i => i is ToolStripButton { Enabled: true } && i.Bounds.X >= 0 && i.Bounds.Right <= Width).ToList();
        (usable.Find(i => x >= i.Bounds.Left && x < i.Bounds.Right) ?? usable.FirstOrDefault())?.Select();
    }

    protected ToolStripItem? SelectedItem => Items.Cast<ToolStripItem>().FirstOrDefault(i => i.Selected);

    protected override bool ProcessCmdKey(ref Message m, Keys keyData)
    {
        if (keyData != Keys.Escape) return base.ProcessCmdKey(ref m, keyData);
        LeaveBy(Keys.Escape);
        return true;
    }

    void ShowTip()
    {
        _tipTimer.Stop();
        if (_tipItem is not { IsDisposed: false, ToolTipText: { Length: > 0 } text } item || !Visible || !ReferenceEquals(item.Owner, this)) return;
        _tip.Show(text, this, new Point(item.Bounds.Left, Dock == DockStyle.Bottom ? item.Bounds.Top - Scaled(8) : item.Bounds.Bottom + Scaled(8)), above: Dock == DockStyle.Bottom);
    }

    void HideTip()
    {
        _tipTimer.Stop();
        _tip.Hide(this);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tipTimer.Dispose();
            _tip.Dispose();
        }
        base.Dispose(disposing);
    }

    sealed class Placer : LayoutEngine
    {
        public override bool Layout(object container, LayoutEventArgs layoutEventArgs)
        {
            // Once, when its window is created (OnHandleCreated), not at each item added before: that is most of what a ribbon costs at startup.
            if (container is not RibbonStrip { _arranging: false, IsHandleCreated: true, IsDisposed: false, Disposing: false } strip) return false;
            strip._arranging = true;
            try
            {
                strip.Arrange();
            }
            finally
            {
                strip._arranging = false;
            }
            return false;
        }
    }
}

// The tooltip of a command: its name and shortcut in bold, then what it does. ToolTipText: "name\tshortcut\ntext".
sealed class RibbonToolTip : ToolTip
{
    const int MaxTextWidth = 260;
    const TextFormatFlags Wrapped = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
    Control? _owner;

    public RibbonToolTip()
    {
        OwnerDraw = Graphite.Applied;
        ShowAlways = false;
        UseAnimation = false;
        UseFading = false;
        Popup += OnPopup;
        Draw += OnDraw;
    }

    public static string Text(string name, string? shortcut, string? text) =>
        name + (string.IsNullOrEmpty(shortcut) ? "" : "\t" + shortcut) + (string.IsNullOrEmpty(text) ? "" : "\n" + text);

    public void Show(string text, Control owner, Point at, bool above)
    {
        _owner = owner;
        if (above) at.Y -= Measure(text, owner).Height;
        Show(OwnerDraw ? text : text.Replace("\t", "  ", StringComparison.Ordinal), owner, at);
    }

    static (string Title, string Shortcut, string Body) Parts(string text)
    {
        var line = text.IndexOf('\n', StringComparison.Ordinal);
        var head = line < 0 ? text : text[..line];
        var tab = head.IndexOf('\t', StringComparison.Ordinal);
        return (tab < 0 ? head : head[..tab], tab < 0 ? "" : head[(tab + 1)..], line < 0 ? "" : text[(line + 1)..]);
    }

    static Size Measure(string text, Control owner)
    {
        var (title, shortcut, body) = Parts(text);
        var bold = RibbonPainter.Font(owner, 12.5f, bold: true);
        var plain = RibbonPainter.Font(owner, 12.5f);
        var head = TextRenderer.MeasureText(title, bold).Width + (shortcut.Length == 0 ? 0 : TextRenderer.MeasureText(shortcut, plain).Width + owner.LogicalToDeviceUnits(10));
        var lines = body.Length == 0 ? Size.Empty : TextRenderer.MeasureText(body, plain, new Size(owner.LogicalToDeviceUnits(MaxTextWidth), 0), Wrapped);
        var pad = owner.LogicalToDeviceUnits(9);
        return new Size(Math.Max(head, lines.Width) + 2 * pad, bold.Height + lines.Height + (lines.Height > 0 ? owner.LogicalToDeviceUnits(2) : 0) + 2 * owner.LogicalToDeviceUnits(7));
    }

    void OnPopup(object? sender, PopupEventArgs e)
    {
        if (OwnerDraw && _owner is { } owner && e.AssociatedControl is { } control) e.ToolTipSize = Measure(GetToolTip(control) is { Length: > 0 } text ? text : _shown, owner);
    }

    string _shown = "";

    public new void Show(string? text, IWin32Window window, Point point)
    {
        _shown = text ?? "";
        base.Show(text, window, point, 8000);
    }

    void OnDraw(object? sender, DrawToolTipEventArgs e)
    {
        if (_owner is not { } owner) return;
        var (title, shortcut, body) = Parts(_shown);
        var bold = RibbonPainter.Font(owner, 12.5f, bold: true);
        var plain = RibbonPainter.Font(owner, 12.5f);
        using (var back = new SolidBrush(Graphite.MenuSurface)) e.Graphics.FillRectangle(back, e.Bounds);
        using (var border = new Pen(Graphite.MenuBorder)) e.Graphics.DrawRectangle(border, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
        var x = owner.LogicalToDeviceUnits(9);
        var y = owner.LogicalToDeviceUnits(7);
        TextRenderer.DrawText(e.Graphics, title, bold, new Point(x, y), Graphite.TabActiveText, TextFormatFlags.NoPrefix);
        if (shortcut.Length > 0)
            TextRenderer.DrawText(e.Graphics, shortcut, plain, new Point(x + TextRenderer.MeasureText(title, bold).Width + owner.LogicalToDeviceUnits(10), y), Graphite.Muted, TextFormatFlags.NoPrefix);
        if (body.Length == 0) return;
        var top = y + bold.Height + owner.LogicalToDeviceUnits(2);
        TextRenderer.DrawText(e.Graphics, body, plain, new Rectangle(x, top, e.Bounds.Width - 2 * x, e.Bounds.Height - top), Graphite.BarText, Wrapped);
    }
}
