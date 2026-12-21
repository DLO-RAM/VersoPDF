using VersoPdf.Flatten;
using VersoPdf.Localization;
using VersoPdf.Resilience;
using VersoPdf.Windowing;

namespace VersoPdf.App;

public sealed record FileMenuItemState(string Id, string Text, string Shortcut, bool Enabled);

// F15: recent files, in the ribbon's File menu (F29). Its shortcuts are handled by TryShortcut.
public sealed partial class MainForm
{
    static readonly TimeSpan RecentCheckTimeout = TimeSpan.FromSeconds(2);

    public IReadOnlyList<string> RecentFileList => _recent.Items;

    // Alt+F (TryShortcut).
    void ShowFileMenu() => ShowRibbonFileMenu();

    // Test mode: the menu as it would open, without showing it.
    public IReadOnlyList<FileMenuItemState> FileMenuState() => RibbonFileMenuState();

    // Test mode: a click on an item (open, recent:<i>, clearRecent, save, ...). False when it does not exist or is disabled.
    public bool ClickFileMenu(string id) => ClickRibbonFileMenu(id);

    // Removed only when the file is surely gone: its volume answers (drive present, share online) and the file does not exist,
    // even if its folder was deleted. Otherwise (share offline, drive unplugged, no answer in 2 s) the normal open error is shown
    // and the entry kept.
    async Task OpenRecentAsync(string path)
    {
        bool gone;
        try
        {
            gone = await Task.Run(() => Path.GetPathRoot(path) is { Length: > 0 } root && Directory.Exists(root) && !File.Exists(path))
                .WaitAsync(RecentCheckTimeout).ConfigureAwait(true);
        }
        catch (TimeoutException)
        {
            gone = false;
        }
        if (gone)
        {
            ChangeRecent(r => r.Remove(path));
            _options.Prompt.ShowInfo(this, "recentMissing", Strings.Format(Strings.RecentMissing, DisplayText.Sanitize(path, DisplayText.MaxPathElements)));
            return;
        }
        await OpenFilesAsync([path]).ConfigureAwait(true);
    }

    void AddRecent(string path) => ChangeRecent(r => r.Add(path));

    // Written at each change, and only then (a tiny file); an error is logged, never shown.
    void ChangeRecent(Action<RecentFiles> change)
    {
        var before = _recent.Items.ToList();
        change(_recent);
        if (before.SequenceEqual(_recent.Items, StringComparer.Ordinal)) return;
        try
        {
            _settings.SaveRecentFiles(_recent.Items);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("recent files", e);
        }
    }
}
