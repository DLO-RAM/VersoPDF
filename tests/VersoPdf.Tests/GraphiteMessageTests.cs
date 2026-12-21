using System.Drawing;
using System.Runtime.InteropServices;
using VersoPdf.Theme;
using Xunit;

namespace VersoPdf.Tests;

// F18: messages and questions in Graphite, in place of Windows' MessageBox and TaskDialog. API:
//   enum MessageKind { Info, Error, Question }
//   sealed class GraphiteMessageForm : GraphiteDialog (string text, MessageKind kind, IReadOnlyList<string> buttons, int safe,
//     Action<string>? copyText = null) ; int Chosen (button index, or Dismissed = -1 for Esc and the close box)
//   internal: Title, Body (a first line followed by an empty line is the title), TitleLabel, BodyLabel, Buttons
//   static GraphiteButtons: the buttons of the dialogs, rounded; the dialog's AcceptButton in the accent.
// Keys go through the window's own message loop, on a desktop of the test's own (PrivateDesktop).
public class GraphiteMessageTests
{
    const int WM_KEYDOWN = 0x0100;
    const int VK_RETURN = 0x0D;
    const int VK_ESCAPE = 0x1B;
    const int VK_TAB = 0x09;

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    static extern bool PostMessage(nint window, int message, nint w, nint l);

    [DllImport("user32.dll")]
    static extern nint GetFocus();

    static void Key(int key)
    {
        PostMessage(GetFocus(), WM_KEYDOWN, key, 1);
        Application.DoEvents();
    }

