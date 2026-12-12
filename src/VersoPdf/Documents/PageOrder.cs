using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace VersoPdf.Documents;

// F21: the page order the page sends (source page numbers, 1-based, copies allowed) and the qpdf arguments
// built from it. Pure. Arguments name only the files of the private folder (PageWriter), never a user path.
public static class PageOrder
{
    public const string Input = "in.pdf";
    public const string Other = "other.pdf";
    public const string Output = "out.pdf";

    // count little-endian 32-bit integers; a buffer that does not hold exactly that many throws (ArgumentException).
    public static int[] Read(ReadOnlySpan<byte> buffer, int count)
    {
        if (count < 1 || count > Bridge.BridgeValidator.MaxPages || buffer.Length != count * 4)
            throw new ArgumentException("the buffer does not hold count entries", nameof(buffer));
        var pages = new int[count];
        for (var i = 0; i < count; i++) pages[i] = BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(i * 4, 4));
        return pages;
    }

    // 1..MaxPages entries, each a page of the source document.
    public static bool Validate(int[]? pages, int sourcePages) =>
        pages is { Length: >= 1 and <= Bridge.BridgeValidator.MaxPages } && pages.All(p => p >= 1 && p <= sourcePages);

    // qpdf page ranges: runs of step +1 or -1 grouped ("5,1-2,4,4", "9-7").
    public static string Ranges(IReadOnlyList<int> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var sb = new StringBuilder();
        var i = 0;
        while (i < pages.Count)
        {
            var start = pages[i];
            var end = i;
            if (end + 1 < pages.Count && Math.Abs(pages[end + 1] - start) == 1)
            {
                var step = pages[end + 1] - start;
                while (end + 1 < pages.Count && pages[end + 1] - pages[end] == step) end++;
            }
            if (sb.Length > 0) sb.Append(',');
            sb.Append(start.ToString(CultureInfo.InvariantCulture));
            if (end > i) sb.Append('-').Append(pages[end].ToString(CultureInfo.InvariantCulture));
            i = end + 1;
        }
        return sb.ToString();
    }

    public static IReadOnlyList<string> ReorderArgs(IReadOnlyList<int> pages) => [Input, "--pages", ".", Ranges(pages), "--", Output];

    // The kept pages of the document only, its catalog kept (never --empty: hidden layers would show, F21).
    public static IReadOnlyList<string> ExtractArgs(IReadOnlyList<int> pages) => ReorderArgs(pages);

    // pages[0..after], then every page of otherFile, then pages[after..]; empty segments are left out.
    public static IReadOnlyList<string> InsertArgs(IReadOnlyList<int> pages, int after, string otherFile)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(otherFile);
        if (after < 0 || after > pages.Count) throw new ArgumentOutOfRangeException(nameof(after));
        var args = new List<string> { Input, "--pages" };
        if (after > 0)
        {
            args.Add(".");
            args.Add(Ranges(pages.Take(after).ToList()));
        }
        args.Add(otherFile);
        args.Add("1-z");
        if (after < pages.Count)
        {
            args.Add(".");
            args.Add(Ranges(pages.Skip(after).ToList()));
        }
        args.Add("--");
        args.Add(Output);
        return args;
    }
}
