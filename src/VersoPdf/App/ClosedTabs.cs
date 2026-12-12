namespace VersoPdf.App;

// F20: the tabs closed during this run, most recent first, for Ctrl+Shift+T. Never written to disk.
public sealed class ClosedTabs
{
    public const int Max = 20;
    readonly List<string> _paths = [];

    // Most recent first.
    public IReadOnlyList<string> Items => _paths;

    public int Count => _paths.Count;

    // A path already in the stack moves to the top; the oldest leaves beyond Max.
    public void Push(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        _paths.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        _paths.Insert(0, path);
        if (_paths.Count > Max) _paths.RemoveRange(Max, _paths.Count - Max);
    }

    // The most recent one, removed; null when empty.
    public string? Pop()
    {
        if (_paths.Count == 0) return null;
        var path = _paths[0];
        _paths.RemoveAt(0);
        return path;
    }
}
