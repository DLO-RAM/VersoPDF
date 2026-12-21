using System.Runtime.InteropServices;
using VersoPdf.Documents;
using VersoPdf.Flatten;
using VersoPdf.Localization;
using VersoPdf.Resilience;
using VersoPdf.Web;

namespace VersoPdf.App;

// F31: an HTML file is shown at once as the PDF it makes (HtmlPrinter), printed in VersoPDF's temporary folder (deleted after 24 h like
// the others): a preview. Save asks where, in the page's folder under its name by default (MainForm.SaveCoreAsync). The HTML itself is
// never a tab, and a preview is never a recent file or part of the session.
public sealed partial class MainForm
{
    // Every way a file is opened by its path sees web pages: dialog, drop, Explorer at start or into the running window.
    Task OpenPathAsync(string file) => HtmlPrinter.IsHtml(file) ? OpenHtmlAsync(file) : OpenOneAsync(file);

    async Task OpenHtmlAsync(string file)
    {
        if (DocumentRegistry.NormalizeOrNull(file) is not { } path)
        {
            ShowError(Strings.Format(Strings.ErrorInvalidPath, file));
            return;
        }
        // The same page again: its preview.
        if (_tabs.FindIndex(t => string.Equals(t.PreviewOf, path, StringComparison.OrdinalIgnoreCase)) is var shown and >= 0)
        {
            ActivateTab(shown);
            return;
        }
        if (await PrintHtmlAsync(path).ConfigureAwait(true) is not { } pdf) return;
        var name = DisplayText.Sanitize(Path.GetFileName(path));
        string preview;
        try
        {
            var folder = Path.Combine(TempRoot, "html-" + Guid.NewGuid().ToString("N"));
            preview = Path.Combine(folder, Path.GetFileNameWithoutExtension(path) + ".pdf");
            await Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(preview, pdf);
            }).ConfigureAwait(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Log.Error("html preview", e);
            ShowError(Strings.Format(Strings.HtmlFailed, name));
            return;
        }
        await OpenOneAsync(preview, addRecent: false).ConfigureAwait(true);
        _tabs.Find(t => string.Equals(t.Path, preview, StringComparison.OrdinalIgnoreCase))?.ShowsPreviewOf(path);
        Log.Write("html: shown as a preview");
    }

    // The PDF of a web page, or null once the reason is said (F31). Used to open it and to make its preview again (F30).
    async Task<byte[]?> PrintHtmlAsync(string path)
    {
        var name = DisplayText.Sanitize(Path.GetFileName(path));
        byte[] html;
        try
        {
            html = await Task.Run(() => HtmlPrinter.Read(path)).ConfigureAwait(true);
        }
        catch (DocumentOpenException ex)
        {
            Log.Write($"html refused: {ex.Error}");
            ShowError(ex.Error == DocumentOpenError.TooLarge ? Strings.Format(Strings.HtmlTooLarge, name, HtmlPrinter.MaxHtmlBytes >> 20) : OpenErrorText(ex));
            return null;
        }
        byte[] pdf;
        try
        {
            if (await (_environment ?? Task.FromResult<Microsoft.Web.WebView2.Core.CoreWebView2Environment?>(null)).ConfigureAwait(true) is not { } environment)
                throw new InvalidOperationException("no browser environment");
            pdf = await HtmlPrinter.PrintAsync(environment, Handle, path, html).ConfigureAwait(true);
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or COMException or ArgumentException or IOException)
        {
            Log.Error("html", e);
            if (!IsDisposed) ShowError(Strings.Format(Strings.HtmlFailed, name));
            return null;
        }
        if (IsDisposed || _closing) return null;
        if (pdf.Length > DocumentRegistry.MaxDocumentBytes || !SafeFileWriter.LooksComplete(pdf))
        {
            ShowError(Strings.Format(Strings.HtmlFailed, name));
            return null;
        }
        return pdf;
    }

}
