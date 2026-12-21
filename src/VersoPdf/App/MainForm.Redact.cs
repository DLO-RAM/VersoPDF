using System.Globalization;
using VersoPdf.Documents;
using VersoPdf.Flatten;
using VersoPdf.Localization;
using VersoPdf.Resilience;

namespace VersoPdf.App;

// F28: "Redact". The user marks areas; a copy is made in which the marked pages are pictures with those areas black (RedactionWriter), the page checks
// it, and only then is it saved, under another name. The document itself never changes: what is blacked out cannot be brought back.
public sealed partial class MainForm
{
    // The pictures of a copy are held in memory until it is saved.
    const long MaxRedactedBytes = 500L << 20;
    RedactionWriter? _redactionWriter;
    string? _redactScript;

    RedactionWriter Redaction => _redactionWriter ??= new RedactionWriter(new QpdfRunner(QpdfExe, QpdfRunner.DefaultTimeout, QpdfRunner.DefaultMemoryLimit), TempRoot);

    void AttachRedact(DocumentTab tab)
    {
        tab.RedactRequested += (_, _) => BeginInvoke(() =>
        {
            if (!IsOpen(tab) || tab.State != TabState.Ready || tab.RedactMode) return;
            if (tab.PagesTools?.Reason == "password")
            {
                RedactError("password", Strings.Format(Strings.RedactPassword, DisplayText.Sanitize(tab.Title)));
                return;
            }
            _redactScript ??= File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "bridge", "redact.js"));
            Ui.Run(() => StartMarkingAsync(tab, _redactScript));
        });
        tab.RedactPrintRefused += (_, _) => BeginInvoke(() => RedactError("print", Strings.RedactPrint));
        tab.MarksLost += (_, _) => BeginInvoke(() =>
        {
            if (IsOpen(tab)) _options.Prompt.ShowInfo(this, "redactLost", Strings.Format(Strings.RedactLost, DisplayText.Sanitize(tab.Title)));
        });
        tab.RedactCopyRequested += (_, _) => BeginInvoke(() => Ui.Run(() => RequestRedactedCopyAsync(tab)));
    }

    // F24: the text mode ends first, what was typed is applied; when it cannot be, its banner says why and nothing starts.
    async Task StartMarkingAsync(DocumentTab tab, string script)
    {
        if (tab.TextMode)
        {
            await StopTextEditAsync(tab).ConfigureAwait(true);
            if (tab.TextMode || tab.State == TabState.Loading && !await tab.WaitReadyAsync(ReloadWaitTimeout).ConfigureAwait(true)) return;
            if (!IsOpen(tab)) return;
        }
        await tab.StartRedactAsync(script).ConfigureAwait(true);
    }

    async Task RequestRedactedCopyAsync(DocumentTab tab)
    {
        if (!IsOpen(tab) || tab.Redacting || tab.Marks == 0) return;
        // The copy is made from the saved document (or from an insertion not saved yet, which the host has): what only the page knows is saved first.
        if (await tab.CheckModifiedAsync().ConfigureAwait(true) && (tab.Changes.Dirty || tab.PagesAltered))
        {
            if (!IsOpen(tab) || !_options.Prompt.ConfirmContinue(this, "redactSaveFirst", Strings.Format(Strings.RedactSaveFirst, DisplayText.Sanitize(tab.Title)), Strings.ButtonSave)) return;
            if (!await SaveTabAsync(tab, saveAs: false).ConfigureAwait(true)) return;
        }
        if (!IsOpen(tab) || tab.Redacting || tab.Marks == 0) return;
        var cancellation = tab.BeginRedact();
        var done = false;
        try
        {
            await RunExclusiveAsync(tab, async () =>
            {
                done = await RedactAsync(tab, cancellation).ConfigureAwait(true);
                return false;
            }).ConfigureAwait(true);
        }
        finally
        {
            tab.EndRedact(done);
        }
    }

    // True: a copy was saved.
    async Task<bool> RedactAsync(DocumentTab tab, CancellationToken cancellation)
    {
        var name = DisplayText.Sanitize(tab.Title);
        var source = tab.Base;
        var count = tab.NumPages ?? 0;
        var writer = Redaction;
        List<int> marked = [.. tab.MarkedPages];
        FlattenService.DeleteOldFolders(TempRoot);
        bool Stopped() => !IsOpen(tab) || cancellation.IsCancellationRequested || !tab.Redacting;

        tab.ShowRedactProgress(Strings.Format(Strings.RedactProgress, 1, marked.Count));
        RedactionPlan plan;
        try
        {
            plan = await Task.Run(() => writer.PlanAsync(source, marked, count, cancellation), cancellation).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        if (plan.Detail is not null) Log.Write("redact plan: " + Log.ForLog(plan.Detail));
        var all = Enumerable.Range(1, count).ToList();
        var pages = plan.Pages?.ToList();
        var drawn = new Dictionary<int, PagePicture>();
        while (!Stopped())
        {
            var (copy, check, repaired, tooLarge) = pages is null ? default : await MakeRedactedAsync(tab, writer, source, pages, count, drawn, cancellation).ConfigureAwait(true);
            if (Stopped()) return false;
            ActivateTab(_tabs.IndexOf(tab)); // the questions are about this document; another may be shown by now
            if (tooLarge)
            {
                RedactError("TooLarge", Strings.Format(Strings.RedactTooLarge, name));
                return false;
            }
            if (copy is null || check is not { Ok: true })
            {
                // With every page a picture, the document is not read any more: what stopped the first way does not stop this one.
                if (pages?.Count == count || !_options.Prompt.ConfirmContinue(this, "redactTryAll", Strings.Format(Strings.RedactTryAll, name), Strings.ButtonAllPages))
                {
                    if (pages?.Count == count) RedactError("Failed", Strings.Format(Strings.RedactFailed, name));
                    return false;
                }
                pages = all;
                continue;
            }
            switch (_options.Prompt.AskRedactedCopy(this, RedactSummary(marked, pages!, count, check, repaired), pages!.Count < count))
            {
                case RedactChoice.AllPages when pages.Count < count:
                    pages = all;
                    continue;
                case RedactChoice.SaveCopy:
                    return await SaveRedactedAsync(tab, copy).ConfigureAwait(true);
                default:
                    return false;
            }
        }
        return false;
    }

    async Task<(byte[]? Copy, RedactionCheck? Check, bool Repaired, bool TooLarge)> MakeRedactedAsync(DocumentTab tab, RedactionWriter writer, byte[] source, List<int> pages, int count, Dictionary<int, PagePicture> drawn, CancellationToken cancellation)
    {
        for (var i = 0; i < pages.Count; i++)
        {
            if (drawn.ContainsKey(pages[i])) continue;
            tab.ShowRedactProgress(Strings.Format(Strings.RedactProgress, i + 1, pages.Count));
            var picture = await tab.RequestRedactPageAsync(pages[i], cancellation).ConfigureAwait(true);
            if (cancellation.IsCancellationRequested || !IsOpen(tab)) return default;
            if (picture is null)
            {
                Log.Write($"redact: page {pages[i]} not drawn");
                return default;
            }
            drawn[pages[i]] = picture;
            if (drawn.Values.Sum(p => (long)p.Data.Length) > MaxRedactedBytes) return (null, null, false, true);
        }
        tab.ShowRedactProgress(Strings.RedactChecking);
        RedactionResult result;
        try
        {
            result = await Task.Run(() => writer.WriteAsync(source, [.. pages.Select(p => drawn[p])], count, cancellation), cancellation).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return default;
        }
        if (result.Detail is not null) Log.Write("redact: " + Log.ForLog(result.Detail));
        if (result.Bytes is not { } copy || !IsOpen(tab)) return default;
        var check = await tab.CheckRedactedAsync(copy, pages, Path.GetFileNameWithoutExtension(tab.Path), cancellation).ConfigureAwait(true);
        if (check is not { Ok: true }) Log.Write($"redact: the page refused the copy ({(check is null ? "no answer" : "not as expected")})");
        return (copy, check, result.Repaired, false);
    }

    async Task<bool> SaveRedactedAsync(DocumentTab tab, byte[] copy)
    {
        if (await AskSaveTargetAsync(tab, redact: true).ConfigureAwait(true) is not { Path: var target }) return false;
        var write = Task.Run(() => _writer.Save(target, copy, copy.Length, reference: null));
        TrackWrite(write); // the exit waits for the disk write itself
        var result = await write.ConfigureAwait(true);
        Log.Write($"redact {result.Outcome}: {Path.GetFileName(target)}");
        if (result.Outcome != WriteOutcome.Success)
        {
            SaveError(result.Outcome, SaveErrorText(result, Path.GetFileName(target)));
            return false;
        }
        BeginInvoke(() => Ui.Run(() => OpenFilesAsync([target]))); // to be looked at, after this exclusive section
        return true;
    }

    // What the user must know before the copy is saved.
    internal static string RedactSummary(IReadOnlyCollection<int> marked, IReadOnlyCollection<int> pages, int count, RedactionCheck check, bool repaired)
    {
        var all = pages.Count == count;
        List<string> parts = [all ? Strings.RedactReadyAll : Strings.Format(Strings.RedactReady, PageRanges(marked))];
        var shared = pages.Except(marked).ToList();
        if (!all && shared.Count > 0) parts.Add(Strings.Format(Strings.RedactShared, PageRanges(shared)));
        if (check.Pages.Count > 0) parts.Add(Strings.Format(Strings.RedactElsewhere, PageRanges(check.Pages)));
        if (check.InName) parts.Add(Strings.RedactInName);
        parts.Add(all ? Strings.RedactLeftOutAll : Strings.RedactLeftOut);
        if (repaired) parts.Add(Strings.RedactRepaired);
        return string.Join("\n\n", parts);
    }

    // 1, 3-5, 9
    internal static string PageRanges(IEnumerable<int> pages)
    {
        var ranges = new List<(int From, int To)>();
        foreach (var page in pages.Order())
        {
            if (ranges.Count > 0 && ranges[^1].To == page - 1)
                ranges[^1] = (ranges[^1].From, page);
            else
                ranges.Add((page, page));
        }
        return string.Join(", ", ranges.Select(r => r.From == r.To ? r.From.ToString(CultureInfo.CurrentCulture) : string.Create(CultureInfo.CurrentCulture, $"{r.From}-{r.To}")));
    }

    // Saving, flattening or exporting does not black anything out: someone who marked areas may believe it does.
    bool ConfirmMarksStay(DocumentTab tab) => !tab.MarksPending || _options.Prompt.ConfirmContinue(this, "redactSaveMarked", Strings.RedactSaveMarked, Strings.ButtonSave);

    // F28: turning or inserting pages loads the document again, which drops the marks: asked before, not told after. False: leave the pages.
    bool ConfirmMarksDropped(DocumentTab tab) =>
        !tab.MarksPending || _options.Prompt.ConfirmContinue(this, "redactPagesMarked", Strings.RedactPagesMarked, Strings.ButtonChangePages);

    // Just before the pages change: the user agreed to drop the marks (ConfirmMarksDropped). Until then, a cancel keeps them.
    static void DropMarks(DocumentTab tab)
    {
        if (!tab.MarksPending) return;
        tab.CancelRedact();
        tab.StopRedact();
    }

    // The same before a close, which also stops a copy being made. False: keep it open.
    bool ConfirmMarksLost(IReadOnlyList<DocumentTab> tabs)
    {
        foreach (var tab in tabs.Where(t => t.MarksPending).ToList())
        {
            ActivateTab(_tabs.IndexOf(tab));
            if (!_options.Prompt.ConfirmContinue(this, "redactCloseMarked", Strings.Format(Strings.RedactCloseMarked, DisplayText.Sanitize(tab.Title)), Strings.ButtonCloseAnyway)) return false;
            tab.CancelRedact();
            tab.StopRedact();
        }
        return true;
    }

    void RedactError(string code, string text) => _options.Prompt.ShowInfo(this, "redactError", text, code);
}
