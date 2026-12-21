using System.Drawing.Drawing2D;
using VersoPdf.Theme;

namespace VersoPdf.Ribbon;

// How a button is drawn now: in the full ribbon, icon over label (Large) or beside it (Small), or the icon alone; on one line, icon and label or the
// icon alone.
enum RibbonLook
{
    Large,
    LargeIcon,
    Small,
    Line,
    LineIcon,
}

// F29: a command of the ribbon, the quick buttons or the bottom bar.
class RibbonButton : ToolStripButton
{
    public RibbonButton(RibbonCommand command)
    {
        Spec = command;
        Name = command.Id;
        Text = command.Label();
        AccessibleName = Text;
        AccessibleDescription = command.Tip();
        DisplayStyle = ToolStripItemDisplayStyle.ImageAndText;
        ToolTipText = RibbonToolTip.Text(Text, command.Shortcut?.Invoke(), command.Tip());
    }

    public RibbonCommand Spec { get; }
    internal bool Primary { get; init; }
    internal bool Small { get; init; }
    // Its label goes before the others when there is no room.
    internal bool Optional { get; init; }
    // A small accent dot on the icon (Save, with changes not saved).
    internal bool Dot { get; set; }
    public bool Dimmed { get; private set; }

    internal RibbonLook Look { get; set; } = RibbonLook.LineIcon;

    public void Apply(RibbonItemState state)
    {
        if (Enabled == state.Enabled && Checked == state.On && Dimmed == state.Dimmed) return;
        Enabled = state.Enabled;
        Checked = state.On;
        Dimmed = state.Dimmed;
        Invalidate();
    }

    public int WidthOf(RibbonLook look)
    {
        var strip = (RibbonStrip)Owner!;
        var label = RibbonPainter.TextWidth(Text ?? "", LabelFont(look));
        return look switch
        {
            RibbonLook.Large => Math.Max(strip.Scaled(58), label + strip.Scaled(14)),
            RibbonLook.LargeIcon => strip.Scaled(44),
            RibbonLook.Small => label + strip.Scaled(38),
            RibbonLook.Line => label + strip.Scaled(45),
            _ => strip.Scaled(Small ? 32 : 34),
        };
    }

    Font LabelFont(RibbonLook look) => RibbonPainter.Font((Control)Owner!, look == RibbonLook.Line ? 12.5f : 12f, Primary);

