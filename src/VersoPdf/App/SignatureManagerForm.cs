using VersoPdf.Flatten;
using VersoPdf.Localization;
using VersoPdf.Signatures;
using VersoPdf.Theme;

namespace VersoPdf.App;

// F19: "Manage signatures". A list of labels (the default one tagged), no preview (the host never decodes an image).
// Every action goes through SignatureManager; the list is read again after each one and when the dialog comes back to the front.
public sealed class SignatureManagerForm : GraphiteDialog
{
    readonly SignatureManager _manager;
    readonly ListBox _list;
    readonly Button _setDefault;
    readonly Button _rename;
    readonly Button _delete;
    string? _defaultId;

    public SignatureManagerForm(SignatureManager manager)
    {
        ArgumentNullException.ThrowIfNull(manager);
        _manager = manager;
        Text = Strings.SignatureManagerTitle;
        KeyPreview = true;
        _list = new ListBox
        {
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = LogicalToDeviceUnits(30),
            Width = LogicalToDeviceUnits(320),
            Height = LogicalToDeviceUnits(240),
            IntegralHeight = false,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Graphite.Pick(Graphite.Field, SystemColors.Window),
            ForeColor = Graphite.Pick(Graphite.Text, SystemColors.WindowText),
            Margin = new Padding(3, 3, 12, 3),
        };
        _list.DrawItem += DrawItem;
        _list.SelectedIndexChanged += (_, _) => UpdateButtons();
        _list.DoubleClick += (_, _) => Run(() => _manager.SetDefault(SelectedId));
        _setDefault = Command(Strings.ButtonSetDefault, () => _manager.SetDefault(SelectedId));
        _rename = Command(Strings.ButtonRename, () => _manager.Rename(this, SelectedId));
        _delete = Command(Strings.ButtonDelete, () => _manager.Delete(this, SelectedId));
        var add = Command(Strings.ButtonAdd, _manager.Add);
        var folder = Command(Strings.ButtonOpenFolder, _manager.OpenFolder);
        var close = ThemedButton(Strings.ButtonClose);
        close.DialogResult = DialogResult.Cancel;
        CancelButton = close;
        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
        };
        foreach (var b in new[] { _setDefault, _rename, _delete, add, folder, close })
        {
            b.MinimumSize = new Size(LogicalToDeviceUnits(120), 0);
            buttons.Controls.Add(b);
        }
        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
        };
        layout.Controls.Add(_list, 0, 0);
        layout.Controls.Add(buttons, 1, 0);
        Controls.Add(layout);
        Fill(null);
    }

    string SelectedId => _list.SelectedItem is SignatureImage s ? s.Id : "";

    Button Command(string text, Action action)
    {
        var b = ThemedButton(text);
        b.Click += (_, _) => Run(action);
        return b;
    }

    // Runs an action, then shows the list again, keeping the selected file when it is still there.
    void Run(Action action)
    {
        var selected = _list.SelectedItem is SignatureImage s ? s.Id : null;
        action();
        Fill(selected);
    }

    void Fill(string? selectedId)
    {
        _manager.Refresh();
        _defaultId = _manager.EffectiveDefault?.Id;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var item in _manager.Items) _list.Items.Add(item);
        _list.EndUpdate();
        var index = _manager.Items.ToList().FindIndex(i => i.Id == selectedId);
        _list.SelectedIndex = index >= 0 ? index : _list.Items.Count > 0 ? 0 : -1;
        UpdateButtons();
    }

    void UpdateButtons()
    {
        var any = _list.SelectedIndex >= 0;
        _setDefault.Enabled = any;
        _rename.Enabled = any;
        _delete.Enabled = any;
    }

    // Files added or removed by hand while the dialog is open.
    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        Fill(_list.SelectedItem is SignatureImage s ? s.Id : null);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnKeyDown(e);
        if (_list.SelectedIndex < 0) return;
        if (e.KeyCode == Keys.F2)
        {
            e.Handled = true;
            Run(() => _manager.Rename(this, SelectedId));
        }
        else if (e.KeyCode == Keys.Delete)
        {
            e.Handled = true;
            Run(() => _manager.Delete(this, SelectedId));
        }
    }

    // Label on the left, "Default" dimmed on the right of the effective default.
    void DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _list.Items.Count || _list.Items[e.Index] is not SignatureImage item) return;
        var selected = (e.State & DrawItemState.Selected) != 0;
        var back = selected ? Graphite.Pick(Graphite.Hover, SystemColors.Highlight) : _list.BackColor;
        var fore = selected ? Graphite.Pick(Graphite.Text, SystemColors.HighlightText) : _list.ForeColor;
        using (var brush = new SolidBrush(back)) e.Graphics.FillRectangle(brush, e.Bounds);
        var inset = LogicalToDeviceUnits(8);
        var text = new Rectangle(e.Bounds.X + inset, e.Bounds.Y, e.Bounds.Width - 2 * inset, e.Bounds.Height);
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        var isDefault = _defaultId == item.Id;
        var tagWidth = 0;
        if (isDefault)
        {
            var tag = Strings.SignatureDefaultTag;
            tagWidth = TextRenderer.MeasureText(e.Graphics, tag, _list.Font).Width + inset;
            TextRenderer.DrawText(e.Graphics, tag, _list.Font, text, Graphite.Pick(Graphite.Muted, fore), flags | TextFormatFlags.Right);
        }
        TextRenderer.DrawText(e.Graphics, DisplayText.Sanitize(item.Label), _list.Font, text with { Width = text.Width - tagWidth }, fore, flags);
        if ((e.State & DrawItemState.Focus) != 0) e.DrawFocusRectangle();
    }
}
