namespace VersoPdf.Theme;

// F18: a click on the toolbar of an inactive window acts at once, like pdf.js's buttons. A ToolStrip
// answers WM_MOUSEACTIVATE with MA_ACTIVATEANDEAT, so the first click only activated the window: answered with MA_ACTIVATE.
public class ClickThroughToolStrip : ToolStrip
{
    const int WM_MOUSEACTIVATE = 0x21;
    const int MA_ACTIVATE = 1;
    const int MA_ACTIVATEANDEAT = 2;

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == WM_MOUSEACTIVATE && (int)m.Result is MA_ACTIVATEANDEAT or 0) m.Result = MA_ACTIVATE;
    }
}
