using VersoPdf.Documents;
using VersoPdf.Flatten;
using VersoPdf.Localization;
using VersoPdf.Resilience;

namespace VersoPdf.App;

// F25: "Combine files…": several PDFs, as they are on disk, into a new one, written by qpdf; it opens in a tab.
public sealed partial class MainForm
{
    bool _combining;

    // An operation of the tab that asked (F5): closing it waits. A second request while one is open does nothing.
    void AttachCombine(DocumentTab tab) => tab.CombineRequested += (_, _) => BeginInvoke(() =>
    {
        if (_combining || !IsOpen(tab) || !ConfirmMarksStay(tab)) return;
        _combining = true;
        Ui.Run(async () =>
        {
            try
            {
                await RunExclusiveAsync(tab, () => CombineAsync(tab)).ConfigureAwait(true);
            }
            finally
            {
                _combining = false;
            }
        });
    });

    // The list comes back after a refusal, as the user left it, until the files are combined or the dialog is cancelled.
    async Task<bool> CombineAsync(DocumentTab tab)
    {
        IReadOnlyList<string> paths = [tab.Path];
        while (IsOpen(tab) && _options.Prompt.AskCombine(this, paths) is { Count: >= 2 } chosen)
        {
            paths = chosen;
            if (await ReadToCombineAsync(tab, paths).ConfigureAwait(true) is not { } documents) continue;
            if (!IsOpen(tab)) return false;
            // F31: the tab's own file first is a preview's temporary PDF: the dialog starts at its web page instead.
            var first = string.Equals(paths[0], tab.Path, StringComparison.OrdinalIgnoreCase) ? tab.DialogPath : paths[0];
            var request = await WithExistingFolderAsync(FileDialogs.Combined(first)).ConfigureAwait(true);
            if (!IsOpen(tab)) return false;
            if (_options.Prompt.AskSaveFile(this, request) is not { } answer || PathOrNull(answer) is not { } target) continue;
            if (!await IsCombineTargetAsync(target, documents).ConfigureAwait(true)) continue;
            if (!IsOpen(tab)) return false;
            var result = await Pages.Combine([.. documents.Select(d => d.Bytes)]).ConfigureAwait(true);
            if (!IsOpen(tab)) return false;
            if (result.Detail is not null) Log.Write($"combine: {result.Status} {Log.ForLog(result.Detail)}");
            if (result.Status != PagesStatus.Ok || result.Bytes is not { } bytes)
            {
                var (kind, text) = CombineRefusal(result.Status, DisplayText.Sanitize(Path.GetFileName(paths[Math.Clamp(result.File, 0, paths.Count - 1)])));
                _options.Prompt.ShowInfo(this, kind, text, result.Status.ToString());
                continue;
            }
            var write = Task.Run(() => _writer.Save(target, bytes, bytes.Length, reference: null));
            TrackWrite(write);
            var written = await write.ConfigureAwait(true);
            Log.Write($"combine {written.Outcome}: {Path.GetFileName(target)}");
            if (written.Outcome != WriteOutcome.Success)
            {
                SaveError(written.Outcome, SaveErrorText(written, Path.GetFileName(target)));
                continue;
            }
            if (result.Repaired) _options.Prompt.ShowInfo(this, "combineRepaired", Strings.PagesRepaired);
            if (IsOpen(tab)) BeginInvoke(() => Ui.Run(() => OpenFilesAsync([target]))); // after this exclusive section: another document
            return false;
        }
        return false;
    }

    // Every file read like a document that is opened. Null: refused, and said, or not confirmed.
    async Task<IReadOnlyList<DocumentSnapshot>?> ReadToCombineAsync(DocumentTab tab, IReadOnlyList<string> paths)
    {
        var documents = new List<DocumentSnapshot>();
        long total = 0;
        foreach (var path in paths)
        {
            DocumentSnapshot document;
            try
            {
                document = await _registry.OpenAsync(path).ConfigureAwait(true);
            }
            catch (DocumentOpenException ex)
            {
                Log.Write($"combine refused: {ex.Error}");
                if (IsOpen(tab)) ShowError(OpenErrorText(ex));
                return null;
            }
            if (!IsOpen(tab)) return null;
            total += document.Size;
            if (total > DocumentRegistry.MaxDocumentBytes)
            {
                var (kind, text) = CombineRefusal(PagesStatus.TooLarge, "");
                _options.Prompt.ShowInfo(this, kind, text, nameof(PagesStatus.TooLarge));
                return null;
            }
            documents.Add(document);
        }
        string Names(IEnumerable<DocumentSnapshot> some) => string.Join(", ", some.Select(d => DisplayText.Sanitize(Path.GetFileName(d.Path))).Distinct(StringComparer.Ordinal));
        var unsaved = documents.Where(d => IndexOf(d.FileId, d.Path) is var i and >= 0 && _tabs[i].Dirty).ToList();
        if (unsaved.Count > 0 && !_options.Prompt.ConfirmContinue(this, "combineUnsaved", Strings.Format(Strings.CombineUnsaved, Names(unsaved)))) return null;
        var signed = documents.Where(d => DocumentCleaner.IsSigned(d.Bytes)).ToList();
        if (signed.Count > 0 && !_options.Prompt.ConfirmContinue(this, "combineSigned", Strings.Format(Strings.CombineSigned, Names(signed)))) return null;
        return documents;
    }

    // Never a file open in a tab, nor one of the files combined: the result would replace it.
    async Task<bool> IsCombineTargetAsync(string target, IReadOnlyList<DocumentSnapshot> documents)
    {
        var isTabFile = await TabFileTestAsync(target).ConfigureAwait(true);
        var id = await Task.Run(() => FileIdentity.Of(target)).ConfigureAwait(true);
        var source = documents.Any(d => FileIdentity.AreSame(id, d.FileId) || string.Equals(d.Path, target, StringComparison.OrdinalIgnoreCase));
        if (!source && !_tabs.Any(isTabFile)) return true;
        _options.Prompt.ShowError(this, Strings.Format(source ? Strings.CombineTargetIsSource : Strings.SaveTargetOpen, DisplayText.Sanitize(Path.GetFileName(target))));
        return false;
    }

    internal static (string Kind, string Text) CombineRefusal(PagesStatus status, string name) => status switch
    {
        PagesStatus.PasswordProtected => ("combinePasswordProtected", Strings.Format(Strings.CombinePasswordProtected, name)),
        PagesStatus.CheckFailed => ("combineCheckFailed", Strings.Format(Strings.CombineCheckFailed, name)),
        PagesStatus.TooLarge => ("combineTooLarge", Strings.Format(Strings.CombineTooLarge, Bridge.BridgeValidator.MaxPages, DocumentRegistry.MaxDocumentBytes >> 20)),
        _ => ("combineFailed", Strings.CombineFailed),
    };
}
