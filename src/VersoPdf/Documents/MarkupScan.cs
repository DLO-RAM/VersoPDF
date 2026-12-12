using System.Diagnostics;
using VersoPdf.Flatten;

namespace VersoPdf.Documents;

// CheckFailed: the output could not be read within its bounds (never means "no annotation"). Count: markup annotations found;
// Subtypes: their distinct subtypes (for the log).
public sealed record MarkupScanResult(bool CheckFailed, int Count)
{
    public static MarkupScanResult Failed { get; } = new(true, 0);

    public IReadOnlyList<string> Subtypes { get; init; } = [];
}

// F21: markup annotations, the ones that keep pages from being reorganised. The page checks its own document
// with pdf.js (the same list, config.markupSubtypes); the host checks a file to insert with qpdf, read like the flatten checks.
public static class MarkupScan
{
    // ISO 32000-2, table of annotation types, "Markup" column. Links, form fields, popups, media and unknown subtypes do not count.
    public static IReadOnlyList<string> MarkupSubtypes { get; } =
    [
        "Text", "FreeText", "Line", "Square", "Circle", "Polygon", "PolyLine", "Highlight", "Underline", "Squiggly", "StrikeOut",
        "Caret", "Ink", "Stamp", "FileAttachment", "Sound", "Redact", "Projection",
    ];

    static readonly HashSet<string> s_markup = new(MarkupSubtypes, StringComparer.Ordinal);
    static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(10);

    public static bool IsMarkup(string subtype) => s_markup.Contains(subtype);

    // qpdf --json=2 output; too large, malformed or too slow = CheckFailed (never "no annotation").
    public static MarkupScanResult Analyze(Stream json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var clock = Stopwatch.StartNew();
        try
        {
            using var parsed = QpdfJson.Read(json);
            if (parsed is null) return MarkupScanResult.Failed;
            var count = 0;
            var subtypes = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var (_, annotation) in parsed.Annotations())
            {
                if (clock.Elapsed > MaxTime) return MarkupScanResult.Failed;
                var subtype = parsed.Subtype(annotation);
                if (!IsMarkup(subtype)) continue;
                count++;
                subtypes.Add(subtype);
            }
            return new MarkupScanResult(false, count) { Subtypes = [.. subtypes] };
        }
        catch (Exception e) when (QpdfJson.IsMalformed(e))
        {
            return MarkupScanResult.Failed;
        }
    }

    // The PDF at pdf, in the private folder dir (FlattenService's bounds: 16 MiB of output).
    public static async Task<MarkupScanResult> ScanAsync(QpdfRunner qpdf, string pdf, string dir, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(qpdf);
        var r = await qpdf.RunAsync(["--json=2", "--json-key=pages", "--json-key=qpdf", "--json-stream-data=none", pdf],
            dir, cancellation, FlattenVerifier.MaxJsonBytes + 1).ConfigureAwait(false);
        if (r.Outcome is not (QpdfOutcome.Success or QpdfOutcome.SuccessWithWarnings) || r.Truncated) return MarkupScanResult.Failed;
        return await Task.Run(() => Analyze(new MemoryStream(r.StdoutBytes, writable: false)), cancellation).ConfigureAwait(false);
    }
}
