using System.Drawing.Drawing2D;
using VersoPdf.Localization;
using VersoPdf.Signatures;
using VersoPdf.Theme;

namespace VersoPdf.App;

// F32, IUserPrompt.AskNewSignature: draw a signature on a white pad (mouse, pen or finger: Windows gives touch and pen as mouse
// input), or type a name shown in each handwriting font; black or blue ink; the name it gets in the Sign menu. Save gives Draft.
public sealed class SignatureCreateForm : GraphiteDialog
{
    // Logical pixels.
    const int AreaWidth = 520;
    const int AreaHeight = 190;

    readonly IReadOnlyList<string> _fonts;
    readonly Button _drawMode;
    readonly Button _typeMode;
    readonly Panel _drawPanel;
    readonly Panel _typePanel;
    readonly Button _undo;
    readonly Button _clear;
    readonly Button _black;
    readonly Button _blue;
    readonly TextBox _typed;
    readonly ListBox _styles;
    readonly TextBox _name;
    readonly Label _nameProblem;
    readonly Button _save;
    readonly List<Font> _previewFonts = [];
    bool _typing;
    bool _nameEdited;
    bool _settingName;
    Color _ink = SignatureDrawing.Black;

    public SignatureCreateForm(IReadOnlyList<string> fonts)
    {
        ArgumentNullException.ThrowIfNull(fonts);
        _fonts = fonts;
        Text = Strings.SignatureCreateTitle;
        var areaSize = new Size(LogicalToDeviceUnits(AreaWidth), LogicalToDeviceUnits(AreaHeight));

        _drawMode = ThemedButton(Strings.SignatureDraw);
        _typeMode = ThemedButton(Strings.SignatureType);
        _drawMode.Click += (_, _) => SetMode(typing: false);
        _typeMode.Click += (_, _) => SetMode(typing: true);
        _typeMode.Enabled = fonts.Count > 0;
        var modes = Row(_drawMode, _typeMode);

        Pad = new SignaturePad { Size = areaSize, Margin = Padding.Empty };
        Pad.Changed += (_, _) => UpdateState();
        _undo = ThemedButton(Strings.SignatureUndo);
        _clear = ThemedButton(Strings.SignatureClear);
        _undo.Click += (_, _) => Pad.Undo();
        _clear.Click += (_, _) => Pad.Clear();
        _drawPanel = new Panel { Size = areaSize, Margin = Padding.Empty };
        _drawPanel.Controls.Add(Pad);

        _typed = Field(LogicalToDeviceUnits(AreaWidth));
        _typed.PlaceholderText = Strings.SignatureYourName;
        _typed.TextChanged += (_, _) => TypedChanged();
        _styles = new ListBox
        {
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = LogicalToDeviceUnits(46),
            IntegralHeight = false,
            BorderStyle = BorderStyle.None,
            BackColor = Graphite.Pick(Graphite.PdfBar, SystemColors.Window),
            Location = new Point(0, _typed.Height + LogicalToDeviceUnits(8)),
            Size = new Size(areaSize.Width, areaSize.Height - _typed.Height - LogicalToDeviceUnits(8)),
            AccessibleName = Strings.SignatureStyle,
        };
        foreach (var f in fonts)
        {
            _styles.Items.Add(f);
            _previewFonts.Add(new Font(f, 20f));
        }
        if (fonts.Count > 0) _styles.SelectedIndex = 0;
        _styles.DrawItem += DrawStyle;
        _styles.SelectedIndexChanged += (_, _) => _styles.Invalidate();
        _typePanel = new Panel { Size = areaSize, Margin = Padding.Empty, Visible = false };
        _typePanel.Controls.Add(_typed);
        _typePanel.Controls.Add(_styles);

        _black = ThemedButton(Strings.SignatureInkBlack);
        _blue = ThemedButton(Strings.SignatureInkBlue);
        _black.Click += (_, _) => SetInk(SignatureDrawing.Black);
        _blue.Click += (_, _) => SetInk(SignatureDrawing.Blue);
        var inkLabel = new Label { Text = Strings.SignatureInk, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(LogicalToDeviceUnits(16), 0, LogicalToDeviceUnits(4), 0) };
        var tools = new TableLayoutPanel { AutoSize = true, ColumnCount = 5, RowCount = 1, Dock = DockStyle.Fill, Margin = new Padding(0, LogicalToDeviceUnits(8), 0, LogicalToDeviceUnits(8)) };
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        tools.Controls.Add(Row(_undo, _clear), 0, 0);
        tools.Controls.Add(inkLabel, 2, 0);
        tools.Controls.Add(_black, 3, 0);
        tools.Controls.Add(_blue, 4, 0);

        var nameLabel = new Label { Text = Strings.SignatureNameLabel, AutoSize = true, Margin = new Padding(0, LogicalToDeviceUnits(4), 0, LogicalToDeviceUnits(4)) };
        _name = Field(LogicalToDeviceUnits(AreaWidth));
        _name.Text = Strings.SignatureDefaultName;
        _name.TextChanged += (_, _) =>
        {
            if (!_settingName) _nameEdited = true;
            UpdateState();
        };
        _nameProblem = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(LogicalToDeviceUnits(AreaWidth), 0),
            ForeColor = Graphite.Pick(Graphite.Accent, SystemColors.ControlText),
            Margin = new Padding(0, LogicalToDeviceUnits(4), 0, 0),
            UseMnemonic = false,
        };

