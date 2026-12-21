using VersoPdf.Documents;
using VersoPdf.Flatten;
using VersoPdf.Localization;
using VersoPdf.Resilience;

namespace VersoPdf.App;

// F26: "Password protection…": a copy of the document with a password, with another one, or without. The document itself keeps the
// protection it has, so a password mistyped twice or forgotten never costs it.
public sealed partial class MainForm
{
    bool _askingPassword;
    PasswordWriter? _passwordWriter;

    PasswordWriter Passwords => _passwordWriter ??= new PasswordWriter(new QpdfRunner(QpdfExe, QpdfRunner.DefaultTimeout, QpdfRunner.DefaultMemoryLimit), TempRoot);

    // An operation of the tab (F5). A second request while one is open does nothing.
    void AttachPassword(DocumentTab tab) => tab.PasswordRequested += (_, _) => BeginInvoke(() =>
    {
        if (_askingPassword || !IsOpen(tab) || !ConfirmMarksStay(tab)) return;
        _askingPassword = true;
        Ui.Run(async () =>
        {
            try
            {
                await RunExclusiveAsync(tab, () => PasswordCopyAsync(tab)).ConfigureAwait(true);
            }
            finally
            {
                _askingPassword = false;
            }
        });
    });

    async Task<bool> PasswordCopyAsync(DocumentTab tab)
    {
        var state = await Passwords.StateAsync(tab.Base).ConfigureAwait(true);
        if (!IsOpen(tab)) return false;
        if (state is PasswordState.Unknown or PasswordState.RestrictionsOnly)
        {
            Log.Write($"password copy refused: {state}");
            PasswordError(state.ToString(), state == PasswordState.Unknown ? Strings.PasswordFailed : Strings.PasswordRestricted);
            return false;
        }
        if (tab.Signed && !_options.Prompt.ConfirmContinue(this, "passwordSigned", Strings.Format(Strings.PasswordSigned, DisplayText.Sanitize(tab.Title)))) return false;
        while (IsOpen(tab) && _options.Prompt.AskPassword(this, state == PasswordState.PasswordProtected) is { } change)
        {
            if (change.Current is { } current && await Passwords.CheckAsync(tab.Base, current).ConfigureAwait(true) is var check and not PasswordStatus.Ok)
            {
                if (!IsOpen(tab)) return false;
                PasswordError(check.ToString(), PasswordErrorText(check));
                if (check == PasswordStatus.WrongPassword) continue; // typed again
                return false;
            }
            if (!IsOpen(tab)) return false;
            var name = Path.GetFileNameWithoutExtension(tab.DialogPath); // F31: a preview's copy is named and placed after its web page
            var request = FileDialogs.PasswordCopy(tab.DialogPath, Strings.Format(change.New is null ? Strings.PasswordRemovedName : Strings.PasswordSuggestedName, name));
            if (await AskSaveTargetAsync(tab, copy: request).ConfigureAwait(true) is not { Path: var target }) return false;
            if (await ShownBytesAsync(tab, "password", () => PasswordError("Failed", Strings.PasswordFailed)).ConfigureAwait(true) is not { } document) return false;
            var result = await Passwords.WriteAsync(document.Bytes, change, document.Pages).ConfigureAwait(true);
            if (!IsOpen(tab)) return false;
            if (result.Detail is not null) Log.Write("password copy: " + Log.ForLog(result.Detail));
            if (result.Status != PasswordStatus.Ok || result.Bytes is not { } copy)
            {
                PasswordError(result.Status.ToString(), PasswordErrorText(result.Status));
                return false;
            }
            var write = Task.Run(() => _writer.Save(target, copy, copy.Length, reference: null));
            TrackWrite(write);
            var written = await write.ConfigureAwait(true);
            Log.Write($"password copy {written.Outcome}: {Path.GetFileName(target)}");
            var shown = DisplayText.Sanitize(Path.GetFileName(target));
            if (written.Outcome != WriteOutcome.Success)
                SaveError(written.Outcome, SaveErrorText(written, Path.GetFileName(target)));
            else if (IsOpen(tab))
                _options.Prompt.ShowInfo(this, "passwordCopy", Strings.Format(change.New is null ? Strings.PasswordRemoved : Strings.PasswordSaved, shown));
            return false;
        }
        return false;
    }

    static string PasswordErrorText(PasswordStatus status) => status switch
    {
        PasswordStatus.WrongPassword => Strings.PasswordWrong,
        PasswordStatus.NotOwner => Strings.PasswordNotOwner,
        _ => Strings.PasswordFailed,
    };

    void PasswordError(string code, string text) => _options.Prompt.ShowInfo(this, "passwordError", text, code);
}
