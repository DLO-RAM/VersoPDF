using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using VersoPdf.Localization;

namespace VersoPdf.Flatten;

// Excerpt and BadChars: free texts only (already sanitized). Subtype: a name from the closed list, or "other".
public sealed record UnflattenableAnnotation(int Page, string Subtype, string? Excerpt, string? BadChars);

// Possible = false: the check could not be made (hostile, oversized or too slow qpdf output). More: the list stopped at MaxItems.
public sealed record VerifierResult(bool Possible, IReadOnlyList<UnflattenableAnnotation> Items)
{
    public bool NeedAppearances { get; init; }
    public bool More { get; init; }
    // Annotations with a comment (text and a popup) that become part of the page: the comment does not.
    public int Comments { get; init; }
}

// Annotations qpdf --flatten-annotations leaves in place (no /AP /N), read from qpdf --json=2 output, untrusted (F6).
public static class FlattenVerifier
{
    public const int MaxJsonBytes = 16 << 20, MaxItems = 1000, MaxListed = 20;
    static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(10);
    static readonly HashSet<string> s_known = ["FreeText", "Square", "Circle", "Line", "Polygon", "PolyLine", "Ink", "Stamp", "Highlight",
        "Underline", "StrikeOut", "Squiggly", "Caret", "FileAttachment", "Sound", "Text"];
    // Windows-1252 0x80-0x9F (the rest of the code page is Latin-1).
    const string Cp1252Extra = "€‚ƒ„…†‡ˆ‰Š‹ŒŽ‘’“”•–—˜™š›œžŸ";
    static readonly VerifierResult s_impossible = new(false, []);

    public static string NonWinAnsiChars(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return string.Concat(text.EnumerateRunes().Where(r => r.Value is >= 0x80 and <= 0x9F || r.Value > 0xFF && !(r.IsBmp && Cp1252Extra.Contains((char)r.Value)))
            .Distinct().Select(r => r.ToString()));
    }

    // remaining: post-check after flattening, every annotation still there (links, popups and form fields aside), appearance or not.
    // Bounded in size (16 MiB), depth (64), items (1000) and time (10 s): never minutes on hostile output.
    public static VerifierResult Analyze(Stream json, bool remaining = false)
    {
        ArgumentNullException.ThrowIfNull(json);
        var clock = Stopwatch.StartNew();
        try
        {
            using var parsed = QpdfJson.Read(json);
            if (parsed is null) return s_impossible;
            var root = parsed.Root;
            var need = root.TryGetProperty("acroform", out var form) && form.TryGetProperty("needappearances", out var na) && na.ValueKind == JsonValueKind.True;
            var items = new List<UnflattenableAnnotation>();
            var comments = 0;
            foreach (var (number, annot) in parsed.Annotations())
            {
                if (clock.Elapsed > MaxTime) return s_impossible;
                var subtype = parsed.Subtype(annot);
                if (subtype is "Link" or "Popup" or "Widget") continue; // form fields: the NeedAppearances notice
                if (!remaining && annot.TryGetProperty("/AP", out var ap) && parsed.Resolve(ap) is { ValueKind: JsonValueKind.Object } apd && apd.TryGetProperty("/N", out _))
                {
                    if (subtype != "FreeText" && annot.TryGetProperty("/Popup", out _) && annot.TryGetProperty("/Contents", out var said) && PdfString(parsed.Resolve(said).GetString() ?? "").Length > 0) comments++;
                    continue;
                }
                if (items.Count == MaxItems) return new VerifierResult(true, items) { NeedAppearances = need, More = true, Comments = comments };
                var shown = s_known.Contains(subtype) ? subtype : "other";
                var contents = shown == "FreeText" && annot.TryGetProperty("/Contents", out var c) ? PdfString(parsed.Resolve(c).GetString() ?? "") : null;
                items.Add(contents is null ? new(number, shown, null, null) : new(number, shown, DisplayText.Sanitize(contents), NonWinAnsiChars(contents)));
            }
            return new VerifierResult(true, items) { NeedAppearances = need, Comments = comments };
        }
        catch (Exception e) when (QpdfJson.IsMalformed(e))
        {
            return s_impossible;
        }
    }

    // qpdf JSON v2 strings: "u:<utf-8>" or "b:<hex>" (UTF-16BE with BOM, else PDFDocEncoding, read as Latin-1).
    static string PdfString(string s)
    {
        if (s.StartsWith("u:", StringComparison.Ordinal)) return s[2..];
        if (!s.StartsWith("b:", StringComparison.Ordinal)) return s;
        var bytes = Convert.FromHexString(s.AsSpan(2));
        return bytes is [0xFE, 0xFF, ..] ? Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2) : Encoding.Latin1.GetString(bytes);
    }

    // Box text: host resources around bounded, single-line excerpts isolated by FSI...PDI; at most 20 items.
    public static string FormatNotice(IReadOnlyList<UnflattenableAnnotation> items, bool more = false)
    {
        ArgumentNullException.ThrowIfNull(items);
        static string Isolated(string s) => "⁨" + DisplayText.Sanitize(s) + "⁩";
        var sb = new StringBuilder(Strings.FlattenNoticeIntro);
        foreach (var a in items.Take(MaxListed))
        {
            sb.Append("\n— ").Append(a.Excerpt is { } x
                ? Strings.Format(Strings.FlattenNoticeText, a.Page, Isolated(x)) + (a.BadChars is { Length: > 0 } b ? Strings.Format(Strings.FlattenNoticeChars, Isolated(b)) : "")
                : Strings.Format(Strings.FlattenNoticeOther, a.Page, a.Subtype == "other" ? Strings.FlattenSubtypeOther : a.Subtype));
        }
        if (items.Count > MaxListed || more) sb.Append('\n').Append(Strings.Format(more ? Strings.FlattenNoticeMoreThan : Strings.FlattenNoticeMore, items.Count - MaxListed));
        return sb.ToString();
    }
}

