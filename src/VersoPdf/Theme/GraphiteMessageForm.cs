namespace VersoPdf.Theme;

public enum MessageKind { Info, Error, Question }

// F18: the application's messages and questions in Graphite, in place of Windows' MessageBox and TaskDialog (IUserPrompt): an icon,
// the title when the text starts with one (a first line, then an empty line), the text, and the buttons, in the given order, on a
// band at the bottom. Enter presses the focused button, at first the safe choice (accent border); Esc and the close box dismiss the
// box; Ctrl+C copies the text, as Windows' boxes do. Long names wrap inside the text width; "&" is shown as is.
public sealed class GraphiteMessageForm : GraphiteDialog
{
    // Logical pixels.
    const int TextWidth = 420;
    const int Gap = 24;

    readonly Button[] _buttons;
    readonly int _safe;
    readonly string _text;
    readonly Action<string> _copyText;
    bool _chosen;

    // copyText: Ctrl+C (default: the clipboard).
    public GraphiteMessageForm(string text, MessageKind kind, IReadOnlyList<string> buttons, int safe, Action<string>? copyText = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(buttons);
        if (buttons.Count == 0) throw new ArgumentException("no button", nameof(buttons));
        ArgumentOutOfRangeException.ThrowIfNegative(safe);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(safe, buttons.Count);
        _text = text;
        _copyText = copyText ?? Clipboard.SetText;
        _safe = safe;
        Chosen = Dismissed;
        Text = Localization.Strings.AppTitle;
        Padding = Padding.Empty;
        KeyPreview = true;
        (Title, Body) = Split(text);

        var width = LogicalToDeviceUnits(TextWidth);
        var texts = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Margin = Padding.Empty,
        };
        if (Title is not null)
        {
            TitleLabel = new WrappedText(Title, new Font(Font.FontFamily, 12f, FontStyle.Bold), ForeColor, width)
            {
                Margin = new Padding(0, 0, 0, LogicalToDeviceUnits(8)),
            };
            texts.Controls.Add(TitleLabel);
        }
        BodyLabel = new WrappedText(Body, Font, Graphite.Pick(Title is null ? Graphite.Text : Graphite.PdfBarText, SystemColors.ControlText), width)
        {
            Margin = Padding.Empty,
        };
        texts.Controls.Add(BodyLabel);

        var content = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Dock = DockStyle.Fill,
            Padding = new Padding(LogicalToDeviceUnits(Gap), LogicalToDeviceUnits(20), LogicalToDeviceUnits(Gap), LogicalToDeviceUnits(20)),
            Margin = Padding.Empty,
        };
        if (Icons.Glyph(kind) is { } glyph)
        {
            content.Controls.Add(new Label
            {
                Text = glyph,
                Font = new Font(Icons.Family!, 20f),
                ForeColor = Graphite.Pick(kind == MessageKind.Info ? Graphite.Text : Graphite.Accent, SystemColors.ControlText),
                AutoSize = true,
                UseMnemonic = false,
                Margin = new Padding(0, LogicalToDeviceUnits(2), LogicalToDeviceUnits(16), 0),
                AccessibleRole = AccessibleRole.Graphic,
                AccessibleName = kind.ToString(),
            }, 0, 0);
        }
        content.Controls.Add(texts, 1, 0);

        var band = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Dock = DockStyle.Fill,
            BackColor = Graphite.Pick(Graphite.Bar, SystemColors.Control),
            Padding = new Padding(LogicalToDeviceUnits(Gap - 3), LogicalToDeviceUnits(12), LogicalToDeviceUnits(Gap - 3), LogicalToDeviceUnits(12)),
            Margin = Padding.Empty,
        };
        _buttons = new Button[buttons.Count];
        for (var i = 0; i < buttons.Count; i++)
        {
            var index = i;
            var b = ThemedButton(buttons[i]);
            b.UseMnemonic = false;
            b.Click += (_, _) => Choose(index);
            _buttons[i] = b;
        }
        for (var i = buttons.Count - 1; i >= 0; i--) band.Controls.Add(_buttons[i]);
        GraphiteButtons.SetRole(_buttons[safe], GraphiteButtons.Role.Default);

        var root = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        root.Controls.Add(content, 0, 0);
        root.Controls.Add(band, 0, 1);
        Controls.Add(root);
    }

    public const int Dismissed = -1;

    // The index of the button pressed, or Dismissed (Esc, the close box).
    public int Chosen { get; private set; }

    internal string? Title { get; }

    internal string Body { get; }

    internal WrappedText? TitleLabel { get; }

    internal WrappedText BodyLabel { get; }

    internal IReadOnlyList<Button> Buttons => _buttons;

    internal static (string? Title, string Body) Split(string text)
    {
        var normal = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        var cut = normal.IndexOf("\n\n", StringComparison.Ordinal);
        if (cut <= 0 || normal.AsSpan(0, cut).Contains('\n')) return (null, normal);
        return (normal[..cut], normal[(cut + 2)..]);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ActiveControl = _buttons[_safe];
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.C))
        {
            try
            {
                _copyText(_text);
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
            } // the clipboard is held by another program: nothing copied, as with Windows' boxes
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape:
                Choose(Dismissed);
                return true;
            case Keys.Enter:
                Choose(ActiveControl is Button b && Array.IndexOf(_buttons, b) is var i and >= 0 ? i : _safe);
                return true;
            default:
                return base.ProcessDialogKey(keyData);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_chosen) Chosen = Dismissed;
        base.OnFormClosing(e);
    }

    void Choose(int index)
    {
        _chosen = true;
        Chosen = index;
        DialogResult = DialogResult.OK;
    }

    // Segoe Fluent Icons (Windows 11) or Segoe MDL2 Assets (Windows 10); no icon without either.
    static class Icons
    {
        static readonly Lazy<string?> s_family = new(() =>
        {
            using var installed = new System.Drawing.Text.InstalledFontCollection();
            return new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" }.FirstOrDefault(n => installed.Families.Any(f => f.Name == n));
        });

        public static string? Family => s_family.Value;

        public static string? Glyph(MessageKind kind) => Family is null ? null : kind switch
        {
            MessageKind.Error => "\uE783",
            MessageKind.Question => "\uE9CE",
            _ => "\uE946",
        };
    }
}

// Text that wraps at the given width, a word longer than a line included (DT_WORDBREAK breaks it), with "&" shown as is.
sealed class WrappedText : Control
{
    const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.Left;

    readonly int _width;

    public WrappedText(string text, Font font, Color color, int width)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        Text = text;
        Font = font;
        ForeColor = color;
        BackColor = Color.Transparent;
        _width = width;
        AccessibleRole = AccessibleRole.StaticText;
        AccessibleName = text;
        Size = Measure();
    }

    internal Size Measure()
    {
        var size = TextRenderer.MeasureText(Text, Font, new Size(_width, int.MaxValue), Flags);
        return new Size(Math.Min(size.Width, _width), size.Height);
    }

    public override Size GetPreferredSize(Size proposedSize) => Measure();

    protected override void OnPaint(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor, Flags);
    }
}
