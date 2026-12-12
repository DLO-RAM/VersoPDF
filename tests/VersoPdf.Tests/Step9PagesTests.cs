using System.Text;
using System.Text.RegularExpressions;
using VersoPdf.Documents;
using VersoPdf.Theme;
using Xunit;

namespace VersoPdf.Tests;

// F21 host logic (U-F21-02..07, U-PJ-10). API contract (assumed names marked):
//   namespace VersoPdf.Documents
//     static class PageOrder : int[] Read(ReadOnlySpan<byte> buffer, int count)  little-endian Int32 entries; throws when buffer.Length != 4 * count
//                              ; bool Validate(int[] pages, int sourcePages)                                                    (bool assumed)
//                              ; string Ranges(int[] pages) ; IReadOnlyList<string> ReorderArgs(int[] pages)
//                              ; IReadOnlyList<string> ExtractArgs(int[] pages) ; IReadOnlyList<string> InsertArgs(int[] pages, int after, string otherFile)
//       The *Args lists are the whole qpdf argument list, input "in.pdf", output "out.pdf", relative names only: in.pdf --pages . <ranges> -- out.pdf
//     static class MarkupScan : IReadOnlyCollection<string> MarkupSubtypes ; MarkupScanResult Analyze(Stream qpdfJson)         (assumed)
//     sealed record MarkupScanResult(bool CheckFailed, int Count)                                                            (assumed)
//   DocumentCleaner.Accept(exitCode, output, npagesText, expectedPages) already takes the expected page count (F21).
public class PageOrderTests
{
    static byte[] Le(params int[] values)
    {
        var bytes = new byte[values.Length * 4];
        for (var i = 0; i < values.Length; i++) BitConverter.TryWriteBytes(bytes.AsSpan(i * 4), values[i]);
        return bytes;
    }

    [Trait("Req", "F21")]
    [Fact] // U-F21-02
    public void U_F21_02_entries_are_read_little_endian()
    {
        Assert.Equal([5, 1, 258], PageOrder.Read(new byte[] { 5, 0, 0, 0, 1, 0, 0, 0, 2, 1, 0, 0 }, 3));
        Assert.Equal([3, 3, 1], PageOrder.Read(Le(3, 3, 1), 3));
    }