// qpdf --json=2 output (untrusted), read with the bounds of the flatten checks: 16 MiB, depth 64. Shared by FlattenVerifier and
// MarkupScan (F6, F21). Resolve follows "n 0 R" references through the objects read once.
public sealed class QpdfJson : IDisposable
{
    readonly JsonDocument _doc;
    readonly Dictionary<string, JsonElement> _objects = new(StringComparer.Ordinal); // "10 0 R" -> value: one pass, then O(1) lookups

    QpdfJson(JsonDocument doc)
    {
        _doc = doc;
        foreach (var o in Root.GetProperty("qpdf")[1].EnumerateObject())
        {
            if (o.Name.StartsWith("obj:", StringComparison.Ordinal) && o.Value.ValueKind == JsonValueKind.Object && o.Value.TryGetProperty("value", out var v))
                _objects[o.Name[4..]] = v;
        }
    }

    public JsonElement Root => _doc.RootElement;

    // Every indirect object that is not a stream, by its reference ("10 0 R").
    public IEnumerable<KeyValuePair<string, JsonElement>> Objects => _objects;

    // Null when the output is larger than FlattenVerifier.MaxJsonBytes; malformed content throws (IsMalformed).
    public static QpdfJson? Read(Stream json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int n;
        while ((n = json.Read(chunk)) > 0)
        {
            if (buffer.Length + n > FlattenVerifier.MaxJsonBytes) return null;
            buffer.Write(chunk, 0, n);
        }
        // The array outlives the stream (disposing a MemoryStream keeps its buffer): no copy.
        var doc = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), new JsonDocumentOptions { MaxDepth = 64 });
        try
        {
            return new QpdfJson(doc);
        }
        catch
        {
            doc.Dispose();
            throw;
        }
    }

    // The exceptions unexpected JSON shapes raise: the check is then impossible, never "nothing found".
    public static bool IsMalformed(Exception e) =>
        e is JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException or FormatException or ArgumentException;

    public JsonElement Resolve(JsonElement e) => e.ValueKind == JsonValueKind.String && e.GetString() is { } r && _objects.TryGetValue(r, out var v) ? v : e;

    // Every annotation dictionary of every page, with its 1-based page number.
    public IEnumerable<(int Page, JsonElement Annotation)> Annotations()
    {
        foreach (var page in Root.GetProperty("pages").EnumerateArray())
        {
            var number = page.GetProperty("pageposfrom1").GetInt32();
            if (!Resolve(page.GetProperty("object")).TryGetProperty("/Annots", out var annots) || Resolve(annots) is not { ValueKind: JsonValueKind.Array } list) continue;
            foreach (var a in list.EnumerateArray())
            {
                if (Resolve(a) is { ValueKind: JsonValueKind.Object } annot) yield return (number, annot);
            }
        }
    }

    // "/FreeText" -> "FreeText", direct or through an indirect object ("11 0 R"); "" when absent or not a name; a value that is
    // not a string throws (IsMalformed).
    public string Subtype(JsonElement annotation) =>
        annotation.TryGetProperty("/Subtype", out var st) && Resolve(st).GetString() is ['/', .. var name] ? name : "";

    public void Dispose() => _doc.Dispose();
}

// Untrusted text for a dialog: no controls, no format, direction or line/paragraph separator characters, no lone surrogates,
// no straight quotes (the box quotes it), at most 4 combining marks in a row, at most 60 text elements (maxElements: a path).
public static class DisplayText
{
    public const int MaxElements = 60, MaxUtf16 = 240, MaxMarks = 4;
    // Paths shown to the user (recent files): long enough for any ordinary path.
    public const int MaxPathElements = 400;

    public static string Sanitize(string text, int maxElements = MaxElements)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sb = new StringBuilder();
        var marks = 0;
        var cut = false;
        foreach (var rune in text.EnumerateRunes()) // a lone surrogate comes out as U+FFFD
        {
            if (sb.Length + rune.Utf16SequenceLength > maxElements * (MaxUtf16 / MaxElements))
            {
                cut = true;
                break;
            }
            var category = Rune.GetUnicodeCategory(rune);
            var mark = category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark;
            marks = mark ? marks + 1 : 0;
            if (category is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator || marks > MaxMarks) continue;
            if (category == UnicodeCategory.Control)
                sb.Append(' ');
            else if (rune.Value == '"')
                sb.Append('″');
            else
                sb.Append(rune.ToString());
        }
        var clean = sb.ToString();
        var info = new StringInfo(clean);
        return info.LengthInTextElements > maxElements ? info.SubstringByTextElements(0, maxElements) + "…" : cut ? clean + "…" : clean;
    }
}
