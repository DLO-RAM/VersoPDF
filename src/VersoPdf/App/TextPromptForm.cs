using VersoPdf.Localization;
using VersoPdf.Theme;

namespace VersoPdf.App;

// IUserPrompt.AskText: one line of text, OK / Cancel (Enter / Esc).
public sealed class TextPromptForm : GraphiteDialog
{
    readonly TextBox _text;

    public TextPromptForm(string title, string initial)
    {
        Text = Strings.AppTitle;
        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
        };
        var label = new Label
        {
            Text = title,
            AutoSize = true,
            Margin = new Padding(3, 3, 3, 6),
        };
        _text = new TextBox
        {
            Text = initial,
            Width = LogicalToDeviceUnits(320),
            Margin = new Padding(3, 3, 3, 12),
            BackColor = Graphite.Pick(Graphite.Field, SystemColors.Window),
            ForeColor = Graphite.Pick(Graphite.Text, SystemColors.WindowText),
            BorderStyle = BorderStyle.FixedSingle,
        };
        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            Dock = DockStyle.Fill,
            WrapContents = false,
        };
        var cancel = ThemedButton(Strings.ButtonCancel);
        cancel.DialogResult = DialogResult.Cancel;
        var ok = ThemedButton(Strings.ButtonOk);
        ok.DialogResult = DialogResult.OK;
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        layout.Controls.Add(label);
        layout.Controls.Add(_text);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    public string Value => _text.Text;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _text.SelectAll();
        _text.Focus();
    }
}
