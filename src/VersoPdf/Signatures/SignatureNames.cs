namespace VersoPdf.Signatures;

// The verdict on a name typed for a signature (F19).
public enum SignatureNameCheck
{
    Ok,
    Unchanged,
    Empty,
    Edges,
    Char,
    Reserved,
    TooLong,
    Taken,
}

// F19: a new name typed for a signature, without extension; the file keeps its extension.
public static class SignatureNames
{
    public const int MaxLength = 100;
    public const int MaxPathLength = 259;
    static readonly string[] s_reserved =
    [
        "CON", "PRN", "AUX", "NUL", "COM0", "LPT0",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³",
    ];
    const string Forbidden = "<>:\"/\\|?*";

    // currentFile: the signature's file name ("a.png"); existingFiles: the file names of every signature (current one included);
    // directory: the signatures folder, for the full path length (null: not checked).
    public static SignatureNameCheck Validate(string newName, string currentFile, IEnumerable<string> existingFiles, string? directory = null)
    {
        ArgumentNullException.ThrowIfNull(newName);
        ArgumentNullException.ThrowIfNull(currentFile);
        ArgumentNullException.ThrowIfNull(existingFiles);
        if (newName == Path.GetFileNameWithoutExtension(currentFile)) return SignatureNameCheck.Unchanged;
        if (newName.Length == 0) return SignatureNameCheck.Empty;
        // Windows drops a trailing space or period: the real name would be another one.
        if (newName[0] is ' ' or '.' || newName[^1] is ' ' or '.') return SignatureNameCheck.Edges;
        if (InvalidChar(newName) is not null) return SignatureNameCheck.Char;
        if (s_reserved.Contains(newName.Split('.')[0], StringComparer.OrdinalIgnoreCase)) return SignatureNameCheck.Reserved;
        if (newName.Length > MaxLength) return SignatureNameCheck.TooLong;
        if (directory is not null && Path.Combine(directory, FileName(newName, currentFile)).Length > MaxPathLength) return SignatureNameCheck.TooLong;
        foreach (var other in existingFiles)
        {
            if (string.Equals(other, currentFile, StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(Path.GetFileNameWithoutExtension(other), newName, StringComparison.OrdinalIgnoreCase)) return SignatureNameCheck.Taken;
        }
        return SignatureNameCheck.Ok;
    }

    // F32: the name of a new signature, saved as a PNG: the rules of a rename, except that a name already taken is allowed (the store
    // then adds " (2)").
    public static SignatureNameCheck ValidateNew(string name, string? directory = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Length == 0 ? SignatureNameCheck.Empty : Validate(name, ".png", [], directory);
    }

    // The first character Windows refuses in a file name (< > : " / \ | ? * or a control character), or null.
    public static char? InvalidChar(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (var c in name)
        {
            if (c < 0x20 || Forbidden.Contains(c, StringComparison.Ordinal)) return c;
        }
        return null;
    }

    // The new file name: the typed name and the current file's extension.
    public static string FileName(string newName, string currentFile) => newName + Path.GetExtension(currentFile);
}
