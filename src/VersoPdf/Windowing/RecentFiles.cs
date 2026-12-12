using System.Globalization;
using System.Text.Json;
using VersoPdf.Documents;
using VersoPdf.Flatten;

namespace VersoPdf.Windowing;

// F15: the last files opened, most recent first, one entry per path (case-insensitive), at most Max.
public sealed class RecentFiles(IEnumerable<string>? initial = null)
{
    public const int Max = 10;
    const int MaxPathLength = 32_767;

    readonly List<string> _items = [.. (initial ?? []).Take(Max)];

    public IReadOnlyList<string> Items => _items;

    public void Add(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        Remove(path);
        _items.Insert(0, path);
        if (_items.Count > Max) _items.RemoveRange(Max, _items.Count - Max);
    }

    public void Remove(string path) => _items.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));

    public void Clear() => _items.Clear();

    // Entries read from settings.json: full local or UNC paths only, no device path, no control character, no duplicate; the first
    // max (Max for the recent files, Session.MaxFiles for the session).
    public static IReadOnlyList<string> Validate(IEnumerable<JsonElement> entries, int max = Max)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var valid = new List<string>();
        foreach (var e in entries)
        {
            if (valid.Count == max) break;
            if (e.ValueKind != JsonValueKind.String || e.GetString() is not { Length: > 0 and <= MaxPathLength } path) continue;
            if (!Path.IsPathFullyQualified(path) || IsDevicePath(path)) continue;
            if (path.Any(char.IsControl) || valid.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
            valid.Add(path);
        }
        return valid;
    }

    // As given and once normalized ("//./pipe/x" and "/\?\C:\x" become device paths); a path that cannot be normalized is refused.
    static bool IsDevicePath(string path)
    {
        if (DocumentRegistry.IsDeviceNamespace(path)) return true;
        try
        {
            return DocumentRegistry.IsDeviceNamespace(Path.GetFullPath(path));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }
    }

    // "&1 name" ... "&9 name", "1&0 name": Alt+digit mnemonics. The name is shown through DisplayText.Sanitize (no control,
    // format or direction character), and "&" is doubled so it is shown, not a mnemonic.
    public static string MenuText(int zeroBasedIndex, string path)
    {
        var number = (zeroBasedIndex + 1).ToString(CultureInfo.InvariantCulture);
        var mnemonic = number.Length == 1 ? "&" + number : number[..^1] + "&" + number[^1];
        return mnemonic + " " + DisplayText.Sanitize(Path.GetFileName(path)).Replace("&", "&&", StringComparison.Ordinal);
    }
}
