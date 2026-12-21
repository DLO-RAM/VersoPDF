using System.Globalization;

namespace VersoPdf.Documents;

// F25: the files to combine, in the order of the result. The same file may be there twice.
public sealed class CombineList
{
    public const int MaxFiles = 100;
    readonly List<string> _items = [];

    public IReadOnlyList<string> Items => _items;
    public bool CanCombine => _items.Count >= 2;

    // Files chosen together have no order of their own (Windows gives the one clicked last first): by name, "2" before "10".
    public void Add(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        var sorted = paths.OrderBy(p => Path.GetFileName(p), Comparer<string>.Create((a, b) => compare.Compare(a, b, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering)));
        _items.AddRange(sorted.Take(MaxFiles - _items.Count));
    }

    public void Remove(int index)
    {
        if (index >= 0 && index < _items.Count) _items.RemoveAt(index);
    }

    // One place up (-1) or down (1); the new position of the file.
    public int Move(int index, int by)
    {
        var to = index + by;
        if (index < 0 || index >= _items.Count || to < 0 || to >= _items.Count) return index;
        (_items[index], _items[to]) = (_items[to], _items[index]);
        return to;
    }
}