    [Trait("Req", "F21")]
    [Theory] // U-F21-02: the buffer size must match the announced count
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(0)]
    public void U_F21_02_a_count_that_does_not_match_the_buffer_is_refused(int count) =>
        Assert.ThrowsAny<Exception>(() => PageOrder.Read(Le(1, 2, 3), count));

    [Trait("Req", "F21")]
    [Fact] // U-F21-02
    public void U_F21_02_entries_must_be_pages_of_the_source_and_duplicates_are_allowed()
    {
        Assert.True(PageOrder.Validate([5, 1, 2, 4, 4], 5));                    // copied pages
        Assert.True(PageOrder.Validate([2, 2, 2], 3));
        Assert.True(PageOrder.Validate([1], 1));
        Assert.False(PageOrder.Validate([0], 5));
        Assert.False(PageOrder.Validate([1, -1], 5));
        Assert.False(PageOrder.Validate([1, 6], 5));
        Assert.False(PageOrder.Validate([int.MinValue], 5));
        Assert.False(PageOrder.Validate([], 5));                               // at least one page
    }

    [Trait("Req", "F21")]
    [Fact] // U-F21-02: 1 <= count <= MaxPages
    public void U_F21_02_the_list_is_bounded_by_MaxPages()
    {
        var max = VersoPdf.Bridge.BridgeValidator.MaxPages;
        Assert.True(PageOrder.Validate([.. Enumerable.Repeat(1, max)], 1));
        Assert.False(PageOrder.Validate([.. Enumerable.Repeat(1, max + 1)], 1));
    }

    [Trait("Req", "F21")]
    [Theory] // U-F21-03: runs of step 1, up or down, grouped; qpdf page-range syntax
    [InlineData(new[] { 5, 1, 2, 4, 4 }, "5,1-2,4,4")]
    [InlineData(new[] { 9, 8, 7 }, "9-7")]
    [InlineData(new[] { 2 }, "2")]
    [InlineData(new[] { 1, 2, 3, 5 }, "1-3,5")]
    [InlineData(new[] { 3, 1, 2 }, "3,1-2")]
    [InlineData(new[] { 2, 1 }, "2-1")]
    [InlineData(new[] { 1, 3, 5 }, "1,3,5")]
    [InlineData(new[] { 4, 4, 4 }, "4,4,4")]
    public void U_F21_03_Ranges(int[] pages, string expected) => Assert.Equal(expected, PageOrder.Ranges(pages));

    [Trait("Req", "F21")]
    [Fact] // U-F21-03
    public void U_F21_03_a_list_of_500_pages_in_order_is_one_range()
    {
        Assert.Equal("1-500", PageOrder.Ranges([.. Enumerable.Range(1, 500)]));
        Assert.Equal("500-1", PageOrder.Ranges([.. Enumerable.Range(1, 500).Reverse()]));
    }

    [Trait("Req", "F21")]
    [Fact] // U-F21-03
    public void U_F21_03_InsertArgs_splits_the_list_after_the_given_position()
    {
        Assert.Equal(["in.pdf", "--pages", ".", "1-2", "other.pdf", "1-z", ".", "3", "--", "out.pdf"], PageOrder.InsertArgs([1, 2, 3], 2, "other.pdf"));
    }

    [Trait("Req", "F21")]
    [Fact] // U-F21-03: no segment for an empty tail
    public void U_F21_03_InsertArgs_at_the_end_has_no_final_segment()
    {
        Assert.Equal(["in.pdf", "--pages", ".", "1-3", "other.pdf", "1-z", "--", "out.pdf"], PageOrder.InsertArgs([1, 2, 3], 3, "other.pdf"));
    }

    [Trait("Req", "F21")]
    [Fact] // U-F21-03
    public void U_F21_03_ReorderArgs_and_ExtractArgs_use_relative_names_only_and_keep_the_primary_input()
    {
        Assert.Equal(["in.pdf", "--pages", ".", "5,1-2,4,4", "--", "out.pdf"], PageOrder.ReorderArgs([5, 1, 2, 4, 4]));
        Assert.Equal(["in.pdf", "--pages", ".", "5,1", "--", "out.pdf"], PageOrder.ExtractArgs([5, 1]));
        foreach (var args in new[] { PageOrder.ReorderArgs([2, 1]), PageOrder.ExtractArgs([1, 1]), PageOrder.InsertArgs([1, 2], 1, "other.pdf") })
        {
            Assert.DoesNotContain("--empty", args);                              // --empty loses /OCProperties (F21)
            Assert.All(args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)), a => Assert.False(Path.IsPathRooted(a) || a.Contains('\\') || a.Contains('/'), a));
        }
    }
}

public class DocumentCleanerAcceptStep9Tests
{
    static readonly byte[] Whole = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<< >>\nendobj\ntrailer\n<< >>\nstartxref\n9\n%%EOF\n");

    [Trait("Req", "F21")]
    [Fact] // U-F21-04: the expected page count is a parameter
    public void U_F21_04_Accept_compares_the_page_count_with_the_expected_one()
    {
        Assert.True(DocumentCleaner.Accept(0, Whole, "5\n", 5));
        Assert.False(DocumentCleaner.Accept(0, Whole, "5\n", 4));
        Assert.False(DocumentCleaner.Accept(0, Whole, "abc", 5));
        Assert.False(DocumentCleaner.Accept(0, Whole, null, 5));
    }

