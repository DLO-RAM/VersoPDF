using VersoPdf.Documents;
using VersoPdf.Flatten;
using VersoPdf.Localization;
using VersoPdf.Resilience;

namespace VersoPdf.App;

// F30: the F5 key reads the file of the tab again when another program changed it since the tab read or wrote it, compared by content
// as the external-change check of a save (F5). Unchanged: nothing happens, the page is not reloaded (S4). Unsaved changes: the user
// chooses first. A file gone, incomplete or no longer a PDF is said, and the tab keeps what it shows. Never on its own: no watcher.
public sealed partial class MainForm
{
    // Queued like a save: it waits for the tab's running operation, and a close waits for it.
    public void ReloadActive()
    {
        if (_active < 0) return;
        var tab = _tabs[_active];
        if (tab.State is not (TabState.Ready or TabState.Failed)) return;
        Ui.Run(() => RunExclusiveAsync(tab, () => ReloadAsync(tab)));
    }

    async Task<bool> ReloadAsync(DocumentTab tab)
    {
        DocumentSnapshot read;
        try
        {
            read = await Task.Run(() => _registry.OpenAsync(tab.Path)).ConfigureAwait(true); // off the UI thread: a share may not answer
        }
        catch (DocumentOpenException ex)
        {
            Log.Write($"reload refused: {ex.Error}");
            if (IsOpen(tab)) ShowError(OpenErrorText(ex));
            return false;
        }
        if (!IsOpen(tab)) return false;
        if (read.Sha256 == tab.Document.Sha256 && tab.State == TabState.Ready) return false;
        var name = DisplayText.Sanitize(tab.Title);
        // A program still writing it: the next F5 reads it whole.
        if (!SafeFileWriter.LooksComplete(read.Bytes))
        {
            Log.Write("reload refused: incomplete");
            _options.Prompt.ShowInfo(this, "reloadIncomplete", Strings.Format(Strings.ReloadIncomplete, name));
            return false;
        }
        if (tab.Dirty && !_options.Prompt.ConfirmContinue(this, "reloadDiscards", Strings.Format(Strings.ReloadDiscards, name), Strings.ButtonReload)) return false;
        if (!IsOpen(tab)) return false;
        Log.Write("reload: changed by another program");
        tab.ReloadFromDisk(read, tab.LastPage ?? 1);
        return false;
    }
}
