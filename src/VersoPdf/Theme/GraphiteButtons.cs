using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace VersoPdf.Theme;

// F18: the buttons of the dialogs and banners drawn as the rest of the interface: rounded (Graphite.Radius), a Hover fill and a thin
// border; the dialog's AcceptButton is its primary button, in the accent; the button pressed by Enter in a message box (where it is
// the safe choice, not a recommendation) has an accent border; keyboard focus is an accent ring. In high contrast nothing is drawn
// here: Windows draws its own buttons.
public static partial class GraphiteButtons
{
    const int WM_QUERYUISTATE = 0x0129;
    const int UISF_HIDEFOCUS = 0x1;
    const int UISF_HIDEACCEL = 0x2;

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint SendMessage(nint window, int message, nint w, nint l);

    // What Windows shows of the keyboard cues (focus rectangles, underlined access keys), as the protected ShowFocusCues reads it.
    static int UiState(Control c) => c.IsHandleCreated ? (int)SendMessage(c.Handle, WM_QUERYUISTATE, 0, 0) : UISF_HIDEFOCUS | UISF_HIDEACCEL;

    public enum Role { Normal, Default }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Button, State> s_states = [];

    sealed class State
    {
        public Role Role;
        public bool Hot;
        public bool Down;
    }

    // Idempotent.
    public static void Attach(Button button)
    {
        ArgumentNullException.ThrowIfNull(button);
        if (!Graphite.Applied || s_states.TryGetValue(button, out _)) return;
        s_states.Add(button, new State());
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.MinimumSize = new Size(button.LogicalToDeviceUnits(80), button.LogicalToDeviceUnits(30));
        button.Padding = new Padding(button.LogicalToDeviceUnits(8), 0, button.LogicalToDeviceUnits(8), 0);
        button.Paint += OnPaint;
        button.MouseEnter += (_, _) => Set(button, s => s.Hot = true);
        button.MouseLeave += (_, _) => Set(button, s => s.Hot = s.Down = false);
        button.MouseDown += (_, e) => Set(button, s => s.Down = e.Button == MouseButtons.Left);
        button.MouseUp += (_, _) => Set(button, s => s.Down = false);
        button.EnabledChanged += (_, _) => button.Invalidate();
        button.GotFocus += (_, _) => button.Invalidate();
        button.LostFocus += (_, _) => button.Invalidate();
    }

    public static void SetRole(Button button, Role role)
    {
        ArgumentNullException.ThrowIfNull(button);
        if (s_states.TryGetValue(button, out var state))
        {
            state.Role = role;
            button.Invalidate();
        }
    }

    // The dialog's AcceptButton.
    internal static bool IsPrimary(Button button) => button.FindForm() is { } form && ReferenceEquals(form.AcceptButton, button);

    static void Set(Button button, Action<State> change)
    {
        if (!s_states.TryGetValue(button, out var state)) return;
        change(state);
        button.Invalidate();
    }

    static void OnPaint(object? sender, PaintEventArgs e)
    {
        if (sender is not Button b || !s_states.TryGetValue(b, out var state)) return;
        var g = e.Graphics;
        g.Clear(b.Parent?.BackColor ?? Graphite.PdfBar);
        var primary = IsPrimary(b);
        var hot = b.Enabled && (state.Hot || state.Down);
        Color fill;
        Color? border;
        Color text;
        if (!b.Enabled)
        {
            fill = b.Parent?.BackColor ?? Graphite.PdfBar;
            border = Graphite.Separator;
            text = Graphite.Muted;
        }
        else if (primary)
        {
            fill = hot ? Graphite.AccentHover : Graphite.Accent;
            border = null;
            text = Graphite.AccentText;
        }
        else
        {
            fill = hot ? Graphite.TabActive : Graphite.Hover;
            border = state.Role == Role.Default ? Graphite.Accent : Graphite.MenuBorder;
            text = Graphite.Text;
        }
        var radius = b.LogicalToDeviceUnits(Graphite.Radius);
        var r = new Rectangle(0, 0, b.Width - 1, b.Height - 1);
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = GraphiteRenderer.Rounded(r, radius))
        {
            using var brush = new SolidBrush(fill);
            g.FillPath(brush, path);
            if (border is { } color)
            {
                using var pen = new Pen(color);
                g.DrawPath(pen, path);
            }
        }
        var cues = UiState(b);
        if (b.Focused && (cues & UISF_HIDEFOCUS) == 0)
        {
            var inset = b.LogicalToDeviceUnits(2);
            using var ring = GraphiteRenderer.Rounded(Rectangle.Inflate(r, -inset, -inset), Math.Max(1, radius - inset));
            using var pen = new Pen(primary ? Graphite.AccentText : Graphite.Accent, b.LogicalToDeviceUnits(1) + 0.5f);
            g.DrawPath(pen, ring);
        }
        g.SmoothingMode = smoothing;
        var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        if (!b.UseMnemonic) flags |= TextFormatFlags.NoPrefix;
        else if ((cues & UISF_HIDEACCEL) != 0) flags |= TextFormatFlags.HidePrefix;
        TextRenderer.DrawText(g, b.Text, b.Font, r, text, flags);
    }
}
