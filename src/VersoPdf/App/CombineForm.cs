using VersoPdf.Documents;
using VersoPdf.Flatten;
using VersoPdf.Localization;
using VersoPdf.Theme;

namespace VersoPdf.App;

// F25: the files to combine and their order. addFiles: the host's dialog (several files). Files dropped here are added too.
public sealed class CombineForm : GraphiteDialog
{
    readonly CombineList _files = new();
    readonly ListBox _list;
    readonly Button _remove;
    readonly Button _up;
    readonly Button _down;
    readonly Button _combine;

    public CombineForm(IReadOnlyList<string> initial, Func<IWin32Window, IReadOnlyList<string>> addFiles)
    {
        ArgumentNullException.ThrowIfNull(initial);
        ArgumentNullException.ThrowIfNull(addFiles);
        foreach (var path in initial) _files.Add([path]); // one by one: an order already chosen is kept
        Text = Strings.CombineTitle;
        KeyPreview = true;
        var hint = new Label
        {
            Text = Strings.CombineHint,
            AutoSize = true,
            MaximumSize = new Size(LogicalToDeviceUnits(520), 0),
            Margin = new Padding(3, 3, 3, 9),
        };
        _list = new ListBox
        {
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = LogicalToDeviceUnits(30),
            Width = LogicalToDeviceUnits(380),
            Height = LogicalToDeviceUnits(270),
            IntegralHeight = false,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Graphite.Pick(Graphite.Field, SystemColors.Window),
            ForeColor = Graphite.Pick(Graphite.Text, SystemColors.WindowText),
            Margin = new Padding(3, 3, 12, 3),
            AccessibleName = Strings.CombineTitle,
        };
        _list.DrawItem += DrawItem;
        _list.SelectedIndexChanged += (_, _) => UpdateButtons();
        var add = Command(Strings.ButtonAddFiles, () => Add(addFiles(this)));
        _remove = Command(Strings.ButtonRemove, Remove);
        _up = Command(Strings.ButtonMoveUp, () => MoveFile(-1));
        _down = Command(Strings.ButtonMoveDown, () => MoveFile(1));
        _combine = ThemedButton(Strings.ButtonCombine);
        _combine.DialogResult = DialogResult.OK;
        var cancel = ThemedButton(Strings.ButtonCancel);
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        AcceptButton = _combine;
        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
        };
        foreach (var b in new[] { add, _remove, _up, _down, _combine, cancel })
        {
            b.MinimumSize = new Size(LogicalToDeviceUnits(120), 0);
            buttons.Controls.Add(b);
        }
        _combine.Margin = new Padding(3, LogicalToDeviceUnits(24), 3, 3);
        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
        };
        layout.Controls.Add(hint, 0, 0);
        layout.SetColumnSpan(hint, 2);
        layout.Controls.Add(_list, 0, 1);
        layout.Controls.Add(buttons, 1, 1);
        Controls.Add(layout);
        FileDrops.AcceptTree(this, Add);
        Fill(0);
    }

    public IReadOnlyList<string> Files => _files.Items;

    static Button Command(string text, Action action)
    {
        var b = ThemedButton(text);
        b.Click += (_, _) => action();
        return b;
    }

    void Add(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        _files.Add(paths);
        Fill(_files.Items.Count - 1);
    }

    void Remove()
    {
        var index = _list.SelectedIndex;
        _files.Remove(index);
        Fill(Math.Min(index, _files.Items.Count - 1));
    }

    void MoveFile(int by) => Fill(_files.Move(_list.SelectedIndex, by));

    void Fill(int selected)
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var path in _files.Items) _list.Items.Add(path);
        _list.EndUpdate();
        _list.SelectedIndex = selected < _list.Items.Count ? selected : -1;
        UpdateButtons();
    }

    void UpdateButtons()
    {
        var index = _list.SelectedIndex;
        _remove.Enabled = index >= 0;
        _up.Enabled = index > 0;
        _down.Enabled = index >= 0 && index < _list.Items.Count - 1;
        _combine.Enabled = _files.CanCombine;
    }

    // Delete removes, Alt+Up and Alt+Down move.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnKeyDown(e);
        if (e.KeyData == Keys.Delete) Remove();
        else if (e.KeyData == (Keys.Alt | Keys.Up)) MoveFile(-1);
        else if (e.KeyData == (Keys.Alt | Keys.Down)) MoveFile(1);
        else return;
        e.Handled = true;
    }

    // "1. name", then its folder dimmed on the right.
    void DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _list.Items.Count || _list.Items[e.Index] is not string path) return;
        var selected = (e.State & DrawItemState.Selected) != 0;
        var fore = selected ? Graphite.Pick(Graphite.Text, SystemColors.HighlightText) : _list.ForeColor;
        using (var brush = new SolidBrush(_list.BackColor)) e.Graphics.FillRectangle(brush, e.Bounds);
        if (selected && Graphite.Applied)
        {
            // F18: a rounded selection, as the other dialogs' lists (GraphiteDialog.DrawListItem) and the menus.
            var smoothing = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var inset = Math.Max(1, e.Bounds.Height / 10);
            using var shape = GraphiteRenderer.Rounded(Rectangle.Inflate(e.Bounds, -inset, -inset / 2), LogicalToDeviceUnits(Graphite.Radius));
            using var brush = new SolidBrush(Graphite.Hover);
            e.Graphics.FillPath(brush, shape);
            e.Graphics.SmoothingMode = smoothing;
        }
        else if (selected)
            e.Graphics.FillRectangle(SystemBrushes.Highlight, e.Bounds);
        var pad = LogicalToDeviceUnits(10);
        var area = new Rectangle(e.Bounds.X + pad, e.Bounds.Y, e.Bounds.Width - 2 * pad, e.Bounds.Height);
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        var name = (e.Index + 1).ToString(System.Globalization.CultureInfo.CurrentCulture) + ". " + DisplayText.Sanitize(Path.GetFileName(path));
        var width = Math.Min(TextRenderer.MeasureText(e.Graphics, name, _list.Font, area.Size, flags).Width, area.Width);
        TextRenderer.DrawText(e.Graphics, name, _list.Font, area with { Width = width }, fore, flags);
        var rest = new Rectangle(area.X + width + pad, area.Y, area.Width - width - pad, area.Height);
        if (rest.Width > LogicalToDeviceUnits(40))
        {
            TextRenderer.DrawText(e.Graphics, DisplayText.Sanitize(Path.GetFileName(Path.GetDirectoryName(path)) ?? ""), _list.Font, rest,
                Graphite.Pick(Graphite.Muted, fore), flags | TextFormatFlags.Right);
        }
        if (!Graphite.Applied && (e.State & DrawItemState.Focus) != 0) e.DrawFocusRectangle();
    }
}
