using VersoPdf.Documents;
using VersoPdf.Flatten;
using VersoPdf.Localization;

namespace VersoPdf.App;

// F2, F20: what the user reads when a file cannot be opened: a title, an empty line, then what happened and what to do. The file
// is named by its name, not its whole path, and its folder is given where it helps; both are displayed text (a path can carry
// control or bidi characters).
public static class OpenErrorMessage
{
    public static string Text(DocumentOpenError error, string path, bool fromSession = false)
    {
        ArgumentNullException.ThrowIfNull(path);
        var name = Shown(NameOf(path));
        var folder = Shown(FolderOf(path));
        return error switch
        {
            DocumentOpenError.NotFound => Strings.Format(fromSession ? Strings.ErrorNotFoundSession : Strings.ErrorNotFound, name, folder),
            DocumentOpenError.InvalidPath => Strings.Format(Strings.ErrorInvalidPath, Shown(path)),
            DocumentOpenError.AccessDenied => Strings.Format(Strings.ErrorAccessDenied, name, folder),
            DocumentOpenError.TooLarge => Strings.Format(Strings.ErrorTooLarge, name, DocumentRegistry.MaxDocumentBytes >> 20),
            DocumentOpenError.NotAPdf => Strings.Format(Strings.ErrorNotAPdf, name),
            DocumentOpenError.Busy => Strings.Format(Strings.ErrorBusy, name),
            _ => Strings.Format(Strings.ErrorReadFailed, name),
        };
    }

    static string Shown(string text) => DisplayText.Sanitize(text, DisplayText.MaxPathElements);

    // A path that has no name or folder (a bare name, a root) is shown whole where they would be.
    static string NameOf(string path)
    {
        var name = Path.GetFileName(path.TrimEnd('\\', '/'));
        return string.IsNullOrEmpty(name) ? path : name;
    }

    static string FolderOf(string path)
    {
        var folder = Path.GetDirectoryName(path.TrimEnd('\\', '/'));
        return string.IsNullOrEmpty(folder) ? path : folder;
    }
}
