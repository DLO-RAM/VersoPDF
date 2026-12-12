using System.Text;
using VersoPdf.Documents;
using VersoPdf.Facts;
using VersoPdf.Flatten;
using Xunit;
using VersoPdf.Testing;

namespace VersoPdf.IntegrationTests;

// F21 page organisation with the real qpdf (published copy) and mutool (I-F21-01..08). The oracle is PdfFacts:
// the structure and the text of the written file, not what any viewer shows. API contract:
//   namespace VersoPdf.Documents
//     enum PagesStatus { Ok, Failed, Timeout, ... }                                                            (assumed name)
//     sealed record PagesResult(PagesStatus Status, byte[]? Bytes)   Bytes: the written file when Status is Ok, else null or empty
//     PageWriter(QpdfRunner qpdf, string tempRoot)                   (like DocumentCleaner)
//       Task<PagesResult> Reorder(byte[] source, int[] pages, CancellationToken cancellation = default)
//       Task<PagesResult> Extract(byte[] source, int[] pages, CancellationToken cancellation = default)
//       Task<PagesResult> Insert(byte[] source, int[] pages, byte[] other, int after, CancellationToken cancellation = default)
//   The private folder <tempRoot>\<guid> is gone after every call (success or not).
public sealed class PageWriterIntegrationTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "versopdf-int-pages-" + Guid.NewGuid().ToString("N"));
    readonly string _tempRoot;

    public PageWriterIntegrationTests()
    {
        _tempRoot = Path.Combine(_dir, "tmp");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException) { }
    }

    static string FixturePath(string name) => Path.Combine(Repo.Root, "tests", "fixtures", name);
    static byte[] Fixture(string name) => File.ReadAllBytes(FixturePath(name));
    string P(string name) => Path.Combine(_dir, name);

    PageWriter Writer() => new(new QpdfRunner(PdfFacts.QpdfExe, QpdfRunner.DefaultTimeout, QpdfRunner.DefaultMemoryLimit), _tempRoot);

    static (int Code, string Out, string Err) Qpdf(params string[] args) => PdfFacts.Run(PdfFacts.QpdfExe, args);

    static PdfFacts Ok(PagesResult r)
    {
        Assert.Equal(PagesStatus.Ok, r.Status);
        Assert.NotNull(r.Bytes);
        return PdfFacts.Of(r.Bytes!);
    }

    void NoTemporaryFolderLeft() => Assert.Empty(Directory.GetDirectories(_tempRoot));

    // The facts every reordering of pages-plain.pdf to 5,1,2,4,4 must give (I-F21-01 and I-F21-02).
    static void AssertReorderedFidelity(PdfFacts after, PdfFacts original)
    {
        Assert.Equal(5, after.Pages);
        Assert.Equal(["MARKER-P5", "MARKER-P1", "MARKER-P2", "MARKER-P4", "MARKER-P4"],
            after.PageTexts.Select(t => System.Text.RegularExpressions.Regex.Match(t, @"MARKER-P\d").Value).ToArray());
        Assert.False(after.BytesContain("MARKER-P3"));                         // F14: nothing of the deleted page stays in the file
        Assert.Contains(after.Fields, f => f is { Name: "name", Value: "Alice", Page: 3 });
        Assert.Contains(after.Fields, f => f is { Name: "agree", Page: 4 });
        Assert.Contains(after.Fields, f => f is { Name: "agree+1", Page: 5 });  // a copied field is renamed, not shared
        Assert.Equal(["A-3", "i", "ii", "A-2", "A-2"], after.Labels);
        Assert.Equal([0, 0, 90, 0, 0], after.Rotate);
        foreach (var key in new[] { "/OCProperties", "/Metadata", "/Lang", "/ViewerPreferences" }) Assert.Contains(key, after.CatalogKeys);
        Assert.DoesNotContain("SECRET LAYER", after.PageTexts[1]);              // the hidden layer is still hidden
        Assert.Equal(original.Id0, after.Id0);                                  // F11 keeps the last page read
        Assert.Equal(0, after.CheckExitCode);
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-01
    public async Task I_F21_01_reorder_keeps_fields_labels_rotation_layers_metadata_and_links()
    {
        var bytes = Fixture("pages-plain.pdf");
        var result = await Writer().Reorder(bytes, [5, 1, 2, 4, 4], TestContext.Current.CancellationToken);
        var after = Ok(result);
        Assert.False(result.Repaired);                                          // a sound file is not reported as repaired
        AssertReorderedFidelity(after, PdfFacts.Of(FixturePath("pages-plain.pdf")));
        // links follow the pages: the link of source page 5 (to source page 1) is on output page 1 and points at output page 2; the link
        // of source page 1 to source page 5 is on output page 2 and points at output page 1
        Assert.Contains(after.Annotations, a => a is { Page: 1, Subtype: "Link", Dest: 2 });
        Assert.Contains(after.Annotations, a => a is { Page: 2, Subtype: "Link", Dest: 1 });
        NoTemporaryFolderLeft();
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-01: the source is only read
    public async Task I_F21_01_the_source_bytes_are_not_modified()
    {
        var bytes = Fixture("pages-plain.pdf");
        var copy = (byte[])bytes.Clone();
        await Writer().Reorder(bytes, [2, 1], TestContext.Current.CancellationToken);
        Assert.Equal(copy, bytes);
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-02: owner password only: the encryption is kept
    public async Task I_F21_02_an_owner_password_only_file_stays_encrypted_with_the_same_facts()
    {
        Assert.Equal(0, Qpdf("--encrypt", "", "ownerpw", "256", "--modify=none", "--", FixturePath("pages-plain.pdf"), P("owner.pdf")).Code);
        var original = PdfFacts.Of(P("owner.pdf"));
        Assert.Contains("R = 6", original.Encryption);
        var after = Ok(await Writer().Reorder(File.ReadAllBytes(P("owner.pdf")), [5, 1, 2, 4, 4], TestContext.Current.CancellationToken));
        AssertReorderedFidelity(after, original);
        Assert.Contains("R = 6", after.Encryption);
        var permissions = System.Text.RegularExpressions.Regex.Match(original.Encryption, @"P = -?\d+").Value;
        Assert.NotEmpty(permissions);
        Assert.Contains(permissions, after.Encryption, StringComparison.Ordinal);       // same restrictions (P = -1340 in the measurement)
        File.WriteAllBytes(P("owner-out.pdf"), (await Writer().Reorder(File.ReadAllBytes(P("owner.pdf")), [1], TestContext.Current.CancellationToken)).Bytes!);
        Assert.Equal(3, Qpdf("--requires-password", P("owner-out.pdf")).Code);         // 3: only restrictions, no open password
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-03: the digital signature is still visible to the F14 rule
    public async Task I_F21_03_a_signed_multi_page_file_is_written_and_keeps_its_ByteRange_in_the_raw_bytes()
    {
        Assert.Equal(0, Qpdf(FixturePath("signed-fake.pdf"), "--pages", FixturePath("signed-fake.pdf"), FixturePath("three-pages.pdf"), "1-2", "--", P("signed3.pdf")).Code);
        var result = await Writer().Reorder(File.ReadAllBytes(P("signed3.pdf")), [3, 1], TestContext.Current.CancellationToken);
        var after = Ok(result);
        Assert.Equal(2, after.Pages);
        Assert.True(after.RawContains("/ByteRange"));                           // DocumentCleaner.Classify would still see the signature
        Assert.Equal(CleanKind.KeepIncremental, DocumentCleaner.Classify(result.Bytes!));
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-04
    public async Task I_F21_04_insert_gives_seven_pages_with_the_inserted_fields()
    {
        var result = await Writer().Insert(Fixture("pages-rich.pdf"), [1, 2, 3, 4, 5], Fixture("pages-other.pdf"), 2, TestContext.Current.CancellationToken);
        var after = Ok(result);
        Assert.Equal(7, after.Pages);
        Assert.Equal(["MARKER-P1", "MARKER-P2", "MARKER-O1", "MARKER-O2", "MARKER-P3", "MARKER-P4", "MARKER-P5"],
            after.PageTexts.Select(t => System.Text.RegularExpressions.Regex.Match(t, @"MARKER-[PO]\d").Value).ToArray());
        Assert.Contains(after.Fields, f => f is { Name: "name", Value: "Alice" });
        Assert.Contains(after.Fields, f => f is { Name: "name+1", Value: "Zed" });      // same-named field of the inserted file is renamed
        Assert.Contains(after.Fields, f => f.Name == "other");
        Assert.Equal(0, after.CheckExitCode);
        NoTemporaryFolderLeft();
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-04: inserting at the end and after a reordered list
    public async Task I_F21_04_insert_at_the_end_and_into_a_reordered_list()
    {
        var atEnd = Ok(await Writer().Insert(Fixture("pages-plain.pdf"), [1, 2, 3, 4, 5], Fixture("pages-other.pdf"), 5, TestContext.Current.CancellationToken));
        Assert.Equal(7, atEnd.Pages);
        Assert.Contains("MARKER-O1", atEnd.PageTexts[5]);
        var reordered = Ok(await Writer().Insert(Fixture("pages-plain.pdf"), [5, 1], Fixture("pages-other.pdf"), 1, TestContext.Current.CancellationToken));
        Assert.Equal(4, reordered.Pages);
        Assert.Contains("MARKER-P5", reordered.PageTexts[0]);
        Assert.Contains("MARKER-O1", reordered.PageTexts[1]);
        Assert.Contains("MARKER-O2", reordered.PageTexts[2]);
        Assert.Contains("MARKER-P1", reordered.PageTexts[3]);
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-04: a file with an open password is not insertable (the host refuses it first; the writer must not produce a file either)
    public async Task I_F21_04_a_file_with_an_open_password_is_detected_and_never_inserted()
    {
        Assert.Equal(0, Qpdf("--encrypt", "userpw", "ownerpw", "256", "--", FixturePath("pages-other.pdf"), P("locked.pdf")).Code);
        Assert.Equal(PasswordState.PasswordProtected, QpdfRunner.InterpretRequiresPassword(Qpdf("--requires-password", P("locked.pdf")).Code));   // 0
        var result = await Writer().Insert(Fixture("pages-plain.pdf"), [1, 2, 3, 4, 5], File.ReadAllBytes(P("locked.pdf")), 2, TestContext.Current.CancellationToken);
        Assert.NotEqual(PagesStatus.Ok, result.Status);
        Assert.True(result.Bytes is null || result.Bytes.Length == 0);
        NoTemporaryFolderLeft();
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-05
    public async Task I_F21_05_extract_keeps_the_catalog_so_the_hidden_layer_stays_hidden()
    {
        var after = Ok(await Writer().Extract(Fixture("pages-plain.pdf"), [5, 1], TestContext.Current.CancellationToken));
        Assert.Equal(2, after.Pages);
        Assert.Contains("MARKER-P5", after.PageTexts[0]);
        Assert.Contains("MARKER-P1", after.PageTexts[1]);
        Assert.Contains("/OCProperties", after.CatalogKeys);
        Assert.DoesNotContain("SECRET LAYER", after.PageTexts[1]);              // --empty would have made it visible
        Assert.Empty(after.Fields);
        Assert.Equal(0, after.CheckExitCode);
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-05: saved annotations follow their pages into the extract
    public async Task I_F21_05_extract_of_an_annotated_document_keeps_the_annotations_of_the_selected_pages()
    {
        var after = Ok(await Writer().Extract(Fixture("pages-rich.pdf"), [3, 1], TestContext.Current.CancellationToken));
        Assert.Equal(2, after.Pages);
        Assert.Contains("EXISTING-NOTE", after.PageTexts[0]);
        Assert.Contains(after.Annotations, a => a is { Page: 1, Subtype: "Text" });
        Assert.Contains(after.Annotations, a => a is { Page: 1, Subtype: "Popup" });
        Assert.Contains(after.Annotations, a => a is { Page: 1, Subtype: "FreeText", Contents: "EXISTING-NOTE", HasAppearance: true });
        // the link of source page 1 to source page 5 stays, without destination (page 5 is not in the extract)
        var links = after.Annotations.Where(a => a is { Page: 2, Subtype: "Link" }).ToList();
        Assert.Contains(links, l => l.Dest is null);
        Assert.DoesNotContain(after.Annotations, a => a.Page == 2 && a.Dest == 3);
        Assert.Equal(0, after.CheckExitCode);
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-05: --empty is never used
    public void I_F21_05_the_extract_arguments_never_use_empty() =>
        Assert.DoesNotContain("--empty", PageOrder.ExtractArgs([3, 1]));

    // A PDF of `pages` empty pages, hand-built (no tool): enough to measure the argument-file path.
    static byte[] BigPdf(int pages)
    {
        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        void Obj(string body)
        {
            offsets.Add(sb.Length);
            sb.Append(offsets.Count).Append(" 0 obj\n").Append(body).Append("\nendobj\n");
        }
        Obj("<< /Type /Catalog /Pages 2 0 R >>");
        Obj("<< /Type /Pages /Kids [" + string.Join(" ", Enumerable.Range(0, pages).Select(i => $"{4 + i} 0 R")) + $"] /Count {pages} >>");
        Obj("<< /Length 0 >>\nstream\nendstream");
        for (var i = 0; i < pages; i++) Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> /Contents 3 0 R >>");
        var xref = sb.Length;
        sb.Append("xref\n0 ").Append(offsets.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append(o.ToString("D10", System.Globalization.CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(offsets.Count + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 120_000)] // I-F21-06: 2 000 entries in reverse order on a 2 000-page file
    public async Task I_F21_06_a_reversed_list_of_2000_pages_succeeds_within_10_seconds()
    {
        var big = BigPdf(2000);
        var order = Enumerable.Range(1, 2000).Reverse().ToArray();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = await Writer().Reorder(big, order, TestContext.Current.CancellationToken);
        clock.Stop();
        TestContext.Current.SendDiagnosticMessage($"I-F21-06 reorder of 2000 pages: {clock.ElapsedMilliseconds} ms");
        Assert.Equal(PagesStatus.Ok, result.Status);
        File.WriteAllBytes(P("big-out.pdf"), result.Bytes!);
        Assert.Equal("2000", Qpdf("--show-npages", P("big-out.pdf")).Out.Trim());
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), clock.Elapsed.ToString());
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 120_000)] // I-F21-06: a list that cannot be grouped into ranges and is longer than a Windows command line (32 767 characters)
    public async Task I_F21_06_a_list_longer_than_a_command_line_goes_through_the_argument_file()
    {
        var big = BigPdf(2000);
        var order = Enumerable.Range(0, 8000).Select(i => i % 2 == 0 ? 2000 - i / 2 % 1000 : 1 + i / 2 % 1000).ToArray();   // alternating high and low pages
        var ranges = PageOrder.Ranges(order);
        Assert.True(ranges.Length > 32_767, "the test list must be too long for a command line: " + ranges.Length);
        var result = await Writer().Reorder(big, order, TestContext.Current.CancellationToken);
        Assert.Equal(PagesStatus.Ok, result.Status);
        File.WriteAllBytes(P("long-out.pdf"), result.Bytes!);
        Assert.Equal("8000", Qpdf("--show-npages", P("long-out.pdf")).Out.Trim());
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-07: exit code 3 is accepted when the output passes the whole-PDF and page-count checks
    public async Task I_F21_07_a_file_qpdf_repairs_with_exit_code_3_gives_Ok_when_the_output_checks_pass()
    {
        var good = Fixture("three-pages.pdf");
        var shifted = new byte[good.Length + 1];                                // one byte after the header: every xref offset is off by one
        Array.Copy(good, 0, shifted, 0, 9);
        shifted[9] = (byte)'\n';
        Array.Copy(good, 9, shifted, 10, good.Length - 9);
        File.WriteAllBytes(P("shifted.pdf"), shifted);
        Assert.Equal(3, Qpdf("--check", P("shifted.pdf")).Code);                  // the premise of the test: qpdf warns and repairs
        var result = await Writer().Reorder(shifted, [3, 1], TestContext.Current.CancellationToken);
        Assert.Equal(PagesStatus.Ok, result.Status);                            // exit 3 with a whole PDF of the expected page count
        Assert.True(result.Repaired);                                           // and the caller is told (F21: the original is never replaced by it)
        var after = Ok(result);
        Assert.Equal(2, after.Pages);
        Assert.Contains("Page three", after.PageTexts[0]);
        Assert.Contains("Page one", after.PageTexts[1]);
        NoTemporaryFolderLeft();
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-07: the damage leaves qpdf without the requested pages: no file, never a short one
    public async Task I_F21_07_a_truncated_file_gives_Failed_or_the_exact_pages_never_a_short_file()
    {
        var good = Fixture("three-pages.pdf");
        var cut = good[..(good.Length / 2)];
        var result = await Writer().Reorder(cut, [3, 1], TestContext.Current.CancellationToken);
        if (result.Status == PagesStatus.Ok)
        {
            Assert.True(result.Repaired);                                       // a damaged file that still gives the exact pages is a repaired one
            Assert.Equal(2, Ok(result).Pages);
        }
        else Assert.True(result.Bytes is null || result.Bytes.Length == 0);
        NoTemporaryFolderLeft();
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-07: a list that does not fit the source gives no file
    public async Task I_F21_07_a_page_outside_the_source_gives_Failed_and_no_bytes()
    {
        var result = await Writer().Reorder(Fixture("three-pages.pdf"), [1, 9], TestContext.Current.CancellationToken);
        Assert.NotEqual(PagesStatus.Ok, result.Status);
        Assert.True(result.Bytes is null || result.Bytes.Length == 0);
        NoTemporaryFolderLeft();
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-07: not a PDF at all
    public async Task I_F21_07_garbage_gives_Failed_and_no_bytes()
    {
        var result = await Writer().Reorder(Fixture("malformed-garbage.pdf"), [1], TestContext.Current.CancellationToken);
        Assert.NotEqual(PagesStatus.Ok, result.Status);
        Assert.True(result.Bytes is null || result.Bytes.Length == 0);
        NoTemporaryFolderLeft();
    }

    // MarkupScan: the pure analyser fed with what the real qpdf prints, read as the flatten pre-check reads it (F21).
    static int Markup(string pdf)
    {
        var run = Qpdf("--json=2", "--json-key=pages", "--json-key=qpdf", "--json-stream-data=none", pdf);
        Assert.True(run.Code is 0 or 3, run.Err);
        var scan = MarkupScan.Analyze(new MemoryStream(Encoding.UTF8.GetBytes(run.Out)));
        Assert.False(scan.CheckFailed);
        return scan.Count;
    }

    [Trait("Req", "F21")]
    [Theory] // I-F21-08
    [InlineData("annotated.pdf", 3)]               // FreeText, Stamp, Square (without appearance)
    [InlineData("pages-rich.pdf", 2)]              // Text and FreeText; the Popup does not count
    [InlineData("pages-rich-flattenable.pdf", 2)]  // FreeText and Stamp
    [InlineData("pages-hidden-highlight.pdf", 1)]  // a hidden Highlight counts too
    [InlineData("form.pdf", 0)]
    [InlineData("links.pdf", 0)]
    [InlineData("pages-plain.pdf", 0)]
    [InlineData("signed-fake.pdf", 0)]
    [InlineData("pages-other.pdf", 0)]
    public void I_F21_08_MarkupScan_counts_the_markup_annotations_of_the_fixtures(string fixture, int expected) =>
        Assert.Equal(expected, Markup(FixturePath(fixture)));

    [Trait("Req", "F21")]
    [Fact] // I-F21-08: flattening integrates everything of the flattenable fixture
    public async Task I_F21_08_the_flattened_copy_of_pages_rich_flattenable_has_no_markup_annotation()
    {
        var qpdfExe = PdfFacts.QpdfExe;
        var flattened = await new FlattenService(qpdfExe, _tempRoot).RunAsync(Fixture("pages-rich-flattenable.pdf"), _ => true, TestContext.Current.CancellationToken);
        Assert.Equal(FlattenStatus.Done, flattened.Status);
        File.WriteAllBytes(P("flat.pdf"), flattened.Bytes!);
        Assert.Equal(0, Markup(P("flat.pdf")));
        Assert.Contains("EXISTING-NOTE", PdfFacts.Of(P("flat.pdf")).PageTexts[2]);   // the free text is now page content
    }

    [Trait("Req", "F21")]
    [Fact] // I-F21-08: what flattening cannot integrate (a note without appearance) keeps the copy "annotated"
    public async Task I_F21_08_a_note_without_appearance_survives_flattening_and_still_counts()
    {
        var flattened = await new FlattenService(PdfFacts.QpdfExe, _tempRoot).RunAsync(Fixture("pages-rich.pdf"), _ => true, TestContext.Current.CancellationToken);
        Assert.Equal(FlattenStatus.Done, flattened.Status);
        File.WriteAllBytes(P("flat-rich.pdf"), flattened.Bytes!);
        Assert.True(Markup(P("flat-rich.pdf")) >= 1);
    }
}
