namespace VersoPdf.Bridge;

// F12 and S1: paths reach the host only as CoreWebView2File objects attached to a filesDropped message.
// attached: one entry per attached object, its path, or null for anything that is not a file.
public static class DroppedFiles
{
    // Same bound as a single-instance frame (F1).
    public const int MaxFiles = 100;

    // The paths in their order, or null: the whole message is refused. Only paths on a drive letter: a UNC path (WebDAV
    // "\\host@SSL\" included) or a device path refuses the drop before the host touches any file (network files: native drop).
    public static IReadOnlyList<string>? Paths(IReadOnlyList<string?> attached)
    {
        ArgumentNullException.ThrowIfNull(attached);
        if (attached.Count is 0 or > MaxFiles) return null;
        var paths = new List<string>(attached.Count);
        foreach (var path in attached)
        {
            if (string.IsNullOrEmpty(path) || !IsOnDriveLetter(path)) return null;
            paths.Add(path);
        }
        return paths;
    }

    // How many attached files are not on a drive letter: the user is told why the drop was refused.
    public static int NetworkPaths(IReadOnlyList<string?> attached)
    {
        ArgumentNullException.ThrowIfNull(attached);
        return attached.Count(p => !string.IsNullOrEmpty(p) && !IsOnDriveLetter(p));
    }

    // Attached objects go with filesDropped only, and filesDropped never goes without them.
    public static bool Accepts(BridgeMessage message, IReadOnlyList<string?> attached)
    {
        ArgumentNullException.ThrowIfNull(attached);
        return message is FilesDroppedMessage ? Paths(attached) is not null : attached.Count == 0;
    }

    // "C:\..." only.
    static bool IsOnDriveLetter(string path) => path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/';
}
