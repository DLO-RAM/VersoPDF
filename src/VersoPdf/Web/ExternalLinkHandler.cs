using System.Diagnostics;
using VersoPdf.Localization;
using VersoPdf.Resilience;

namespace VersoPdf.Web;

// Opens a URL outside the application (default browser or mail client); replaced by a recorder in test mode.
public interface IExternalLauncher
{
    void Open(string absoluteUrl);
}

public sealed class ShellLauncher : IExternalLauncher
{
    public void Open(string absoluteUrl)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(absoluteUrl) { UseShellExecute = true });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Error("open link", e);
        }
    }
}

// S2: a user-initiated http(s)/mailto link is opened outside only after a confirmation that shows the real URL
// (punycode host, never the link text). Anything else is ignored silently.
public sealed class ExternalLinkHandler(Func<string, bool> confirm, IExternalLauncher launcher)
{
    // Only an explicit "Open" (Yes) opens; Cancel, Esc and closing the box never do.
    public static bool IsOpen(System.Windows.Forms.DialogResult result) => result == System.Windows.Forms.DialogResult.Yes;

    public void Handle(string url, bool isUserInitiated)
    {
        if (!isUserInitiated || !NavigationPolicy.TryValidateExternal(url, out var absolute)) return;
        if (confirm(Strings.Format(Strings.ConfirmOpenLink, absolute))) launcher.Open(absolute);
    }
}
