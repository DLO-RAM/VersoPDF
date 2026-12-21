using Microsoft.Web.WebView2.Core;
using VersoPdf.Documents;

namespace VersoPdf.Web;

// F24: prints the new text as a one-page PDF, in a WebView2 of its own, never shown: no script, no message, no request, closed at once.
// Chromium shapes the text and embeds the part of the font it uses.
public static class TextPrinter
{
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public static async Task<byte[]> PrintAsync(CoreWebView2Environment environment, IntPtr window, TextEdit edit)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(edit);
        var options = environment.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled = true;
        var controller = await environment.CreateCoreWebView2ControllerAsync(window, options).ConfigureAwait(true);
        try
        {
            controller.IsVisible = false;
            var core = controller.CoreWebView2;
            WebViewFactory.ApplySettings(core.Settings, devTools: false);
            core.Settings.IsScriptEnabled = false;
            core.Settings.IsWebMessageEnabled = false;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, e) => e.Response = environment.CreateWebResourceResponse(null, 404, "Not Found", "");
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            var loaded = new TaskCompletionSource<bool>();
            core.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
            core.NavigateToString(edit.ToHtml());
            if (!await loaded.Task.WaitAsync(Timeout).ConfigureAwait(true)) throw new InvalidOperationException("the text page did not load");
            var settings = environment.CreatePrintSettings();
            settings.PageWidth = edit.Width / 72;
            settings.PageHeight = edit.Height / 72;
            settings.MarginTop = settings.MarginBottom = settings.MarginLeft = settings.MarginRight = 0;
            settings.ScaleFactor = 1;
            settings.ShouldPrintBackgrounds = false;
            settings.ShouldPrintHeaderAndFooter = false;
            using var pdf = await core.PrintToPdfStreamAsync(settings).WaitAsync(Timeout).ConfigureAwait(true);
            using var bytes = new MemoryStream();
            await pdf.CopyToAsync(bytes).ConfigureAwait(true);
            return bytes.ToArray();
        }
        finally
        {
            controller.Close();
        }
    }
}