    static GraphiteMessageForm Shown(string text, string[] buttons, int safe, Action<string>? copy = null)
    {
        var form = new GraphiteMessageForm(text, MessageKind.Question, buttons, safe, copy) { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        form.Show();
        Application.DoEvents();
        return form;
    }

    // The client area: Form.DrawToBitmap draws the whole window, frame and title bar included.
    static Bitmap Client(Form form)
    {
        using var window = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(window, new Rectangle(Point.Empty, form.Size));
        var origin = form.PointToScreen(Point.Empty);
        return window.Clone(new Rectangle(origin.X - form.Left, origin.Y - form.Top, form.ClientSize.Width, form.ClientSize.Height), window.PixelFormat);
    }

    [Trait("Req", "F18")]
    [Theory] // U-F18-12: a first line followed by an empty line is the title; otherwise the whole text is the body
    [InlineData("Title\n\nBody text.", "Title", "Body text.")]
    [InlineData("Title\r\n\r\nBody\nmore.", "Title", "Body\nmore.")]
    [InlineData("One paragraph only.", null, "One paragraph only.")]
    [InlineData("Two lines\nthen\n\nmore.", null, "Two lines\nthen\n\nmore.")]
    public void U_F18_12_the_title_is_the_first_line_before_an_empty_line(string text, string? title, string body)
    {
        var (t, b) = GraphiteMessageForm.Split(text);
        Assert.Equal(title, t);
        Assert.Equal(body, b);
    }

    [Trait("Req", "F18")]
    [Fact] // U-F18-13: the box is drawn in Graphite: its text on PdfBar, the buttons on a Bar band, in the given order
    public void U_F18_13_the_box_is_drawn_in_graphite_with_its_buttons_in_order()
    {
        var (content, band, labels, title) = GraphiteRendererTests.Sta(() =>
        {
            using var form = new GraphiteMessageForm("This file can't be found\n\n\"a.pdf\" is no longer in \"C:\\docs\".", MessageKind.Error, ["Save", "Don't save", "Cancel"], 2);
            form.Show();
            using var bitmap = Client(form);
            var first = form.Buttons[0];
            var bandPoint = form.PointToClient(first.Parent!.PointToScreen(new Point(2, 2)));
            return (bitmap.GetPixel(form.ClientSize.Width - 4, 4), bitmap.GetPixel(bandPoint.X, bandPoint.Y),
                form.Buttons.Select(b => (b.Text, form.PointToClient(b.PointToScreen(Point.Empty)).X)).ToList(), form.TitleLabel?.Text);
        });
        GraphiteRendererTests.AssertNear(Graphite.PdfBar, content, "text area");
        GraphiteRendererTests.AssertNear(Graphite.Bar, band, "button band");
        Assert.Equal(["Save", "Don't save", "Cancel"], labels.Select(l => l.Text));
        Assert.True(labels[0].X < labels[1].X && labels[1].X < labels[2].X, "buttons left to right in the given order");
        Assert.Equal("This file can't be found", title);
    }

    [Trait("Req", "F18")]
    [Fact] // U-F18-14: Enter presses the safe choice; Esc dismisses; Tab then Enter presses the next button
    public void U_F18_14_keys_choose_as_in_windows_boxes() => PrivateDesktop.Run(() =>
    {
        string[] buttons = ["Reload", "Cancel"];
        using (var form = Shown("Reload?", buttons, 1))
        {
            Key(VK_RETURN);
            Assert.Equal(1, form.Chosen);
        }
        using (var form = Shown("Reload?", buttons, 1))
        {
            Key(VK_ESCAPE);
            Assert.Equal(GraphiteMessageForm.Dismissed, form.Chosen);
        }
        using (var form = Shown("Reload?", buttons, 0))
        {
            Key(VK_TAB);
            Key(VK_RETURN);
            Assert.Equal(1, form.Chosen);
        }
        using (var form = Shown("Reload?", buttons, 0))
        {
            form.Close();
            Assert.Equal(GraphiteMessageForm.Dismissed, form.Chosen);
        }
    });

    [Trait("Req", "F18")]
    [Fact] // U-F18-15: a long name without spaces wraps inside the text width instead of widening or cutting the box
    public void U_F18_15_a_long_name_wraps_inside_the_text_width()
    {
        var (one, wrapped, width) = GraphiteRendererTests.Sta(() =>
        {
            using var form = new GraphiteMessageForm("short", MessageKind.Info, ["OK"], 0);
            using var longForm = new GraphiteMessageForm("\"" + new string('x', 200) + ".pdf\" could not be read.", MessageKind.Info, ["OK"], 0);
            return (form.BodyLabel.Measure().Height, longForm.BodyLabel.Measure(), longForm.LogicalToDeviceUnits(420));
        });
        Assert.True(wrapped.Width <= width, $"width {wrapped.Width} > {width}");
        Assert.True(wrapped.Height >= 2 * one, $"height {wrapped.Height} for one line of {one}");
    }

    [Trait("Req", "F18")]
    [Fact] // U-F18-16: Ctrl+C copies the whole text, as Windows' boxes do
    public void U_F18_16_ctrl_c_copies_the_text() => PrivateDesktop.Run(() =>
    {
        string? copied = null;
        using var form = Shown("Title\n\nBody.", ["OK"], 0, t => copied = t);
        SetCtrl(true);
        Key('C');
        SetCtrl(false);
        Assert.Equal("Title\n\nBody.", copied);
    });

    [DllImport("user32.dll")]
    static extern bool GetKeyboardState(byte[] state);

    [DllImport("user32.dll")]
    static extern bool SetKeyboardState(byte[] state);

    static void SetCtrl(bool down)
    {
        var state = new byte[256];
        GetKeyboardState(state);
        state[0x11] = (byte)(down ? 0x80 : 0);
        state[0xA2] = (byte)(down ? 0x80 : 0);
        SetKeyboardState(state);
    }

    [Trait("Req", "F18")]
    [Fact] // U-F18-17: dialog buttons are rounded; the AcceptButton is the primary one, in the accent, the others in Hover
    public void U_F18_17_dialog_buttons_are_rounded_and_the_accept_button_is_the_accent()
    {
        var (okCenter, okCorner, cancelCenter, back) = GraphiteRendererTests.Sta(() =>
        {
            using var form = new GraphiteDialog { AutoSize = false, ClientSize = new Size(300, 100) };
            var ok = GraphiteDialog.ThemedButton("OK");
            var cancel = GraphiteDialog.ThemedButton("Cancel");
            ok.Location = new Point(20, 30);
            cancel.Location = new Point(160, 30);
            form.Controls.Add(ok);
            form.Controls.Add(cancel);
            form.AcceptButton = ok;
            form.Show();
            using var bitmap = Client(form);
            return (bitmap.GetPixel(ok.Left + 6, ok.Top + ok.Height / 2), bitmap.GetPixel(ok.Left, ok.Top),
                bitmap.GetPixel(cancel.Left + 6, cancel.Top + cancel.Height / 2), bitmap.GetPixel(5, 5));
        });
        GraphiteRendererTests.AssertNear(Graphite.Accent, okCenter, "primary button");
        GraphiteRendererTests.AssertNear(back, okCorner, "corner of the primary button (rounded)", tolerance: 12);
        GraphiteRendererTests.AssertNear(Graphite.Hover, cancelCenter, "other button");
    }
}
