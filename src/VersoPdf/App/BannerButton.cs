namespace VersoPdf.App;

// F4: a mouse click leaves the focus in the page, so a free text being typed stays open; the keyboard still reaches the button.
internal sealed class BannerButton : Button
{
    const int WM_LBUTTONDOWN = 0x0201;
    const int WM_LBUTTONDBLCLK = 0x0203;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg is not (WM_LBUTTONDOWN or WM_LBUTTONDBLCLK))
        {
            base.WndProc(ref m);
            return;
        }
        // Control takes the focus on a press only when it is selectable.
        SetStyle(ControlStyles.Selectable, false);
        try
        {
            base.WndProc(ref m);
        }
        finally
        {
            SetStyle(ControlStyles.Selectable, true);
        }
    }
}
