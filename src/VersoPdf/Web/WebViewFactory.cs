using System.Globalization;
using Microsoft.Web.WebView2.Core;

namespace VersoPdf.Web;

public sealed class WebView2TooOldException(string version) : Exception("WebView2 runtime too old: " + version)
{
    public string Version { get; } = version;
}

// Shared WebView2 environment and per-tab browser settings (S4, L10N).
public static class WebViewFactory
{
    public const int MinWebView2Version = 157;

    // The runtime version found when the environment was created; null before that.
    public static string? RuntimeVersion { get; private set; }

    public static bool IsSupportedVersion(string? version)
    {
        if (string.IsNullOrEmpty(version)) return false;
        var major = version.Split('.')[0];
        return int.TryParse(major, NumberStyles.None, CultureInfo.InvariantCulture, out var m) && m >= MinWebView2Version;
    }

    // WebRTC must not reveal local addresses over UDP (S2). Defence in depth: no name resolves and every
    // request that would leave the host goes to a closed local port; the host answers the page's requests before either applies.
    public const string BrowserArguments = "--force-webrtc-ip-handling-policy=disable_non_proxied_udp --host-resolver-rules=\"MAP * ~NOTFOUND\" --proxy-server=127.0.0.1:9";

    // Throws WebView2RuntimeNotFoundException or WebView2TooOldException.
    public static Task<CoreWebView2Environment> CreateEnvironmentAsync(string userDataFolder, string language, string? additionalBrowserArguments)
    {
        ClearWebView2EnvironmentVariables();
        var version = CoreWebView2Environment.GetAvailableBrowserVersionString();
        if (!IsSupportedVersion(version)) throw new WebView2TooOldException(version);
        RuntimeVersion = version; // kept for the About dialog (F22): no extra call
        var options = new CoreWebView2EnvironmentOptions
        {
            Language = language,
            AdditionalBrowserArguments = string.IsNullOrEmpty(additionalBrowserArguments) ? BrowserArguments : BrowserArguments + " " + additionalBrowserArguments,
            AreBrowserExtensionsEnabled = false,
        };
        return CoreWebView2Environment.CreateAsync(null, userDataFolder, options);
    }

    // The process environment must not inject browser arguments (e.g. a debugging port), another runtime or data folder.
    public static void ClearWebView2EnvironmentVariables()
    {
        foreach (var name in Environment.GetEnvironmentVariables().Keys.OfType<string>().ToList())
            if (name.StartsWith("WEBVIEW2_", StringComparison.OrdinalIgnoreCase)) Environment.SetEnvironmentVariable(name, null);
    }

    public static void ApplySettings(CoreWebView2Settings s, bool devTools)
    {
        ArgumentNullException.ThrowIfNull(s);
        s.AreDevToolsEnabled = devTools;
        s.AreDefaultContextMenusEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsPinchZoomEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.AreHostObjectsAllowed = false;
        s.IsWebMessageEnabled = true;
        s.AreDefaultScriptDialogsEnabled = false;
    }
}