    [Trait("Req", "F21")]
    [Fact] // U-F21-04: exit code 3 (qpdf repaired something), no output, and an incomplete file are never accepted
    public void U_F21_04_Accept_refuses_a_repaired_missing_or_incomplete_output()
    {
        Assert.False(DocumentCleaner.Accept(3, Whole, "5", 5));
        Assert.False(DocumentCleaner.Accept(2, Whole, "5", 5));
        Assert.False(DocumentCleaner.Accept(0, null, "5", 5));
        Assert.False(DocumentCleaner.Accept(0, Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj"), "5", 5));
    }
}

public class PagesThemeTests
{
    // selector text -> declarations of every flat rule that mentions the variable
    static string ValueOf(string name, string selectorPart)
    {
        var matches = ThemeCssTests.Rules(ThemeCss.Build())
            .Where(r => r.Selector.Contains(selectorPart, StringComparison.Ordinal))
            .SelectMany(r => Regex.Matches(r.Body, Regex.Escape(name) + @"\s*:\s*([^;}]+)").Select(m => m.Groups[1].Value.Trim().ToLowerInvariant()))
            .ToList();
        return Assert.Single(matches);
    }

    static string Hex(System.Drawing.Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";

    [Trait("Req", "F18")]
    [Fact] // U-F21-05 (completes U-F18-02): the page panel's cyan fills and white text are recoloured on #viewsManager
    public void U_F21_05_the_four_page_panel_variables_are_redefined_on_viewsManager_with_the_planned_tokens()
    {
        Assert.Equal(Hex(Graphite.MenuSurface), ValueOf("--status-undo-bg", "#viewsManager"));
        Assert.Equal(Hex(Graphite.MenuSurface), ValueOf("--status-waiting-bg", "#viewsManager"));
        Assert.Equal(Hex(Graphite.Hover), ValueOf("--image-dragging-placeholder-bg", "#viewsManager"));
        Assert.Equal(Hex(Graphite.Text), ValueOf("--views-text-color", "#viewsManager"));
    }

    [Trait("Req", "F18")]
    [Fact] // U-F21-05: the red "warning" background of pdf.js stays as it is
    public void U_F21_05_the_warning_background_is_not_redefined() =>
        Assert.DoesNotContain("--status-warning-bg", ThemeCss.Build(), StringComparison.Ordinal);

    [Trait("Req", "S2")]
    [Fact] // the sheet still loads nothing and stays balanced with the four new declarations
    public void U_F21_05_the_sheet_is_still_balanced_and_loads_nothing()
    {
        var css = ThemeCss.Build();
        Assert.Equal(css.Count(c => c == '{'), css.Count(c => c == '}'));
        foreach (var forbidden in new[] { "url(", "@import", "expression", "\\" }) Assert.DoesNotContain(forbidden, css, StringComparison.OrdinalIgnoreCase);
    }
}

public class MarkupSubtypesTests
{
    static readonly string[] Expected =
    [
        "Text", "FreeText", "Line", "Square", "Circle", "Polygon", "PolyLine", "Highlight", "Underline", "Squiggly", "StrikeOut", "Caret", "Ink",
        "Stamp", "FileAttachment", "Sound", "Redact", "Projection",
    ];

    [Trait("Req", "F21")]
    [Fact] // U-F21-06: the closed list of ISO 32000-2 markup subtypes
    public void U_F21_06_MarkupSubtypes_is_exactly_the_18_markup_subtypes()
    {
        Assert.Equal(18, MarkupScan.MarkupSubtypes.Count);
        Assert.Equal(Expected.Order(StringComparer.Ordinal), MarkupScan.MarkupSubtypes.Order(StringComparer.Ordinal));
    }

    [Trait("Req", "F21")]
    [Theory] // U-F21-06: links, fields, popups and media do not count
    [InlineData("Link")]
    [InlineData("Widget")]
    [InlineData("Popup")]
    [InlineData("Screen")]
    [InlineData("Movie")]
    [InlineData("PrinterMark")]
    [InlineData("TrapNet")]
    [InlineData("Watermark")]
    [InlineData("3D")]
    [InlineData("RichMedia")]
    [InlineData("")]
    [InlineData("Foo")]
    [InlineData("text")]                                                          // names are case-sensitive
    public void U_F21_06_other_subtypes_are_not_markup(string subtype) => Assert.DoesNotContain(subtype, MarkupScan.MarkupSubtypes);

    [Trait("Req", "F21")]
    [Fact] // U-F21-06: one source for the host list and the page's configuration (config.markupSubtypes)
    public void U_F21_06_the_page_configuration_is_built_from_MarkupScan_MarkupSubtypes()
    {
        var host = string.Join("\n", Directory.GetFiles(RepoPaths.Combine("src", "VersoPdf", "App"), "*.cs").Select(File.ReadAllText));
        Assert.Contains("markupSubtypes", host, StringComparison.Ordinal);
        Assert.Contains("MarkupScan.MarkupSubtypes", host, StringComparison.Ordinal);
        var bridge = File.ReadAllText(RepoPaths.Combine("src", "VersoPdf", "bridge", "bridge.js"));
        Assert.Contains("config.markupSubtypes", bridge, StringComparison.Ordinal);
    }
}

public class MarkupScanTests
{
    // qpdf --json=2 shape, as read by FlattenVerifier: pages[].object, then every object under qpdf[1]["obj:N 0 R"].value
    static string Doc(params (int Obj, string Dict)[] objects)
    {
        var pages = objects.Where(o => o.Dict.Contains("\"/Type\":\"/Page\"", StringComparison.Ordinal))
            .Select((o, i) => $"{{\"object\":\"{o.Obj} 0 R\",\"pageposfrom1\":{i + 1}}}");
        var body = string.Join(",", objects.Select(o => $"\"obj:{o.Obj} 0 R\":{{\"value\":{o.Dict}}}"));
        return $"{{\"version\":2,\"pages\":[{string.Join(",", pages)}],\"qpdf\":[{{\"jsonversion\":2}},{{{body}}}]}}";
    }

    static string Annot(string subtype, string extra = "") => $"{{\"/Type\":\"/Annot\",\"/Subtype\":\"/{subtype}\"{extra}}}";
    static MarkupScanResult Scan(string json) => MarkupScan.Analyze(new MemoryStream(Encoding.UTF8.GetBytes(json)));
    static string Page(params int[] annots) => "{\"/Type\":\"/Page\",\"/Annots\":[" + string.Join(",", annots.Select(a => $"\"{a} 0 R\"")) + "]}";

    [Trait("Req", "F21")]
    [Fact] // U-F21-07
    public void U_F21_07_a_square_counts_once()
    {
        var r = Scan(Doc((3, Page(10)), (10, Annot("Square"))));
        Assert.False(r.CheckFailed);
        Assert.Equal(1, r.Count);
    }

    [Trait("Req", "F21")]
    [Fact] // U-F21-07
    public void U_F21_07_links_widgets_and_popups_do_not_count()
    {
        var r = Scan(Doc((3, Page(10, 11, 12)), (10, Annot("Link")), (11, Annot("Widget")), (12, Annot("Popup"))));
        Assert.False(r.CheckFailed);
        Assert.Equal(0, r.Count);
    }

    [Trait("Req", "F21")]
    [Fact] // U-F21-07: a page without annotations, and a document with none
    public void U_F21_07_pages_without_annotations_give_zero()
    {
        Assert.Equal(0, Scan(Doc((3, "{\"/Type\":\"/Page\"}"))).Count);
        Assert.Equal(0, Scan(Doc((3, "{\"/Type\":\"/Page\"}"), (4, "{\"/Type\":\"/Page\"}"))).Count);
    }

    [Trait("Req", "F21")]
    [Fact] // U-F21-07: counts across pages, hidden and appearance-less ones included (the scan is about the document, not the drawing)
    public void U_F21_07_every_markup_annotation_of_every_page_counts_whatever_its_flags_or_appearance()
    {
        var r = Scan(Doc(
            (3, Page(10, 11, 12)), (4, Page(13, 14)),
            (10, Annot("Text")), (11, Annot("Popup")), (12, Annot("FreeText", ",\"/AP\":{\"/N\":\"20 0 R\"}")),
            (13, Annot("Highlight", ",\"/F\":2")), (14, Annot("Link"))));
        Assert.False(r.CheckFailed);
        Assert.Equal(3, r.Count);
    }

    [Trait("Req", "F21")]
    [Theory] // U-F21-07: each of the 18 closed-list subtypes counts
    [InlineData("Text")]
    [InlineData("FreeText")]
    [InlineData("Line")]
    [InlineData("Square")]
    [InlineData("Circle")]
    [InlineData("Polygon")]
    [InlineData("PolyLine")]
    [InlineData("Highlight")]
    [InlineData("Underline")]
    [InlineData("Squiggly")]
    [InlineData("StrikeOut")]
    [InlineData("Caret")]
    [InlineData("Ink")]
    [InlineData("Stamp")]
    [InlineData("FileAttachment")]
    [InlineData("Sound")]
    [InlineData("Redact")]
    [InlineData("Projection")]
    public void U_F21_07_each_markup_subtype_counts(string subtype) =>
        Assert.Equal(1, Scan(Doc((3, Page(10)), (10, Annot(subtype)))).Count);

    [Trait("Req", "F21")]
    [Theory] // U-F21-07: unknown subtypes and other element kinds do not count
    [InlineData("Screen")]
    [InlineData("Movie")]
    [InlineData("3D")]
    [InlineData("RichMedia")]
    [InlineData("Foo")]
    public void U_F21_07_other_subtypes_do_not_count(string subtype) =>
        Assert.Equal(0, Scan(Doc((3, Page(10)), (10, Annot(subtype)))).Count);

    [Trait("Req", "S5")]
    [Fact] // U-F21-07: truncated at the 16 MiB bound: never "no annotation"
    public void U_F21_07_output_beyond_the_bound_is_CheckFailed_never_zero_annotations()
    {
        using var huge = new MemoryStream(new byte[17 << 20]);
        var r = MarkupScan.Analyze(huge);
        Assert.True(r.CheckFailed);
    }

    [Trait("Req", "S5")]
    [Theory] // U-F21-07: invalid JSON, hostile nesting and a wrong shape are CheckFailed
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"pages\":[")]
    [InlineData("[]")]
    [InlineData("{\"version\":2}")]
    [InlineData("{\"version\":2,\"pages\":5,\"qpdf\":[{},{}]}")]
    public void U_F21_07_invalid_json_is_CheckFailed(string json) => Assert.True(Scan(json).CheckFailed);

    [Trait("Req", "S5")]
    [Fact] // U-F21-07: nesting deeper than the verifier's bound
    public void U_F21_07_deeply_nested_json_is_CheckFailed() =>
        Assert.True(Scan(string.Concat(Enumerable.Repeat("[", 1000)) + string.Concat(Enumerable.Repeat("]", 1000))).CheckFailed);
}

// U-PJ-10: the pdf.js internals of F21 (bridge.js internal no. 17-19) still exist in the pinned copy restored by build.ps1.
public class PdfJsPagesCanaryTests
{
    static string Web => RepoPaths.Combine("artifacts", "web", "pdfjs");

