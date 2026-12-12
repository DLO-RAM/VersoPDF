using VersoPdf.Localization;

namespace VersoPdf.App;

public enum SaveChoice { Save, DontSave, Cancel }

public enum ExternalChangeChoice { Overwrite, SaveAs, Cancel }

// All user-facing boxes go through this interface; test mode records them and answers from a script (F5).
public interface IUserPrompt
{
    void ShowError(IWin32Window? owner, string text);

    // Information only; kind identifies it for tests (e.g. "tabsReloaded"); a code makes it an error (e.g. flattenError).
    void ShowInfo(IWin32Window? owner, string kind, string text, string? code = null);

    // A notice before an action (e.g. "flattenWarning"): true = continue (button "Continue", or continueLabel; the other one is Cancel/Dismiss).
    bool ConfirmContinue(IWin32Window? owner, string kind, string text, string? continueLabel = null);

    // Path chosen in the host's open / save dialog, or null when cancelled. The request gives the purpose, folder and name (F13).
    string? AskOpenFile(IWin32Window? owner, FileDialogRequest request);
    string? AskSaveFile(IWin32Window? owner, FileDialogRequest request);

    // An attachment of the document: any file type, the name it has in the PDF.
    string? AskSaveAttachment(IWin32Window? owner, FileDialogRequest request);

    SaveChoice AskSaveChanges(IWin32Window? owner, string documentName);
    ExternalChangeChoice AskExternalChange(IWin32Window? owner, string documentName);

    // code: the WriteOutcome name (ReadOnly, Locked, AccessDenied, DiskFull, Corrupt, Failed).
    void ShowSaveError(IWin32Window? owner, string code, string text);

    // text contains the real URL; true = open it.
    bool ConfirmExternal(IWin32Window? owner, string text);

    // Reloading would lose unsaved changes of documentName: true = reload anyway.
    bool ConfirmDiscard(IWin32Window? owner, string documentName);

    // A short text typed by the user (kind identifies it for tests, e.g. "signatureRename"); null when cancelled.
    string? AskText(IWin32Window? owner, string kind, string title, string initial);

    // F19: the "Manage signatures" dialog, which acts through the controller.
    void ManageSignatures(IWin32Window? owner, Signatures.SignatureManager manager);

    // F22: the About dialog. Default: nothing, so that older implementations keep compiling.
    void ShowAbout(IWin32Window? owner, AboutInfo info)
    {
    }
}

public sealed class MessageBoxPrompt : IUserPrompt
{
    public void ShowError(IWin32Window? owner, string text) =>
        MessageBox.Show(owner, text, Strings.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);

    public void ShowInfo(IWin32Window? owner, string kind, string text, string? code = null) =>
        MessageBox.Show(owner, text, Strings.AppTitle, MessageBoxButtons.OK, code is null ? MessageBoxIcon.Information : MessageBoxIcon.Error);

    public bool ConfirmContinue(IWin32Window? owner, string kind, string text, string? continueLabel = null) =>
        Ask(owner, text, false, (continueLabel ?? Strings.ButtonContinue, true), (continueLabel is null ? Strings.ButtonCancel : Strings.ButtonDismiss, false));

    public void ShowSaveError(IWin32Window? owner, string code, string text) => ShowError(owner, text);

    public string? AskOpenFile(IWin32Window? owner, FileDialogRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var images = request.Purpose == FileDialogPurpose.SignatureImage;
        using var dialog = new OpenFileDialog { Filter = images ? Strings.ImageDialogFilter : Strings.OpenDialogFilter, CheckFileExists = true, Multiselect = false };
        return Show(owner, dialog, request);
    }

    public string? AskSaveFile(IWin32Window? owner, FileDialogRequest request)
    {
        using var dialog = new SaveFileDialog { Filter = Strings.OpenDialogFilter, DefaultExt = "pdf", AddExtension = true, OverwritePrompt = true };
        return Show(owner, dialog, request);
    }

    public string? AskSaveAttachment(IWin32Window? owner, FileDialogRequest request)
    {
        using var dialog = new SaveFileDialog { Filter = Strings.AllFilesFilter, AddExtension = false, OverwritePrompt = true };
        return Show(owner, dialog, request);
    }

