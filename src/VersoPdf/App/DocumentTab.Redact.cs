using System.Buffers;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using VersoPdf.Bridge;
using VersoPdf.Documents;
using VersoPdf.Localization;
using VersoPdf.Resilience;

namespace VersoPdf.App;

// F28: what the page read in the copy. Ok: its redacted pages hold no text, no comment, and black where it was marked. Pages: others where the words
// blacked out can still be read. InName: they are in the name of the file.
public sealed record RedactionCheck(bool Ok, IReadOnlyList<int> Pages, bool InName);

// F28: the tab's side of blacking out. The page (redact.js, injected at the first use) holds the marks and draws the pages; the window writes a copy
// (MainForm.Redact.cs). The document of the tab never changes.
public sealed partial class DocumentTab
{
    static readonly TimeSpan RedactPageTimeout = TimeSpan.FromSeconds(60), RedactCheckTimeout = TimeSpan.FromMinutes(5);
    readonly SortedDictionary<int, int> _marks = [];
    readonly List<int> _redactFound = [];
    TaskCompletionSource<PagePicture?>? _pendingPicture;
    TaskCompletionSource<RedactionCheck?>? _pendingRedactCheck;
    CoreWebView2SharedBuffer? _redactBuffer;
    RedactPageReadyMessage? _redactPicture;
    CancellationTokenSource? _redacting;
    // The page load redact.js was injected in; another one needs it again.
    int _redactScriptGeneration = -1;
    int _redactPage;

    public event EventHandler? RedactRequested;
    public event EventHandler? RedactCopyRequested;
    public event EventHandler? RedactPrintRefused;
    public event EventHandler? MarksLost;
    // The user is marking what to black out.
    public bool RedactMode { get; private set; }
    // The pages marked, and how many areas.
    public IReadOnlyCollection<int> MarkedPages => _marks.Keys;
    public int Marks => _marks.Values.Sum();
    // Areas marked that no copy has blacked out yet: the user could believe the document is safe.
    public bool MarksPending { get; private set; }
    public bool Redacting => _redacting is not null;

