using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using VersoPdf.App;
using VersoPdf.Documents;
using VersoPdf.Theme;
using Xunit;

namespace VersoPdf.Tests;

// F4: a click on a banner's button leaves the focus in the page, where a text is perhaps being typed; the keyboard still reaches
// and presses the button. Native focus, on a desktop of the test's own: nothing here can take the focus or the foreground of the user.
public class BannerButtonTests
{
    const int WM_KEYDOWN = 0x0100;
    const int WM_KEYUP = 0x0101;
    const int WM_LBUTTONDOWN = 0x0201;
    const int WM_LBUTTONDBLCLK = 0x0203;
    const nint Inside = 0x00050005;

    [DllImport("user32.dll")]
    static extern nint GetFocus();

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    static extern nint SendMessage(nint window, int message, nint w, nint l);

    // A window with a text box, which has the focus, and the button.
    sealed class Window : IDisposable
    {
        readonly Form _form = new();

        public TextBox Text { get; } = new();

        public Button Button { get; }

        public Window(Button button)
        {
            Button = GraphiteDialog.Themed(button, "Dismiss");
            Button.Top = 40;
            _form.Controls.Add(Text);
            _form.Controls.Add(Button);
            _form.Show();
            Text.Focus();
            Assert.Equal(Text.Handle, GetFocus());
        }

        public void Press(int message)
        {
            SendMessage(Button.Handle, message, 1, Inside);
            Button.Capture = false;
        }

        public void Tab() => _form.SelectNextControl(_form.ActiveControl, forward: true, tabStopOnly: true, nested: true, wrap: false);

        public void Dispose() => _form.Dispose();
    }

    [Trait("Req", "F4")]
    [Theory] // U-F4-01
    [InlineData(WM_LBUTTONDOWN)]
    [InlineData(WM_LBUTTONDBLCLK)]
    public void U_F4_01_a_mouse_press_on_a_banner_button_leaves_the_focus_where_it_is(int message) => PrivateDesktop.Run(() =>
    {
        using (var window = new Window(new Button()))
        {
            window.Press(message);
            Assert.Equal(window.Button.Handle, GetFocus());      // an ordinary button takes it: the press is a real one
        }
        using (var window = new Window(new BannerButton()))
        {
            window.Press(message);
            Assert.Equal(window.Text.Handle, GetFocus());
        }
    });

    [Trait("Req", "F4")]
    [Fact] // U-F4-02
    public void U_F4_02_the_keyboard_reaches_and_presses_a_banner_button_before_and_after_a_mouse_press() => PrivateDesktop.Run(() =>
    {
        using var window = new Window(new BannerButton());
        var clicks = 0;
        window.Button.Click += (_, _) => clicks++;
        foreach (var expected in new[] { 1, 2 })
        {
            window.Text.Focus();
            window.Tab();
            Assert.Equal(window.Button.Handle, GetFocus());
            SendMessage(window.Button.Handle, WM_KEYDOWN, (nint)Keys.Space, 0);
            SendMessage(window.Button.Handle, WM_KEYUP, (nint)Keys.Space, 0);
            Assert.Equal(expected, clicks);
            window.Text.Focus();
            window.Press(WM_LBUTTONDOWN);
        }
    });

    [Trait("Req", "F4")]
    [Fact] // U-F4-03
    public void U_F4_03_the_buttons_of_a_tabs_banner_are_banner_buttons() => PrivateDesktop.Run(() =>
    {
        using var tab = DocumentTab.Pending(@"C:\doc.pdf", RepoPaths.Combine("artifacts", "web"), recordRequests: false, bridgeScript: "", devTools: false, _ => false);
        tab.ShowSaveNotice(CleanOutcome.NotCleaned);
        Assert.Equal("saveNotCleaned", tab.Banner);
        Assert.All(Buttons(tab.Host), button => Assert.IsType<BannerButton>(button));
        Assert.Single(Buttons(tab.Host));
    });

    static IEnumerable<Button> Buttons(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => c is Button button ? [button] : Buttons(c));
}

// Runs a test on a new thread attached to a desktop created for it, which is never the one the user sees: its windows are not
// shown, and the foreground and the keyboard focus of the user's desktop are out of their reach.
internal static class PrivateDesktop
{
    const uint GenericAll = 0x10000000;
    const int UoiName = 2;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint security);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetThreadDesktop(nint desktop);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool CloseDesktop(nint desktop);

    [DllImport("user32.dll")]
    static extern nint GetThreadDesktop(uint thread);

    [DllImport("kernel32.dll")]
    static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetUserObjectInformationW(nint handle, int index, StringBuilder value, int bytes, out int needed);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetKeyboardState(byte[] state);

    public static void Run(Action test)
    {
        var name = "VersoPDF-test-" + Guid.NewGuid().ToString("N");
        var desktop = CreateDesktopW(name, 0, 0, 0, GenericAll, 0);
        if (desktop == 0) throw new Win32Exception();
        try
        {
            // Not an STA thread: .NET gives it a hidden window from the start, and a thread that has a window cannot change desktop.
            Exception? error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    Attach(desktop, name);
                    test();
                }
                catch (Exception e)
                {
                    error = e;
                }
            });
            thread.Start();
            thread.Join();
            if (error is not null) ExceptionDispatchInfo.Throw(error);
        }
        finally
        {
            CloseDesktop(desktop);
        }
    }

    static void Attach(nint desktop, string name)
    {
        if (!SetThreadDesktop(desktop)) throw new Win32Exception();
        var actual = new StringBuilder(256);
        if (!GetUserObjectInformationW(GetThreadDesktop(GetCurrentThreadId()), UoiName, actual, actual.Capacity * 2, out _)) throw new Win32Exception();
        if (actual.ToString() != name) throw new InvalidOperationException("not on the private desktop");
        // The thread's key state is copied from the user's desktop when the thread is created; no input ever reaches this desktop,
        // so a modifier the user held then would stay down for the whole test (Shift+Space is not Space). Every key up.
        if (!SetKeyboardState(new byte[256])) throw new Win32Exception();
    }
}
