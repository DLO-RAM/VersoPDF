using VersoPdf.Documents;
using VersoPdf.Resilience;
using VersoPdf.Windowing;

namespace VersoPdf.App;

public sealed record ToolsMenuItemState(string Id, string Text, bool Checked, bool Enabled);

// F20: the session (tabs reopened at startup) and Ctrl+Shift+T (the last closed tab).
public sealed partial class MainForm
{
    const string RestoreSessionId = "restoreSession";
    static readonly TimeSpan SessionWriteDelay = TimeSpan.FromSeconds(2);
    readonly ClosedTabs _closedTabs = new();
    System.Windows.Forms.Timer? _sessionTimer;
    bool _restoreSession = true;
    // What settings.json holds: settings.json is rewritten only when the session really changed (F15: an activation of
    // the tab already active writes nothing).
    SessionState? _writtenSession;

    public IReadOnlyList<string> ClosedTabList => _closedTabs.Items;

    public bool RestoreSession => _restoreSession;

    // F20, lazy: the session's tabs appear at once, pending (nothing read, no WebView2); the startup files then open
    // as usual, after them in the strip, the last one active. Without a startup file, the session's active tab is activated, hence
    // loaded. Under the open lock: files forwarded meanwhile by later launches open after them.
    async Task OpenStartupAsync()
    {
        await _openLock.WaitAsync().ConfigureAwait(true);
        try
        {
            var saved = _restoreSession ? _settings.LoadSession() : null;
            _writtenSession = saved;
            var plan = Session.Plan(saved, _options.Files, _restoreSession);
            foreach (var open in plan.Opens.Where(o => o.Origin == SessionOrigin.Session)) AddPendingTab(open.Path);
            UpdateView();
            foreach (var open in plan.Opens.Where(o => o.Origin == SessionOrigin.Startup))
            {
                if (IsDisposed || _closing) return;
                await OpenOneAsync(open.Path).ConfigureAwait(true);
            }
            if (_active < 0 && _tabs.Count > 0)
            {
                var activePath = plan.ActivePath is null ? null : PathOrNull(plan.ActivePath);
                var index = activePath is null ? -1 : _tabs.FindIndex(t => string.Equals(t.Path, activePath, StringComparison.OrdinalIgnoreCase));
                ActivateAndLoad(index >= 0 ? index : 0); // the tab shown at startup loads at once
            }
        }
        finally
        {
            _openLock.Release();
        }
        // Written at once (a single event, not a burst): settings.json is not rewritten 2 s later, after the startup files and the
        // recent files have been written (F15).
        if (!IsDisposed && !_closing) WriteSession();
    }

    // A session tab shown in the strip without reading its file (F20).
    void AddPendingTab(string path)
    {
        var full = PathOrNull(path) ?? path;
        if (IndexOf(null, full) >= 0) return;
        // No bridge script yet: it is built when the tab loads (the preferences of then).
        var tab = WireTab(DocumentTab.Pending(full, WebRoot, recordRequests: _options.TestMode is not null, "",
            devTools: _options.TestMode is { ProductionSettings: false }, TryShortcut));
        _tabs.Add(tab);
        _content.Controls.Add(tab.Host);
    }

    // The first activation of a pending tab reads its file (DocumentRegistry, same refusals) and loads it; a file that cannot be
    // read gives the usual opening message and the tab goes (its entry is consumed: not offered by Ctrl+Shift+T).
    // F20: loaded only once it stays active for 200 ms (Ctrl+Tab across many tabs starts no renderer).
    async Task LoadPendingWhenSettledAsync(DocumentTab tab)
    {
        await Task.Delay(PendingLoadDelay).ConfigureAwait(true);
        if (IsDisposed || _closing || _active < 0 || _active >= _tabs.Count || _tabs[_active] != tab || !tab.IsPending) return;
        await LoadPendingAsync(tab).ConfigureAwait(true);
    }

    static readonly TimeSpan PendingLoadDelay = TimeSpan.FromMilliseconds(200);

