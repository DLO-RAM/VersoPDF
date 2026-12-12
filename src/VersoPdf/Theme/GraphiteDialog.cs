using VersoPdf.Windowing;

namespace VersoPdf.Theme;

// The application's own dialogs (F19) in Graphite (F18); Windows colours in high contrast.
public class GraphiteDialog : Form
{
    public GraphiteDialog()
    {
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ShowIcon = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        BackColor = Graphite.Pick(Graphite.PdfBar, SystemColors.Control);
        ForeColor = Graphite.Pick(Graphite.Text, SystemColors.ControlText);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (Graphite.Applied)
            _ = NativeWindows.UseDarkTitleBar(Handle, Graphite.ToColorRef(Graphite.Title), Graphite.ToColorRef(Graphite.TitleText), Graphite.ToColorRef(Graphite.Separator));
    }

    // Banner, error panel and dialog buttons (F18); standard buttons in high contrast.
    public static Button ThemedButton(string text) => Themed(new Button(), text);

    public static Button Themed(Button b, string text)
    {
        ArgumentNullException.ThrowIfNull(b);
        b.Text = text;
        b.AutoSize = true;
        if (!Graphite.Applied) return b;
        b.FlatStyle = FlatStyle.Flat;
        b.BackColor = Graphite.Hover;
        b.ForeColor = Graphite.Text;
        b.FlatAppearance.BorderColor = Graphite.FieldBorder;
        b.FlatAppearance.MouseOverBackColor = Graphite.TabActive;
        b.FlatAppearance.MouseDownBackColor = Graphite.TabActive;
        return b;
    }
}