    // script: redact.js.
    public async Task StartRedactAsync(string script)
    {
        if (State != TabState.Ready || CoreOrNull() is not { } core) return;
        var generation = _generation;
        if (_redactScriptGeneration != generation)
        {
            await core.ExecuteScriptAsync(script).ConfigureAwait(true);
            if (_disposed || generation != _generation || State != TabState.Ready) return;
            _redactScriptGeneration = generation;
        }
        if (Banner == "crashReloaded") HideBanner(); // read by now
        if (!CanShowRedact) return; // a notice with a choice to make: it comes first, the marking cannot go without its buttons
        RedactMode = true;
        PostRedactMode();
        ShowRedact();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    void PostRedactMode() => Post(new { v = 1, type = "redactMode", on = RedactMode, label = Strings.RedactRemoveMark });

    // The marks go too.
    public void StopRedact()
    {
        if (!RedactMode) return;
        EndRedactMode();
        PostRedactMode();
        if (Banner == "redact") HideBanner();
        UpdatePagesBanner();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    void EndRedactMode()
    {
        RedactMode = false;
        MarksPending = false;
        _marks.Clear();
    }

    // The page is gone with its marks (reload, crash): said, never silent.
    void ResetRedact()
    {
        var lost = MarksPending;
        EndRedactMode();
        CancelRedact();
        EndRedactRequests();
        if (Banner == "redact") HideBanner();
        if (lost) MarksLost?.Invoke(this, EventArgs.Empty);
    }

    void EndRedactRequests()
    {
        _pendingPicture?.TrySetResult(null);
        _pendingRedactCheck?.TrySetResult(null);
    }

    // Not a minor banner: no notice takes its place while something may look safe that is not.
    bool CanShowRedact => Banner == "redact" || s_minorBanners.Contains(Banner);

    void ShowRedact()
    {
        if (!CanShowRedact) return;
        if (Marks == 0)
            ShowBanner("redact", Strings.RedactMark, ("redactStop", Strings.ButtonRedactStop, StopRedact));
        else
        {
            ShowBanner("redact", Marks == 1 ? Strings.RedactMarkedOne : Strings.Format(Strings.RedactMarked, Marks),
                ("redactCopy", Strings.ButtonRedactCopy, () => RedactCopyRequested?.Invoke(this, EventArgs.Empty)),
                ("redactStop", Strings.ButtonRedactStop, StopRedact));
        }
    }

    // ---- Making the copy ----

    public CancellationToken BeginRedact()
    {
        _redacting = new CancellationTokenSource();
        Post(new { v = 1, type = "redactLock", on = true });
        return _redacting.Token;
    }

    public void CancelRedact() => _redacting?.Cancel();

    // done: a copy was saved; the marks stay, in case something was forgotten, and are no longer pending.
    public void EndRedact(bool done)
    {
        _redacting?.Dispose();
        _redacting = null;
        if (_disposed) return;
        if (done) MarksPending = false;
        Server.ServeCopy(null);
        Post(new { v = 1, type = "redactLock", on = false });
        if (RedactMode) ShowRedact();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ShowRedactProgress(string text)
    {
        if (Banner == "redact" && _bannerActions.ContainsKey("redactCancel"))
        {
            _bannerText = text;
            if (_banner.Controls.Count > 0 && _banner.Controls[0].Controls.OfType<Label>().FirstOrDefault() is { } label) label.Text = text;
            return;
        }
        if (CanShowRedact) ShowBanner("redact", text, ("redactCancel", Strings.ButtonCancel, CancelRedact));
    }

    // One page: redactPage -> redactPageReady {width, height, format, size} -> shared buffer -> redactPageWritten. Null: it could not be drawn.
    public Task<PagePicture?> RequestRedactPageAsync(int page, CancellationToken cancellation)
    {
        _redactPage = page;
        _pendingPicture = new TaskCompletionSource<PagePicture?>();
        return RedactRequestAsync(_pendingPicture, RedactPageTimeout,
            id => Post(new { v = 1, type = "redactPage", requestId = id, page, maxSide = BridgeValidator.MaxRedactSide, maxPixels = BridgeValidator.MaxRedactPixels }), cancellation);
    }

    // The page reads the copy, not written anywhere yet. Null: it did not answer.
    public Task<RedactionCheck?> CheckRedactedAsync(byte[] copy, IReadOnlyCollection<int> pictures, string name, CancellationToken cancellation)
    {
        var url = Server.ServeCopy(copy);
        _redactFound.Clear();
        _pendingRedactCheck = new TaskCompletionSource<RedactionCheck?>();
        return RedactRequestAsync(_pendingRedactCheck, RedactCheckTimeout, id => Post(new { v = 1, type = "redactCheck", requestId = id, url, name, pages = pictures }), cancellation);
    }

    // Through the one-request-at-a-time machine of the saves.
    async Task<T?> RedactRequestAsync<T>(TaskCompletionSource<T?> pending, TimeSpan timeout, Action<int> post, CancellationToken cancellation) where T : class
    {
        if (_disposed || State != TabState.Ready || CoreOrNull() is null || _pending is not null || _inserting is not null || _pendingOrder is not null) return null;
        var id = ++_requestId;
        var generation = _generation;
        try
        {
            _validator.BeginRequest(id);
            post(id);
            return await pending.Task.WaitAsync(timeout, cancellation).ConfigureAwait(true);
        }
        catch (Exception e) when (e is OperationCanceledException or TimeoutException)
        {
            if (generation == _generation) _validator.EndRequest();
            if (e is TimeoutException) Log.Write($"tab {Origin}: no answer for the redacted copy");
            return null;
        }
        finally
        {
            _redactBuffer?.Dispose();
            _redactBuffer = null;
        }
    }

    void OnRedactMessage(BridgeMessage message)
    {
        switch (message)
        {
            case RedactRequestMessage:
                RedactRequested?.Invoke(this, EventArgs.Empty);
                break;
            case RedactMarksMessage m when RedactMode && !Redacting:
                if (m.Count > 0)
                    _marks[m.Page] = m.Count;
                else
                    _marks.Remove(m.Page);
                MarksPending = _marks.Count > 0;
                ShowRedact();
                Changed?.Invoke(this, EventArgs.Empty);
                break;
            case RedactPrintMessage:
                RedactPrintRefused?.Invoke(this, EventArgs.Empty);
                break;
            case RedactPageReadyMessage m:
                OnRedactPageReady(m);
                break;
            case RedactPageWrittenMessage:
                OnRedactPageWritten();
                break;
            case RedactPageFailedMessage:
                _pendingPicture?.TrySetResult(null);
                break;
            case RedactFoundMessage m:
                _redactFound.Add(m.Page);
                break;
            case RedactCheckedMessage m:
                _pendingRedactCheck?.TrySetResult(new RedactionCheck(m.Ok, [.. _redactFound.Distinct().Order()], m.InName));
                break;
        }
    }

    void OnRedactPageReady(RedactPageReadyMessage m)
    {
        if (_pendingPicture is null || _environment is null || CoreOrNull() is not { } core) return;
        _redactPicture = m;
        try
        {
            _redactBuffer = _environment.CreateSharedBuffer((ulong)m.Size);
            core.PostSharedBufferToScript(_redactBuffer, CoreWebView2SharedBufferAccess.ReadWrite, JsonSerializer.Serialize(new { requestId = m.RequestId, kind = "redactPage" }));
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException or OutOfMemoryException)
        {
            Log.Error($"tab {Origin}: redacted page buffer", e);
            _validator.EndRequest();
            _pendingPicture.TrySetResult(null);
        }
    }

    void OnRedactPageWritten()
    {
        if (_pendingPicture is not { } pending || _redactBuffer is not { } buffer || _redactPicture is not { } m) return;
        var page = _redactPage;
        // Pixels of 10 to 35 MB for each page: the same memory for all of them.
        var pixels = m.Format == "jpeg" ? null : ArrayPool<byte>.Shared.Rent(m.Size);
        var bytes = pixels ?? new byte[m.Size];
        try
        {
            using (var stream = buffer.OpenStream()) stream.ReadExactly(bytes, 0, m.Size);
            // Compressed off the UI thread: a page of text at 300 dpi takes a few tenths of a second.
            var scale = m.Scale / 1e6;
            Task.Run(() => m.Format == "jpeg" ? PagePicture.FromJpeg(page, m.Width, m.Height, scale, bytes) : PagePicture.FromPixels(page, m.Width, m.Height, scale, m.Format == "grey" ? 1 : 3, bytes.AsSpan(0, m.Size)))
                .ContinueWith(t =>
                {
                    if (pixels is not null) ArrayPool<byte>.Shared.Return(pixels);
                    pending.TrySetResult(t.IsCompletedSuccessfully ? t.Result : null);
                }, TaskScheduler.Default);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            Log.Error($"tab {Origin}: read redacted page", e);
            if (pixels is not null) ArrayPool<byte>.Shared.Return(pixels);
            pending.TrySetResult(null);
        }
    }
}
