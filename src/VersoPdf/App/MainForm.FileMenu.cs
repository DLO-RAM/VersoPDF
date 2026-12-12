using VersoPdf.Flatten;
using VersoPdf.Localization;
using VersoPdf.Resilience;
using VersoPdf.Windowing;

namespace VersoPdf.App;

public sealed record FileMenuItemState(string Id, string Text, string Shortcut, bool Enabled);

public sealed record ToolbarItemState(string Id, string Text, bool Enabled);

// F15: File menu and recent files. Items call the existing commands; shortcuts are only displayed here,
// they are handled by TryShortcut (ShortcutKeys would make the ToolStrip handle them a second time).
public sealed partial class MainForm
{
    const string RecentId = "recent";
    const string ClearRecentId = "clearRecent";
    static readonly TimeSpan RecentCheckTimeout = TimeSpan.FromSeconds(2);
    static readonly string[] s_needTab = ["save", "saveAs", "flatten", "closeTab"];
    ToolStripDropDownButton? _fileMenu;
    ToolStripMenuItem? _recentMenu;

    public IReadOnlyList<string> RecentFileList => _recent.Items;

    ToolStripDropDownButton BuildFileMenu()
    {
        ToolStripMenuItem Item(string id, string text, string? shortcut, Action click)
        {
            var item = new ToolStripMenuItem(text) { Name = id, ShortcutKeyDisplayString = shortcut };
            item.Click += (_, _) => click();
            return item;
        }
        _recentMenu = new ToolStripMenuItem(Strings.MenuRecent) { Name = RecentId };
        _recentMenu.DropDown.ShowItemToolTips = true;
        _fileMenu = new ToolStripDropDownButton(Strings.MenuFile) { Name = "file" };
        _fileMenu.DropDownItems.AddRange([
            Item("open", Strings.MenuOpen, Strings.ShortcutOpen, OpenWithDialog),
            _recentMenu,
            new ToolStripSeparator(),
            Item("save", Strings.MenuSave, Strings.ShortcutSave, () => SaveActive(saveAs: false)),
            Item("saveAs", Strings.MenuSaveAs, Strings.ShortcutSaveAs, () => SaveActive(saveAs: true)),
            Item("flatten", Strings.MenuFlatten, null, FlattenActive),
            new ToolStripSeparator(),
            Item("closeTab", Strings.MenuCloseTab, Strings.ShortcutCloseTab, CloseActiveTab),
            new ToolStripSeparator(),
            Item("exit", Strings.MenuExit, null, Close),
        ]);
        _fileMenu.DropDownOpening += (_, _) => UpdateFileMenu();
        StyleMenus(_fileMenu, _recentMenu);
        UpdateFileMenu(); // the recent submenu needs an item for its arrow
        return _fileMenu;
    }

    // What opening the menu shows: document commands need a tab; the recent submenu is rebuilt from the list.
    void UpdateFileMenu()
    {
        if (_fileMenu is null || _recentMenu is null) return;
        foreach (var id in s_needTab) _fileMenu.DropDownItems[id]!.Enabled = _active >= 0;
        var old = _recentMenu.DropDownItems.Cast<ToolStripItem>().ToList();
        _recentMenu.DropDownItems.Clear();
        foreach (var item in old) item.Dispose();
        var paths = _recent.Items.ToList();
        for (var i = 0; i < paths.Count; i++)
        {
            var path = paths[i];
            // Shown sanitized (MenuText, DisplayText.Sanitize), stored as is.
            var text = RecentFiles.MenuText(i, path);
            var name = RecentId + ":" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var item = new ToolStripMenuItem(text) { Name = name, ToolTipText = DisplayText.Sanitize(path, DisplayText.MaxPathElements) };
            item.Click += (_, _) => Ui.Run(() => OpenRecentAsync(path));
            _recentMenu.DropDownItems.Add(item);
        }
        if (paths.Count == 0) _recentMenu.DropDownItems.Add(new ToolStripMenuItem(Strings.MenuRecentEmpty) { Enabled = false });
        _recentMenu.DropDownItems.Add(new ToolStripSeparator());
        var clear = new ToolStripMenuItem(Strings.MenuRecentClear) { Name = ClearRecentId, Enabled = paths.Count > 0 };
        clear.Click += (_, _) => ChangeRecent(r => r.Clear());
        _recentMenu.DropDownItems.Add(clear);
    }

    // Alt+F (TryShortcut). The hidden test window never shows a menu: a drop-down is moved onto a screen.
    void ShowFileMenu()
    {
        if (!HiddenTestWindow) _fileMenu?.ShowDropDown();
    }

    // Test mode: the menu as it would open, without showing it.
    public IReadOnlyList<FileMenuItemState> FileMenuState()
    {
        UpdateFileMenu();
        return _fileMenu is null ? [] : [.. _fileMenu.DropDownItems.OfType<ToolStripMenuItem>().Select(i => new FileMenuItemState(i.Name ?? "", i.Text ?? "", i.ShortcutKeyDisplayString ?? "", i.Enabled))];
    }

    // Test mode: a click on an item (open, recent:<i>, clearRecent, save, ...). False when it does not exist or is disabled.
    public bool ClickFileMenu(string id)
    {
        UpdateFileMenu();
        var item = _fileMenu?.DropDownItems[id] ?? _recentMenu?.DropDownItems[id];
        if (item is not { Enabled: true }) return false;
        item.PerformClick();
        return true;
    }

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