    // WinForms applies ClientGuid, then FileName, then InitialDirectory as the dialog's folder (SetFolder), over Windows' memory.
    static string? Show(IWin32Window? owner, FileDialog dialog, FileDialogRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        dialog.ClientGuid = FileDialogs.ClientGuid(request.Purpose);
        dialog.InitialDirectory = request.Folder ?? "";
        dialog.FileName = request.FileName ?? "";
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null;
    }

    public SaveChoice AskSaveChanges(IWin32Window? owner, string documentName) =>
        Ask(owner, Strings.Format(Strings.ConfirmClose, documentName), SaveChoice.Cancel,
            (Strings.ButtonSave, SaveChoice.Save), (Strings.ButtonDontSave, SaveChoice.DontSave), (Strings.ButtonCancel, SaveChoice.Cancel));

    public ExternalChangeChoice AskExternalChange(IWin32Window? owner, string documentName) =>
        Ask(owner, Strings.Format(Strings.ExternalChange, documentName), ExternalChangeChoice.Cancel,
            (Strings.ButtonOverwrite, ExternalChangeChoice.Overwrite), (Strings.ButtonSaveAs, ExternalChangeChoice.SaveAs), (Strings.ButtonCancel, ExternalChangeChoice.Cancel));

    // Open = Yes; Cancel, Esc and closing the box = not open (ExternalLinkHandler.IsOpen).
    public bool ConfirmExternal(IWin32Window? owner, string text) =>
        ExternalLinkHandlerIsOpen(Ask(owner, text, DialogResult.Cancel, (Strings.ButtonOpen, DialogResult.Yes), (Strings.ButtonCancel, DialogResult.Cancel)));

    public bool ConfirmDiscard(IWin32Window? owner, string documentName) =>
        Ask(owner, Strings.Format(Strings.ConfirmDiscard, documentName), false, (Strings.ButtonReload, true), (Strings.ButtonCancel, false));

    public string? AskText(IWin32Window? owner, string kind, string title, string initial)
    {
        using var form = new TextPromptForm(title, initial);
        return form.ShowDialog(owner) == DialogResult.OK ? form.Value : null;
    }

    public void ManageSignatures(IWin32Window? owner, Signatures.SignatureManager manager)
    {
        using var form = new SignatureManagerForm(manager);
        form.ShowDialog(owner);
    }

    public void ShowAbout(IWin32Window? owner, AboutInfo info)
    {
        using var form = new AboutForm(info);
        form.ShowDialog(owner);
    }

    static bool ExternalLinkHandlerIsOpen(DialogResult r) => VersoPdf.Web.ExternalLinkHandler.IsOpen(r);

    // Task dialog with labelled buttons. dismissed: the answer for Esc / closing the box, and the default button (the safe choice).
    static T Ask<T>(IWin32Window? owner, string text, T dismissed, params (string Label, T Value)[] choices)
    {
        var buttons = choices.Select(c => new TaskDialogButton(c.Label)).ToList();
        var page = new TaskDialogPage { Caption = Strings.AppTitle, Text = text, AllowCancel = true };
        foreach (var b in buttons) page.Buttons.Add(b);
        var safe = Array.FindIndex(choices, c => EqualityComparer<T>.Default.Equals(c.Value, dismissed));
        if (safe >= 0) page.DefaultButton = buttons[safe];
        var clicked = owner is null ? TaskDialog.ShowDialog(page) : TaskDialog.ShowDialog(owner, page);
        var index = buttons.IndexOf(clicked);
        return index >= 0 ? choices[index].Value : dismissed;
    }
}

// Files forwarded by later launches (pipe thread) are held until the window can take them (UI thread).
// Post returns false when the window refuses (closing, UI not answering): the client then retries (F1).
public sealed class FileInbox
{
    readonly Lock _lock = new();
    readonly List<IReadOnlyList<string>> _pending = [];
    Func<IReadOnlyList<string>, bool>? _handler;

    public bool Post(IReadOnlyList<string> files)
    {
        Func<IReadOnlyList<string>, bool>? handler;
        lock (_lock)
        {
            handler = _handler;
            if (handler is null)
            {
                _pending.Add(files);
                return true;
            } // window still starting: taken at Attach
        }
        return handler(files);
    }

    public void Attach(Func<IReadOnlyList<string>, bool> handler)
    {
        List<IReadOnlyList<string>> pending;
        lock (_lock)
        {
            _handler = handler;
            pending = [.. _pending];
            _pending.Clear();
        }
        foreach (var files in pending) handler(files);
    }
}
