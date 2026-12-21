using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using VersoPdf.Documents;

namespace VersoPdf.Web;

// F31: prints an HTML file as a PDF, in a WebView2 of its own, never shown, closed at once. No script, no message, no network: every
// request is answered by the host, with the page itself or a file the page may use (pictures, styles, fonts: MayUse), else 404. The
// page has an origin of its own, never the viewer's (S2), and a policy that forbids the rest even if a request escaped the filter.
public static partial class HtmlPrinter
{
    public const long MaxHtmlBytes = 20L << 20;
    const long MaxFileBytes = 20L << 20;
    const int MaxRequests = 300; // found or not
    const long MaxTotalBytes = 100L << 20;
    const string Host = "html.versopdf.invalid";
    const string Origin = "https://" + Host;
    const string Policy = "default-src 'none'; img-src " + Origin + " data:; style-src " + Origin + " 'unsafe-inline'; font-src " + Origin
        + " data:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
    static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(30);
    static readonly TimeSpan PrintTimeout = TimeSpan.FromSeconds(60);
    static readonly Guid s_downloads = new("374DE290-123F-4565-9164-39C4925E467B"); // FOLDERID_Downloads
    const uint DontVerify = 0x4000; // KF_FLAG_DONT_VERIFY: the path alone, no disk access

