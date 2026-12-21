using VersoPdf.Documents;
using VersoPdf.Localization;
using VersoPdf.Theme;

namespace VersoPdf.App;

// F26: the password of the copy, typed twice; the current one first when the document has one (the new one may then be left empty).
public sealed class PasswordForm : GraphiteDialog
{
    readonly bool _protectedNow;
    readonly TextBox _current;
    readonly TextBox _new;
    readonly TextBox _again;
    readonly Label _problem;
    readonly Button _ok;

    public PasswordForm(bool protectedNow)
    {
        _protectedNow = protectedNow;
        Text = Strings.PasswordTitle;
        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
        };
        _current = Field(Strings.PasswordCurrent);
        _new = Field(Strings.PasswordNew);
        _again = Field(Strings.PasswordAgain);
        if (protectedNow) AddField(layout, _current);
        AddField(layout, _new);
        AddField(layout, _again);
        var show = new CheckBox
        {
            Text = Strings.PasswordShow,
            AutoSize = true,
            Margin = new Padding(3, 0, 3, 9),
        };
        show.CheckedChanged += (_, _) =>
        {
            foreach (var box in new[] { _current, _new, _again }) box.UseSystemPasswordChar = !show.Checked;
        };
        layout.Controls.Add(show);
        layout.Controls.Add(Note(protectedNow ? Strings.PasswordHintRemove : Strings.PasswordHint));
        _problem = Note("");
        _problem.ForeColor = Graphite.Pick(Graphite.Accent, SystemColors.ControlText);
        _problem.AccessibleRole = AccessibleRole.Alert;
        layout.Controls.Add(_problem);
        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            Dock = DockStyle.Fill,
            WrapContents = false,
        };
        var cancel = ThemedButton(Strings.ButtonCancel);
        cancel.DialogResult = DialogResult.Cancel;
        _ok = ThemedButton(Strings.ButtonSaveCopy);
        _ok.DialogResult = DialogResult.OK;
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(_ok);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        AcceptButton = _ok;
        CancelButton = cancel;
        Check();
    }

    // Null while the fields do not make a valid change.
    public PasswordChange? ToChange()
    {
        if (_protectedNow && _current.Text.Length == 0 || _new.Text != _again.Text) return null;
        var current = _protectedNow ? _current.Text : null;
        if (_protectedNow && _new.Text.Length == 0) return new PasswordChange(current, null);
        return PasswordWriter.Prepare(_new.Text) is { } prepared ? new PasswordChange(current, prepared) : null;
    }

    public string Problem => _problem.Text;

    TextBox Field(string name)
    {
        var box = new TextBox
        {
            UseSystemPasswordChar = true,
            AccessibleName = name,
            Width = LogicalToDeviceUnits(320),
            Margin = new Padding(3, 3, 3, 9),
            BackColor = Graphite.Pick(Graphite.Field, SystemColors.Window),
            ForeColor = Graphite.Pick(Graphite.Text, SystemColors.WindowText),
            BorderStyle = BorderStyle.FixedSingle,
        };
        box.TextChanged += (_, _) => Check();
        return box;
    }

    static void AddField(TableLayoutPanel layout, TextBox box)
    {
        layout.Controls.Add(new Label
        {
            Text = box.AccessibleName,
            AutoSize = true,
            Margin = new Padding(3, 3, 3, 0),
        });
        layout.Controls.Add(box);
    }

    Label Note(string text) => new()
    {
        Text = text,
        AutoSize = true,
        MaximumSize = new Size(LogicalToDeviceUnits(320), 0),
        Margin = new Padding(3, 0, 3, 9),
    };

    // Said once the second field is filled, never while the user is still typing the first one.
    void Check()
    {
        _ok.Enabled = ToChange() is not null;
        _problem.Text = _again.Text.Length == 0 ? ""
            : _new.Text != _again.Text ? Strings.PasswordsDiffer
            : PasswordWriter.Prepare(_new.Text) is null ? Strings.PasswordNotUsable : "";
        _problem.Visible = _problem.Text.Length > 0;
    }
}