    async Task LoadPendingAsync(DocumentTab tab)
    {
        if (!_pendingLoads.Add(tab)) return;
        try
        {
            tab.MarkReading();
            DocumentSnapshot doc;
            try
            {
                doc = await Task.Run(() => _registry.OpenAsync(tab.Path)).ConfigureAwait(true); // off the UI thread
            }
            catch (DocumentOpenException ex)
            {
                Log.Write($"session tab not loaded: {ex.Error} ({ex.InnerException?.GetType().Name})");
                if (_tabs.Contains(tab)) RemoveTab(tab, rememberClosed: false);
                ShowError(OpenErrorText(ex));
                return;
            }
            if (IsDisposed || _closing || !_tabs.Contains(tab))
            {
                tab.ReturnToPending();
                return;
            }
            // The same file, under another spelling, already open in another tab: that tab stays.
            if (IndexOf(doc.FileId, doc.Path, except: tab) is var other and >= 0)
            {
                var existing = _tabs[other];
                RemoveTab(tab, rememberClosed: false);
                ActivateTab(_tabs.IndexOf(existing));
                return;
            }
            var envTask = _environment;
            var env = envTask is null ? null : await envTask.ConfigureAwait(true);
            // The engine recreated meanwhile (or none): back to pending, loaded at the next activation.
            if (env is null || IsDisposed || _closing || !_tabs.Contains(tab) || !ReferenceEquals(_environment, envTask))
            {
                tab.ReturnToPending();
                return;
            }
            tab.Load(doc, BridgeScript());
            await InitializeTabAsync(tab, env, envTask).ConfigureAwait(true);
        }
        finally
        {
            _pendingLoads.Remove(tab);
        }
    }

    readonly HashSet<DocumentTab> _pendingLoads = [];

    // A write for a burst of changes (opening, closing, activating, Save As), 2 s after the first one.
    void ScheduleSessionWrite()
    {
        if (!_restoreSession || _closing || _shutdown.Agreed || IsDisposed) return;
        if (_sessionTimer is null)
        {
            _sessionTimer = new System.Windows.Forms.Timer { Interval = (int)SessionWriteDelay.TotalMilliseconds };
            _sessionTimer.Tick += (_, _) =>
            {
                _sessionTimer.Stop();
                WriteSession();
            };
        }
        if (!_sessionTimer.Enabled) _sessionTimer.Start();
    }

    // The tabs in order (failed ones left out, except those failed with the engine: Session.Reopens), the active one; an error
    // is logged, never shown. After a yes to a shutdown query, the session written then stays (F20).
    void WriteSession()
    {
        _sessionTimer?.Stop();
        if (_shutdown.Agreed) return;
        WriteCurrentSession();
    }

    // WriteSession, whatever the shutdown agreement.
    void WriteCurrentSession()
    {
        if (!_restoreSession) return;
        var session = Session.Capture([.. _tabs.Select(t => (t.Path, Session.Reopens(t.State == TabState.Failed, t.FailureReason)))], _active);
        if (_writtenSession is { } written && written.Active == session.Active && written.Files.SequenceEqual(session.Files, StringComparer.Ordinal)) return;
        try
        {
            _settings.SaveSession(session);
            _writtenSession = session;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("session", e);
        }
    }

    // Tools > Reopen last session at startup. Turned off, the session is removed from settings.json at once.
    void SetRestoreSession(bool restore)
    {
        _restoreSession = restore;
        if (_restoreSessionItem is not null) _restoreSessionItem.Checked = restore;
        try
        {
            _settings.SaveRestoreSession(restore);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("restore session", e);
        }
        _writtenSession = null;
        if (restore) WriteSession();
    }

    // Ctrl+Shift+T: the last tab closed, at the end of the tab strip (already open: activated; missing: the usual open error).
    public void ReopenClosedTab()
    {
        if (_closedTabs.Pop() is { } path) Ui.Run(() => OpenFilesAsync([path]));
    }

    // Test mode: the Tools menu as it would open.
    public IReadOnlyList<ToolsMenuItemState> ToolsMenuState() =>
        _toolsMenu is null ? [] : [.. _toolsMenu.DropDownItems.OfType<ToolStripMenuItem>().Select(i => new ToolsMenuItemState(i.Name ?? "", i.Text ?? "", i.Checked, i.Enabled))];

    // Test mode: a click on a Tools item (restoreSession, register, unregister). False when absent or disabled.
    public bool ClickToolsMenu(string id)
    {
        if (_toolsMenu?.DropDownItems[id] is not ToolStripMenuItem { Enabled: true } item) return false;
        item.PerformClick();
        return true;
    }
}
