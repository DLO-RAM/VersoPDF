using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using VersoPdf.Bridge;
using VersoPdf.Localization;
using VersoPdf.Resilience;

namespace VersoPdf.App;

// F27: the picture of a page (Grey, null: Failure says why: hasText, unsaved, failed, timeout, busy, closed, reloaded, noDocument).
public sealed record OcrPicturePixels(byte[]? Grey, int Width, int Height, string? Failure);

// F27: the tab's side of text recognition. The page draws each page without text and gives its pixels; the window reads them and writes the text
// with qpdf (MainForm.Ocr.cs). The result is a working copy, like an insertion (F21): shown by the page, not saved yet, undone as a whole.
public sealed partial class DocumentTab
{
    static readonly TimeSpan OcrPageTimeout = TimeSpan.FromSeconds(60);
    TaskCompletionSource<OcrPicturePixels>? _pendingOcr;
    CoreWebView2SharedBuffer? _ocrBuffer;
    CancellationTokenSource? _ocr;
    (int Width, int Height) _ocrSize;
    (string Kind, string Text, (string Id, string Label, Action Click)[] Buttons)? _bannerBeforeOcr;
    // The banner of a working copy that holds recognised text; null when it holds something else.
    string? _ocrUnsaved;
    // It also holds changes made before (an insertion): undone together, so the button never names the text alone.
    bool _ocrOverChanges;

    public event EventHandler? OcrRequested;
    // From the request to its end, the wait behind another operation of the tab included.
    public bool OcrRunning => _ocr is not null;

    public CancellationToken BeginOcr()
    {
        _ocr = new CancellationTokenSource();
        return _ocr.Token;
    }

    public void CancelOcr() => _ocr?.Cancel();

    public void EndOcr()
    {
        _ocr?.Dispose();
        _ocr = null;
        if (_disposed) return;
        Post(new { v = 1, type = "ocrEnd" });
        EndOcrBanner();
    }

    // The notice shown before the progress comes back.
    void EndOcrBanner()
    {
        var before = _bannerBeforeOcr;
        _bannerBeforeOcr = null;
        if (Banner != "ocr") return;
        HideBanner();
        if (before is { } b) ShowBanner(b.Kind, b.Text, b.Buttons);
        UpdatePagesBanner();
    }

    // Changes reported from now on are not in what will be written (ModifiedSinceOrder).
    public void MarkOcrStart() => _orderSeq = Changes.BeginSave();

    public void ShowOcrProgress(int page, int pages)
    {
        var text = Strings.Format(Strings.OcrProgress, page, pages);
        if (Banner == "ocr")
        {
            _bannerText = text;
            if (_banner.Controls.Count > 0 && _banner.Controls[0].Controls.OfType<Label>().FirstOrDefault() is { } label) label.Text = text;
            return;
        }
        // An error covering the tab is never replaced; another notice comes back at the end.
        if (State != TabState.Ready) return;
        _bannerBeforeOcr = _shownBanner;
        ShowBanner("ocr", text, ("ocrCancel", Strings.ButtonCancel, CancelOcr));
    }

    // One page, through the one-request-at-a-time machine of the saves: ocrPage -> ocrPageReady {width, height} -> shared buffer -> ocrPageWritten.
    public async Task<OcrPicturePixels> RequestOcrPageAsync(int page, int maxSide, CancellationToken cancellation)
    {
        static OcrPicturePixels Failed(string reason) => new(null, 0, 0, reason);
        if (_disposed) return Failed("closed");
        if (State != TabState.Ready || CoreOrNull() is null) return Failed("noDocument");
        if (_pending is not null || _inserting is not null || _pendingOrder is not null || _pendingOcr is not null) return Failed("busy");
        var id = ++_requestId;
        var generation = _generation;
        var pending = _pendingOcr = new TaskCompletionSource<OcrPicturePixels>();
        try
        {
            _validator.BeginRequest(id);
            if (!PagesBusy)
            {
                PagesBusy = true; // the page locks itself on this request
                Changed?.Invoke(this, EventArgs.Empty);
            }
            Post(new { v = 1, type = "ocrPage", requestId = id, page, maxSide, maxPixels = BridgeValidator.MaxOcrPixels });
            return await pending.Task.WaitAsync(OcrPageTimeout, cancellation).ConfigureAwait(true);
        }
        catch (Exception e) when (e is OperationCanceledException or TimeoutException)
        {
            if (generation == _generation) _validator.EndRequest();
            return Failed(e is TimeoutException ? "timeout" : "cancelled");
        }
        finally
        {
            if (_pendingOcr == pending) _pendingOcr = null;
            _ocrBuffer?.Dispose();
            _ocrBuffer = null;
        }
    }

    // The document with its recognised text, shown as the unsaved version of the tab; banner: what it says.
    public void ReloadWithOcr(byte[] bytes, int page, string banner)
    {
        EndOcrBanner(); // first: the reload replaces the notice of unsaved pages that was there
        var overChanges = WorkingCopy is not null;
        ReloadWith(bytes, page);
        _ocrUnsaved = banner;
        _ocrOverChanges = overChanges;
        UpdatePagesBanner();
        if (Banner == "pagesUnsaved") ShowPagesUnsaved();
    }

    void OnOcrPageReady(OcrPageReadyMessage m)
    {
        if (_pendingOcr is null || _environment is null || CoreOrNull() is not { } core) return;
        _ocrSize = (m.Width, m.Height);
        try
        {
            _ocrBuffer = _environment.CreateSharedBuffer((ulong)m.Width * (ulong)m.Height);
            core.PostSharedBufferToScript(_ocrBuffer, CoreWebView2SharedBufferAccess.ReadWrite, JsonSerializer.Serialize(new { requestId = m.RequestId, kind = "ocrPage" }));
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException or OutOfMemoryException)
        {
            Log.Error($"tab {Origin}: page picture buffer", e);
            _validator.EndRequest();
            EndOcrPage("failed");
        }
    }

    void OnOcrPageWritten()
    {
        if (_pendingOcr is not { } pending || _ocrBuffer is not { } buffer) return;
        try
        {
            var (width, height) = _ocrSize;
            var grey = new byte[width * height];
            using (var stream = buffer.OpenStream()) stream.ReadExactly(grey);
            pending.TrySetResult(new OcrPicturePixels(grey, width, height, null));
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            Log.Error($"tab {Origin}: read page picture", e);
            EndOcrPage("failed");
        }
    }

    void EndOcrPage(string reason) => _pendingOcr?.TrySetResult(new OcrPicturePixels(null, 0, 0, reason));
}
