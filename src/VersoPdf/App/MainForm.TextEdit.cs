using Microsoft.Web.WebView2.Core;
using VersoPdf.Bridge;
using VersoPdf.Documents;
using VersoPdf.Flatten;
using VersoPdf.Resilience;
using VersoPdf.Web;

namespace VersoPdf.App;

// F24: the host's side of text editing: gives the page its content stream, writes the edited paragraph into a copy of the document
// (TextPrinter, TextEditWriter), has the page check it, and only then shows it as the tab's unsaved version.
public sealed partial class MainForm
{
    TextEditWriter? _textWriter;
    string? _textScript;

    TextEditWriter TextWriter => _textWriter ??= new TextEditWriter(new QpdfRunner(QpdfExe, QpdfRunner.DefaultTimeout, QpdfRunner.DefaultMemoryLimit), TempRoot);

    void AttachTextEdit(DocumentTab tab)
    {
        tab.TextModeRequested = () => BeginInvoke(() => ToggleTextEdit(tab));
        tab.TextModeReloaded = () => Ui.Run(() => tab.StartTextModeAsync(TextScript()));
        tab.TextPicked += (_, m) => BeginInvoke(() => Ui.Run(() => AnswerTextPickAsync(tab, m)));
        tab.TextApplied += (_, edit) => BeginInvoke(() => Ui.Run(() => RunExclusiveAsync(tab, () => ApplyTextAsync(tab, edit.Seq, edit.Payload), textFirst: false)));
    }

    string TextScript() => _textScript ??= File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "bridge", "textedit.js"));

    public void ToggleTextEdit()
    {
        if (_active >= 0) ToggleTextEdit(_tabs[_active]);
    }

    void ToggleTextEdit(DocumentTab tab)
    {
        if (!IsOpen(tab) || tab.State != TabState.Ready || tab.RedactMode) return; // F28: the areas marked would be lost
        if (tab.TextMode)
        {
            Ui.Run(() => StopTextEditAsync(tab));
            return;
        }
        // A signed document: the question of F21, once per tab; the user then turns the mode on again.
        if (tab.Signed && !tab.SignedPagesAcknowledged)
        {
            AskSignedPages(tab);
            return;
        }
        Ui.Run(() => tab.StartTextModeAsync(TextScript()));
    }

    // A change being typed is applied first; when it cannot be, the mode stays on and says why.
    static async Task StopTextEditAsync(DocumentTab tab)
    {
        if (!await tab.CommitTextAsync().ConfigureAwait(true)) return;
        tab.StopTextMode();
    }

    // Why nothing can be edited now, or null. Text is edited in the version qpdf reads (the base): annotations and page moves not
    // saved yet are only in the page, and the reload after an edit would lose them.
    static string? TextEditObstacle(DocumentTab tab) =>
        tab.PagesTools is not { } tools ? "busy" : tools.Reason == "password" ? "password"
        : tab.Changes.Dirty || tab.PagesAltered || tools.Reason == "unsaved" ? "unsaved" : null;

    async Task AnswerTextPickAsync(DocumentTab tab, TextPickMessage m)
    {
        if (!IsOpen(tab)) return;
        var obstacle = tab.CurrentSave is { IsCompleted: false } ? "busy" : TextEditObstacle(tab);
        if (obstacle is not null)
        {
            tab.PostTextContent(m.Seq, null, null, obstacle is "password" ? "content" : obstacle);
            return;
        }
        var source = tab.Base;
        var writer = TextWriter;
        var (content, detail) = await Task.Run(() => writer.ReadAsync(source, m.Page)).ConfigureAwait(true);
        if (!IsOpen(tab) || !ReferenceEquals(source, tab.Base)) return;
        if (content is null)
        {
            Log.Write("text edit: content not read: " + Log.ForLog(detail ?? ""));
            tab.PostTextContent(m.Seq, null, null, "content");
            return;
        }
        tab.PostTextContent(m.Seq, tab.Server.ServeTextEdit(content.Content), content.Fonts, null);
    }

    async Task<bool> ApplyTextAsync(DocumentTab tab, int seq, byte[] payload)
    {
        var source = tab.Base;
        var failure = "failed";
        try
        {
            if (TextEditObstacle(tab) is { } obstacle)
            {
                failure = obstacle;
                return false;
            }
            if (TextEdit.Read(payload, tab.NumPages ?? 0) is not { } edit)
            {
                Log.Write("text edit refused: not valid");
                return false;
            }
            if (_environment is not { } pending || await pending.ConfigureAwait(true) is not { } environment) return false;
            var text = edit.Lines.Count == 0 ? null : await TextPrinter.PrintAsync(environment, Handle, edit).ConfigureAwait(true);
            if (!IsOpen(tab)) return false;
            var writer = TextWriter;
            var pages = tab.NumPages ?? 0;
            var result = await Task.Run(() => writer.AttachAsync(source, edit, text, pages)).ConfigureAwait(true);
            if (!IsOpen(tab)) return false;
            if (result.Bytes is not { } bytes)
            {
                Log.Write("text edit: " + Log.ForLog(result.Detail ?? ""));
                return false;
            }
            if (!await tab.VerifyTextAsync(seq, tab.Server.ServeTextEdit(bytes, "application/pdf")).ConfigureAwait(true))
            {
                Log.Write("text edit refused: the page changed outside the paragraph");
                failure = "guard";
                return false;
            }
            if (!IsOpen(tab) || !ReferenceEquals(source, tab.Base)) return false;
            if (TextEditObstacle(tab) is { } late)
            {
                failure = late;
                return false;
            }
            failure = "";
            tab.ReloadWithText(bytes, edit.Page);
            if (result.Repaired) tab.ShowRepairedNotice();
            Log.Write("text edit applied");
            tab.EndTextCommit(true);
            return false;
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or IOException or System.Runtime.InteropServices.COMException)
        {
            Log.Error("text edit", e);
            return false;
        }
        finally
        {
            tab.Server.ServeTextEdit(null);
            if (failure.Length > 0 && IsOpen(tab)) tab.FailTextEdit(seq, failure);
        }
    }
}