    static readonly Dictionary<string, string> s_types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif", [".webp"] = "image/webp",
        [".bmp"] = "image/bmp", [".ico"] = "image/x-icon", [".svg"] = "image/svg+xml", [".css"] = "text/css",
        [".woff"] = "font/woff", [".woff2"] = "font/woff2", [".ttf"] = "font/ttf", [".otf"] = "font/otf",
    };

    public static bool IsHtml(string path) => Path.GetExtension(path) is { } e && (e.Equals(".html", StringComparison.OrdinalIgnoreCase) || e.Equals(".htm", StringComparison.OrdinalIgnoreCase));

    // The file the address names in the page's folder, or null: another origin, outside the folder, a device or stream, or a type it does not read.
    public static string? LocalFile(string uri, string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || !u.IsDefaultPort || !string.Equals(u.Host, Host, StringComparison.OrdinalIgnoreCase))
            return null;
        var relative = Uri.UnescapeDataString(u.AbsolutePath).TrimStart('/');
        if (relative.Length == 0 || relative.Contains(':', StringComparison.Ordinal) || relative.StartsWith('/') || relative.StartsWith('\\')) return null;
        if (!s_types.ContainsKey(Path.GetExtension(relative))) return null;
        var root = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', '\\')));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
        return DocumentRegistry.NormalizeOrNull(full) is { } checkedPath && checkedPath.Equals(full, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    // F31: a page uses the files at the top of its own folder and in the folders there named "…_files" (a page saved whole, renamed since or
    // not), at any depth. Nothing at all where unrelated files gather: a drive or share root, the Downloads folder itself, a mail client's
    // temporary folder (F5: the other attachments). Its pictures are kept whole in the PDF, even drawn at 1 px or covered, and the PDF goes
    // back to whoever sent the page. file: a full path from LocalFile; page: the page's.
    public static bool MayUse(string file, string page, string? downloads)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(page);
        var folder = Path.GetDirectoryName(page);
        if (folder is null || SameFolder(folder, Path.GetPathRoot(folder)) || SameFolder(folder, downloads) || MailAttachments.IsTemporaryCopy(page))
            return false;
        if (SameFolder(Path.GetDirectoryName(file), folder)) return true;
        var top = folder.TrimEnd('\\') + "\\";
        if (!file.StartsWith(top, StringComparison.OrdinalIgnoreCase)) return false;
        return file[top.Length..].Split('\\')[0].EndsWith("_files", StringComparison.OrdinalIgnoreCase);
    }

    static bool SameFolder(string? a, string? b) =>
        a is not null && b is not null && string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    // The user's Downloads folder, moved or not, or null.
    public static string? DownloadsFolder()
    {
        var result = SHGetKnownFolderPath(s_downloads, DontVerify, IntPtr.Zero, out var path);
        try
        {
            return result == 0 ? Marshal.PtrToStringUni(path) : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(path); // freed whether the call succeeded or not
        }
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token, out IntPtr path);

    // The bytes of the page; DocumentOpenException as for a PDF (TooLarge above MaxHtmlBytes).
    public static byte[] Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxHtmlBytes) throw new DocumentOpenException(DocumentOpenError.TooLarge, path);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new DocumentOpenException(DocumentOpenError.NotFound, path, e);
        }
        catch (UnauthorizedAccessException e)
        {
            throw new DocumentOpenException(DocumentOpenError.AccessDenied, path, e);
        }
        catch (IOException e)
        {
            throw new DocumentOpenException(DocumentOpenError.ReadFailed, path, e);
        }
    }

    // path: the checked full path of the page; html: its bytes. A4, or Letter where Windows' region does not use the metric system.
    public static async Task<byte[]> PrintAsync(CoreWebView2Environment environment, IntPtr window, string path, byte[] html)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(html);
        var folder = Path.GetDirectoryName(path) ?? throw new ArgumentException("no folder", nameof(path));
        var downloads = DownloadsFolder();
        var page = Origin + "/" + Uri.EscapeDataString(Path.GetFileName(path));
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
            var requests = 0;
            var total = 0L;
            using var reads = new SemaphoreSlim(1, 1);
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, e) =>
            {
                var uri = e.Request.Uri;
                if (uri == page)
                {
                    e.Response = environment.CreateWebResourceResponse(new MemoryStream(html), 200, "OK",
                        $"Content-Type: text/html\r\nContent-Security-Policy: {Policy}\r\nX-Content-Type-Options: nosniff");
                    return;
                }
                // Every request counts: a page cannot make the host look for files without end.
                if (++requests > MaxRequests || LocalFile(uri, folder) is not { } file || !MayUse(file, path, downloads))
                {
                    e.Response = environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                    return;
                }
                _ = ServeAsync(e, e.GetDeferral(), file);
            };

            // Read off the UI thread, one file at a time (the total is counted in order): the folder may be a share, or a cloud
            // folder that downloads the file first.
            async Task ServeAsync(CoreWebView2WebResourceRequestedEventArgs e, CoreWebView2Deferral deferral, string file)
            {
                try
                {
                    await reads.WaitAsync().ConfigureAwait(true);
                    try
                    {
                        var bytes = await Task.Run(() => TryReadFile(file, MaxTotalBytes - total)).ConfigureAwait(true);
                        if (bytes is null)
                        {
                            e.Response = environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                            return;
                        }
                        total += bytes.Length;
                        e.Response = environment.CreateWebResourceResponse(new MemoryStream(bytes), 200, "OK", $"Content-Type: {s_types[Path.GetExtension(file)]}\r\nX-Content-Type-Options: nosniff");
                    }
                    finally
                    {
                        reads.Release();
                    }
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
                {
                    // The printer gave up meanwhile (its time ran out): nobody waits for this answer.
                }
                finally
                {
                    try
                    {
                        deferral.Complete();
                    }
                    catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
                }
            }
            var started = false;
            core.NavigationStarting += (_, e) =>
            {
                e.Cancel = started || e.Uri != page; // the page only, once: no refresh, no link, no redirect
                started = true;
            };
            core.FrameNavigationStarting += (_, e) => e.Cancel = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            var loaded = new TaskCompletionSource<bool>();
            core.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
            core.Navigate(page);
            if (!await loaded.Task.WaitAsync(LoadTimeout).ConfigureAwait(true)) throw new InvalidOperationException("the page did not load");
            var settings = environment.CreatePrintSettings();
            var metric = RegionInfo.CurrentRegion.IsMetric;
            settings.PageWidth = metric ? 210 / 25.4 : 8.5;
            settings.PageHeight = metric ? 297 / 25.4 : 11;
            settings.MarginTop = settings.MarginBottom = settings.MarginLeft = settings.MarginRight = 0.4;
            settings.ShouldPrintBackgrounds = true;
            settings.ShouldPrintHeaderAndFooter = false;
            using var pdf = await core.PrintToPdfStreamAsync(settings).WaitAsync(PrintTimeout).ConfigureAwait(true);
            return await ReadAtMostAsync(pdf, DocumentRegistry.MaxDocumentBytes).ConfigureAwait(true) ?? throw new InvalidOperationException("the PDF is too large");
        }
        finally
        {
            controller.Close();
        }
    }

    // The PDF up to `max` bytes; null beyond, before all of it is in memory.
    public static async Task<byte[]?> ReadAtMostAsync(Stream source, long max)
    {
        ArgumentNullException.ThrowIfNull(source);
        using var bytes = new MemoryStream();
        var buffer = new byte[81920];
        while (true)
        {
            var read = await source.ReadAsync(buffer).ConfigureAwait(true);
            if (read == 0) return bytes.ToArray();
            if (bytes.Length + read > max) return null;
            bytes.Write(buffer, 0, read);
        }
    }

    static byte[]? TryReadFile(string file, long room)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > Math.Min(MaxFileBytes, room)) return null;
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