    [Trait("Req", "S6")]
    [Fact] // U-PJ-10
    public void U_PJ_10_viewer_mjs_has_the_options_the_events_and_the_identifiers_of_the_page_panel()
    {
        var path = Path.Combine(Web, "web", "viewer.mjs");
        Assert.True(File.Exists(path), "run build.ps1 restore first");
        var script = File.ReadAllText(path);
        foreach (var option in new[] { "enableSplitMerge", "enableMerge", "enableNewBadge" }) Assert.Contains(option, script, StringComparison.Ordinal);
        Assert.Contains("\"pagesedited\"", script, StringComparison.Ordinal);
        foreach (var id in new[]
        {
            "viewsManager", "thumbnailsView", "thumbnailImageContainer", "thumbnailPasteButton", "viewsManagerStatusActionButton",
            "viewsManagerStatusActionCopy", "viewsManagerStatusActionDelete", "viewsManagerStatusActionCut", "viewsManagerStatusActionExport",
            "viewsManagerAddFileButton",
        })
            Assert.Contains(id, script, StringComparison.Ordinal);
        Assert.Contains("page-number", script, StringComparison.Ordinal);
        Assert.Contains("isDragging", script, StringComparison.Ordinal);
    }

    [Trait("Req", "S6")]
    [Fact] // U-PJ-10: n. 17
    public void U_PJ_10_pdf_mjs_has_the_pages_mapper_with_getMapping_and_hasBeenAltered()
    {
        var path = Path.Combine(Web, "build", "pdf.mjs");
        Assert.True(File.Exists(path), "run build.ps1 restore first");
        var script = File.ReadAllText(path);
        Assert.Matches(@"class\s+PagesMapper\b", script);
        Assert.Contains("getMapping(", script, StringComparison.Ordinal);
        Assert.Contains("hasBeenAltered(", script, StringComparison.Ordinal);
    }

    [Trait("Req", "S6")]
    [Fact] // U-PJ-10: n. 16 extended
    public void U_PJ_10_viewer_css_declares_the_four_variables_in_the_viewsManager_block()
    {
        var path = Path.Combine(Web, "web", "viewer.css");
        Assert.True(File.Exists(path), "run build.ps1 restore first");
        var css = File.ReadAllText(path);
        var start = Regex.Match(css, @"(^|\n)#viewsManager\s*\{");
        Assert.True(start.Success, "no #viewsManager rule");
        var block = css[start.Index..][..css[start.Index..].IndexOf("\n}", StringComparison.Ordinal)];
        foreach (var name in new[] { "--status-undo-bg", "--status-waiting-bg", "--image-dragging-placeholder-bg", "--views-text-color" })
            Assert.Matches(Regex.Escape(name) + @"\s*:", block);
    }
}