        _save = ThemedButton(Strings.ButtonSave);
        _save.Click += (_, _) => SaveDraft();
        var cancel = ThemedButton(Strings.ButtonCancel);
        cancel.DialogResult = DialogResult.Cancel;
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, LogicalToDeviceUnits(12), 0, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(_save);

        var area = new Panel { Size = areaSize, Margin = new Padding(0, LogicalToDeviceUnits(8), 0, 0) };
        area.Controls.Add(_drawPanel);
        area.Controls.Add(_typePanel);
        var layout = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Dock = DockStyle.Fill };
        foreach (var c in new Control[] { modes, area, tools, nameLabel, _name, _nameProblem, buttons }) layout.Controls.Add(c);
        Controls.Add(layout);
        AcceptButton = _save;
        CancelButton = cancel;
        SetMode(typing: false);
        SetInk(SignatureDrawing.Black);
    }

    internal SignaturePad Pad { get; }

    // The signature saved, or null (cancelled).
    public SignatureDraft? Draft { get; private set; }

    internal bool CanSave => _save.Enabled;

    internal string NameProblem => _nameProblem.Text;

    internal void SetMode(bool typing)
    {
        _typing = typing && _fonts.Count > 0;
        _drawPanel.Visible = !_typing;
        _typePanel.Visible = _typing;
        _undo.Visible = _clear.Visible = !_typing;
        GraphiteButtons.SetRole(_drawMode, _typing ? GraphiteButtons.Role.Normal : GraphiteButtons.Role.Default);
        GraphiteButtons.SetRole(_typeMode, _typing ? GraphiteButtons.Role.Default : GraphiteButtons.Role.Normal);
        if (_typing) _typed.Focus();
        if (!_nameEdited) SetName(_typing && _typed.Text.Trim().Length > 0 ? _typed.Text.Trim() : Strings.SignatureDefaultName);
        UpdateState();
    }

    internal void SetInk(Color ink)
    {
        _ink = ink;
        Pad.Ink = ink;
        GraphiteButtons.SetRole(_black, ink == SignatureDrawing.Black ? GraphiteButtons.Role.Default : GraphiteButtons.Role.Normal);
        GraphiteButtons.SetRole(_blue, ink == SignatureDrawing.Blue ? GraphiteButtons.Role.Default : GraphiteButtons.Role.Normal);
        _styles.Invalidate();
    }

    internal void Type(string name) => _typed.Text = name;

    internal void SelectStyle(int index) => _styles.SelectedIndex = index;

    internal void SetSignatureName(string name) => _name.Text = name;

    TextBox Field(int width) => new()
    {
        Width = width,
        Margin = Padding.Empty,
        BackColor = Graphite.Pick(Graphite.Field, SystemColors.Window),
        ForeColor = Graphite.Pick(Graphite.Text, SystemColors.WindowText),
        BorderStyle = BorderStyle.FixedSingle,
    };

    static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        row.Controls.AddRange(controls);
        return row;
    }

    void TypedChanged()
    {
        if (!_nameEdited) SetName(_typed.Text.Trim().Length > 0 ? _typed.Text.Trim() : Strings.SignatureDefaultName);
        _styles.Invalidate();
        UpdateState();
    }

    void SetName(string name)
    {
        _settingName = true;
        _name.Text = name;
        _settingName = false;
    }

    void UpdateState()
    {
        var check = SignatureNames.ValidateNew(_name.Text);
        _nameProblem.Text = check == SignatureNameCheck.Ok ? "" : SignatureManager.Explain(check, _name.Text);
        var ink = _typing ? _typed.Text.Trim().Length > 0 && _styles.SelectedIndex >= 0 : Pad.HasInk;
        _save.Enabled = ink && check == SignatureNameCheck.Ok;
        _undo.Enabled = _clear.Enabled = Pad.HasInk;
    }

    void SaveDraft()
    {
        if (!_save.Enabled) return;
        var png = _typing
            ? SignatureDrawing.FromName(_typed.Text, _fonts[_styles.SelectedIndex], _ink)
            : SignatureDrawing.FromStrokes(Pad.Strokes, _ink);
        if (png is null) return;
        Draft = new SignatureDraft(png, _name.Text);
        DialogResult = DialogResult.OK;
    }

    // Each style: the typed name (or the hint) in its font and the chosen ink, on white as on a page; the chosen one has an accent border.
    void DrawStyle(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _previewFonts.Count) return;
        var g = e.Graphics;
        using (var back = new SolidBrush(_styles.BackColor)) g.FillRectangle(back, e.Bounds);
        var inset = LogicalToDeviceUnits(3);
        var card = Rectangle.Inflate(e.Bounds, -inset, -inset);
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = GraphiteRenderer.Rounded(card, LogicalToDeviceUnits(Graphite.Radius)))
        {
            g.FillPath(Brushes.White, path);
            var selected = e.Index == _styles.SelectedIndex;
            using var pen = new Pen(selected ? Graphite.Pick(Graphite.Accent, SystemColors.Highlight) : Color.FromArgb(0xd9, 0xd9, 0xd9), selected ? LogicalToDeviceUnits(2) : 1);
            g.DrawPath(pen, path);
        }
        g.SmoothingMode = smoothing;
        var text = _typed.Text.Trim().Length > 0 ? _typed.Text.Trim() : Strings.SignatureYourName;
        var color = _typed.Text.Trim().Length > 0 ? _ink : Color.FromArgb(0x9a, 0x9d, 0xa4);
        var area = Rectangle.Inflate(card, -LogicalToDeviceUnits(12), 0);
        var clip = g.Clip;
        g.SetClip(Rectangle.Inflate(card, -LogicalToDeviceUnits(2), -LogicalToDeviceUnits(2)));
        TextRenderer.DrawText(g, text, _previewFonts[e.Index], area, color,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoClipping);
        g.Clip = clip;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var f in _previewFonts) f.Dispose();
        }
        base.Dispose(disposing);
    }
}