    protected override void OnPaint(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (Owner is not RibbonStrip strip) return;
        var g = e.Graphics;
        var r = new Rectangle(Point.Empty, Size);
        var (ink, accent) = RibbonPainter.Back(g, this, r, Checked, Primary, Dimmed);
        var side = strip.Scaled(Look switch
        {
            RibbonLook.Large or RibbonLook.LargeIcon => 25,
            RibbonLook.Small => 16,
            RibbonLook.Line => 20,
            _ => 18,
        });
        var stroke = Look switch
        {
            RibbonLook.Large or RibbonLook.LargeIcon => 1.35f,
            RibbonLook.Small => 1.7f,
            _ => 1.5f,
        };
        Rectangle at;
        if (Look == RibbonLook.Large)
        {
            var gap = strip.Scaled(5);
            var line = strip.Scaled(16);
            var top = (r.Height - side - gap - line) / 2;
            at = new Rectangle((r.Width - side) / 2, top, side, side);
            TextRenderer.DrawText(g, Text, LabelFont(Look), new Rectangle(0, top + side + gap, r.Width, line), ink,
                RibbonPainter.OneLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        else if (Look is RibbonLook.Small or RibbonLook.Line)
        {
            var left = strip.Scaled(Look == RibbonLook.Small ? 6 : 8);
            at = new Rectangle(left, (r.Height - side) / 2, side, side);
            var from = left + side + strip.Scaled(7);
            TextRenderer.DrawText(g, Text, LabelFont(Look), new Rectangle(from, 0, r.Width - from, r.Height), ink, RibbonPainter.OneLine | TextFormatFlags.VerticalCenter);
        }
        else
            at = new Rectangle((r.Width - side) / 2, (r.Height - side) / 2, side, side);
        RibbonIcons.Draw(g, Spec.Icon, at, ink, accent, stroke);
        if (Dot && Enabled) DrawDot(g, strip, at);
    }

    static void DrawDot(Graphics g, RibbonStrip strip, Rectangle icon)
    {
        var dot = strip.Scaled(7);
        var x = icon.Right - dot / 2f;
        var y = icon.Top - dot / 2f + 1;
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var ring = new SolidBrush(RibbonPainter.Bar);
        g.FillEllipse(ring, x - 1.5f, y - 1.5f, dot + 3, dot + 3);
        using var brush = new SolidBrush(RibbonPainter.Accent);
        g.FillEllipse(brush, x, y, dot, dot);
        g.SmoothingMode = smoothing;
    }
}

// A small arrow or icon with no command of its own: opens a menu of the ribbon.
sealed class RibbonGlyph : ToolStripButton
{
    readonly int _side;

    public RibbonGlyph(string id, string icon, string name, string? shortcut, string? tip, int side)
    {
        Name = id;
        Glyph = icon;
        Text = name;
        AccessibleName = name;
        ToolTipText = RibbonToolTip.Text(name, shortcut, tip);
        _side = side;
    }

    internal string Glyph { get; set; }

    protected override void OnPaint(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (Owner is not RibbonStrip strip) return;
        var (ink, accent) = RibbonPainter.Back(e.Graphics, this, new Rectangle(Point.Empty, Size), on: false, primary: false, dimmed: false);
        var side = strip.Scaled(_side);
        RibbonIcons.Draw(e.Graphics, Glyph, new Rectangle((Width - side) / 2, (Height - side) / 2, side, side), ink, accent, _side < 14 ? 2f : 1.5f);
    }
}

// A colour of the tool in use.
sealed class RibbonSwatch : ToolStripButton
{
    static readonly Color[] s_wheel =
    [
        Color.FromArgb(0xe8, 0x5d, 0x4a),
        Color.FromArgb(0xe0, 0xa8, 0x5c),
        Color.FromArgb(0x5f, 0xb8, 0x6a),
        Color.FromArgb(0x4f, 0x9d, 0xe0),
        Color.FromArgb(0x9a, 0x76, 0xd6),
    ];

    public RibbonSwatch(string id, string name, Color color)
    {
        Name = id;
        Text = name;
        AccessibleName = name;
        ToolTipText = name;
        Color = color;
    }

    internal Color Color { get; set; }
    // The button of any other colour: a ring of colours around the one in use.
    internal bool Any { get; init; }

    protected override void OnPaint(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (Owner is not RibbonStrip strip) return;
        var g = e.Graphics;
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var side = strip.Scaled(20);
        var r = new Rectangle((Width - side) / 2, (Height - side) / 2, side, side);
        if (Any)
        {
            for (var i = 0; i < s_wheel.Length; i++)
            {
                using var slice = new SolidBrush(s_wheel[i]);
                g.FillPie(slice, r, i * 72f - 90, 73f);
            }
            var inner = strip.Scaled(5);
            using var centre = new SolidBrush(Checked ? Color : RibbonPainter.Card);
            g.FillEllipse(centre, r.X + inner, r.Y + inner, side - 2 * inner, side - 2 * inner);
        }
        else
        {
            using var brush = new SolidBrush(Color);
            g.FillEllipse(brush, r);
            using var edge = new Pen(Color.FromArgb(70, Color.GetBrightness() < 0.3f ? Color.White : Color.Black));
            g.DrawEllipse(edge, r);
        }
        if (Checked || Selected)
        {
            var gap = strip.Scaled(3);
            using var ring = new Pen(Checked ? RibbonPainter.Bright : RibbonPainter.Muted, strip.Scaled(2));
            g.DrawEllipse(ring, r.X - gap, r.Y - gap, side + 2 * gap, side + 2 * gap);
        }
        g.SmoothingMode = smoothing;
    }
}

// Two lines of text: what the page commands act on, how many areas are marked.
sealed class RibbonInfo : ToolStripLabel
{
    const TextFormatFlags Flags = RibbonPainter.OneLine | TextFormatFlags.VerticalCenter;
    string _title = "";
    string _line = "";

    public RibbonInfo(string id)
    {
        Name = id;
    }

    internal bool OneLine { get; set; }

    public bool Set(string title, string line)
    {
        if (title == _title && line == _line) return false;
        (_title, _line) = (title, line);
        Text = title + " " + line;
        AccessibleName = Text;
        ToolTipText = line;
        return true;
    }

    public int NeededWidth()
    {
        var strip = (RibbonStrip)Owner!;
        var title = RibbonPainter.TextWidth(_title, RibbonPainter.Font(strip, 13f, bold: true));
        return strip.Scaled(20) + (OneLine ? title : Math.Max(title, RibbonPainter.TextWidth(_line, RibbonPainter.Font(strip, 12f))));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (Owner is not RibbonStrip strip) return;
        var left = strip.Scaled(10);
        var bold = RibbonPainter.Font(strip, 13f, bold: true);
        if (OneLine)
        {
            TextRenderer.DrawText(e.Graphics, _title, bold, new Rectangle(left, 0, Width - left, Height), RibbonPainter.Bright, Flags);
            return;
        }
        var middle = Height / 2;
        var line = strip.Scaled(19);
        TextRenderer.DrawText(e.Graphics, _title, bold, new Rectangle(left, middle - line, Width - left, line), RibbonPainter.Bright, Flags);
        TextRenderer.DrawText(e.Graphics, _line, RibbonPainter.Font(strip, 12f), new Rectangle(left, middle, Width - left, line), RibbonPainter.Muted, Flags);
    }
}

// A slider with its name (thickness, size, zoom). The mouse never takes the focus from the document.
sealed class RibbonSliderItem : ToolStripControlHost
{
    public RibbonSliderItem(string id, string label)
        : base(new SliderControl { AccessibleName = label })
    {
        Name = id;
        Label = label;
        AccessibleName = label;
        Slider.Changed += (_, value) => ValueChanged?.Invoke(this, value);
    }

    public event EventHandler<int>? ValueChanged;

    internal string Label { get; }
    public int Value => Slider.Value;

    SliderControl Slider => (SliderControl)Control;

    public void Set(int min, int max, int value) => Slider.Set(min, max, value);

    public void ShowLabel(bool show, int width)
    {
        Slider.Label = show ? Label : "";
        Slider.LabelWidth = width;
    }

    sealed class SliderControl : Control
    {
        int _min;
        int _max = 100;

        public SliderControl()
        {
            SetStyle(ControlStyles.Selectable, false);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            AccessibleRole = AccessibleRole.Slider;
            TabStop = false;
        }

        public event EventHandler<int>? Changed;

        public int Value { get; private set; }
        internal string Label { get; set; } = "";
        internal int LabelWidth { get; set; }

        public void Set(int min, int max, int value)
        {
            value = Math.Clamp(value, min, max);
            if (Capture || (min, max, value) == (_min, _max, Value)) return; // while the user drags it, the value comes from here
            (_min, _max, Value) = (min, max, value);
            Invalidate();
        }

        Rectangle Track()
        {
            var knob = LogicalToDeviceUnits(13);
            var left = LabelWidth > 0 ? LabelWidth + LogicalToDeviceUnits(8) : 0;
            return new Rectangle(left + knob / 2, Height / 2, Math.Max(1, Width - left - knob), 1);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            var track = Track();
            if (Label.Length > 0)
                TextRenderer.DrawText(g, Label, RibbonPainter.Font(this, 12f), new Rectangle(0, 0, LabelWidth, Height), RibbonPainter.Muted, RibbonPainter.OneLine | TextFormatFlags.VerticalCenter);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var x = track.X + track.Width * (float)(Value - _min) / Math.Max(1, _max - _min);
            float thick = Math.Max(2, LogicalToDeviceUnits(3));
            using var rest = new Pen(Graphite.Pick(Graphite.FieldBorder, SystemColors.ControlDark), thick) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(rest, track.X, track.Y, track.Right, track.Y);
            using var done = new Pen(RibbonPainter.Accent, thick) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(done, track.X, track.Y, x, track.Y);
            var knob = LogicalToDeviceUnits(13);
            using var brush = new SolidBrush(RibbonPainter.Accent);
            g.FillEllipse(brush, x - knob / 2f, track.Y - knob / 2f, knob, knob);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) MoveTo(e.X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (Capture && e.Button == MouseButtons.Left) MoveTo(e.X);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            SetByUser(Value + Math.Sign(e.Delta) * Math.Max(1, (_max - _min) / 20));
        }

        void MoveTo(int x)
        {
            var track = Track();
            SetByUser(_min + (int)Math.Round((x - track.X) * (double)(_max - _min) / track.Width));
        }

        void SetByUser(int value)
        {
            value = Math.Clamp(value, _min, _max);
            if (value == Value) return;
            Value = value;
            Invalidate();
            Changed?.Invoke(this, value);
        }
    }
}