// F32: the white pad: strokes recorded in logical pixels (as SignatureDrawing.FromStrokes takes them), drawn as they are made.
sealed class SignaturePad : Control
{
    readonly List<List<PointF>> _strokes = [];
    List<PointF>? _current;
    Color _ink = SignatureDrawing.Black;

    public SignaturePad()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White;
        Cursor = Cursors.Cross;
        AccessibleName = Localization.Strings.SignaturePadHint;
        AccessibleRole = AccessibleRole.Graphic;
    }

    public event EventHandler? Changed;

    public IReadOnlyList<IReadOnlyList<PointF>> Strokes => _strokes;

    public bool HasInk => _strokes.Count > 0;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color Ink
    {
        get => _ink;
        set
        {
            _ink = value;
            Invalidate();
        }
    }

    public void Undo()
    {
        if (_strokes.Count == 0) return;
        _strokes.RemoveAt(_strokes.Count - 1);
        Invalidate();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        if (_strokes.Count == 0) return;
        _strokes.Clear();
        Invalidate();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    PointF Logical(Point p) => new(p.X * 96f / DeviceDpi, p.Y * 96f / DeviceDpi);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Capture = true;
        _current = [Logical(e.Location)];
        _strokes.Add(_current);
        Invalidate();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseMove(e);
        if (_current is null) return;
        var p = Logical(e.Location);
        var last = _current[^1];
        if (Math.Abs(p.X - last.X) + Math.Abs(p.Y - last.Y) < 0.75f) return;
        _current.Add(p);
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _current = null;
        Capture = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Color.White);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = GraphiteRenderer.Rounded(r, LogicalToDeviceUnits(Theme.Graphite.Radius * 2)))
            g.FillPath(Brushes.White, path);
        var baseline = (int)(Height * 0.72);
        var left = LogicalToDeviceUnits(24);
        using (var line = new Pen(Color.FromArgb(0xd0, 0xd0, 0xd0)))
            g.DrawLine(line, left, baseline, Width - left, baseline);
        TextRenderer.DrawText(g, "×", Font, new Point(left - LogicalToDeviceUnits(14), baseline - Font.Height), Color.FromArgb(0xa0, 0xa0, 0xa0));
        if (_strokes.Count == 0)
        {
            TextRenderer.DrawText(g, Localization.Strings.SignaturePadHint, Font, new Rectangle(0, 0, Width, baseline), Color.FromArgb(0x9a, 0x9d, 0xa4),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            return;
        }
        var scale = DeviceDpi / 96f;
        g.ScaleTransform(scale, scale);
        using var pen = new Pen(_ink, SignatureDrawing.PenWidth) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var brush = new SolidBrush(_ink);
        foreach (var stroke in _strokes)
        {
            if (stroke.Count == 1)
                g.FillEllipse(brush, stroke[0].X - SignatureDrawing.PenWidth / 2, stroke[0].Y - SignatureDrawing.PenWidth / 2, SignatureDrawing.PenWidth, SignatureDrawing.PenWidth);
            else if (stroke.Count == 2)
                g.DrawLine(pen, stroke[0], stroke[1]);
            else
                g.DrawCurve(pen, [.. stroke], 0.5f);
        }
    }
}
