using System.Drawing;
using System.Text;
using System.Text.Json;
using VersoPdf.App;
using VersoPdf.Bridge;
using VersoPdf.Documents;
using VersoPdf.Windowing;
using Xunit;

namespace VersoPdf.Tests;

// F12 to F16 and S1. API contract:
//   VersoPdf.Bridge   FilesDroppedMessage (no members) ; static DroppedFiles.Paths(IReadOnlyList<string?>) -> IReadOnlyList<string>? (null = refuse all)
//                      static DroppedFiles.Accepts(BridgeMessage message, IReadOnlyList<string?> attached) -> bool (S1 for any message)
//   VersoPdf.App      enum FileDialogPurpose { PdfOpen, PdfSave, SignatureImage, Attachment } ; record FileDialogRequest(Purpose, Folder, FileName)
//                      static FileDialogs.Open(string? activeDocumentPath) / SaveAs(string documentPath) / Flatten(string documentPath)
//                      / SignatureImage() / Attachment(string suggestedName) -> FileDialogRequest ; static FileDialogs.ClientGuid(FileDialogPurpose) -> Guid
//   VersoPdf.Documents enum CleanKind { KeepIncremental, Rewrite } ; static DocumentCleaner.Classify(byte[]) -> CleanKind
//                      static DocumentCleaner.Accept(int exitCode, byte[]? output, string? npagesText, int expectedPages) -> bool
//   VersoPdf.Windowing sealed class RecentFiles : ctor(IEnumerable<string>? initial = null), Items, Add, Remove, Clear, const Max = 10,
//                      static Validate(IEnumerable<JsonElement>) -> IReadOnlyList<string>, static MenuText(int zeroBasedIndex, string path) -> string
//                      SettingsStore.LoadRecentFiles() -> IReadOnlyList<string> (validated), SaveRecentFiles(IReadOnlyList<string>)
public class FilesDroppedBridgeTests
{
    const string Origin = "https://versopdf-1.invalid";
    const string Source = Origin + "/pdfjs/web/viewer.html?file=/doc/1";
    const string Dropped = "{\"v\":1,\"type\":\"filesDropped\"}";

    static BridgeValidator Readied()
    {
        var v = new BridgeValidator(Origin);
        Assert.True(v.Validate("{\"v\":1,\"type\":\"ready\",\"pdfjsVersion\":\"6.5.438\"}", Source).Accepted);
        return v;
    }

    [Trait("Req", "F12")]
    [Fact] // U-F12-01
    public void U_F12_01_filesDropped_is_accepted_after_ready_only_and_carries_no_data()
    {
        var before = new BridgeValidator(Origin).Validate(Dropped, Source);
        Assert.False(before.Accepted);
        var after = Readied().Validate(Dropped, Source);
        Assert.True(after.Accepted);
        Assert.Equal(new FilesDroppedMessage(), after.Message);
    }

    [Trait("Req", "S1")]
    [Theory] // U-F12-01: an extra field (a path as data) is refused
    [InlineData("\"path\":\"C:\\\\Windows\\\\win.ini\"")]
    [InlineData("\"files\":[\"a.pdf\"]")]
    [InlineData("\"name\":\"a.pdf\"")]
    [InlineData("\"count\":1")]
    public void U_F12_01_extra_field_is_refused(string extra)
    {
        Assert.False(Readied().Validate(Dropped.TrimEnd('}') + "," + extra + "}", Source).Accepted);
    }

    [Trait("Req", "F12")]
    [Fact] // U-F12-02
    public void U_F12_02_dropped_paths_are_taken_as_they_are_within_1_to_100_or_refused_entirely()
    {
        Assert.Null(DroppedFiles.Paths([]));
        Assert.Null(DroppedFiles.Paths(Enumerable.Range(0, 101).Select(i => (string?)$@"C:\d\{i}.pdf").ToList()));
        Assert.Null(DroppedFiles.Paths([@"C:\d\a.pdf", null, @"C:\d\b.pdf"]));
        Assert.Null(DroppedFiles.Paths([""]));
        Assert.Equal([@"C:\d\a.pdf"], DroppedFiles.Paths([@"C:\d\a.pdf"]));
        var hundred = Enumerable.Range(0, 100).Select(i => $@"C:\d\{i}.pdf").ToList();
        Assert.Equal(hundred, DroppedFiles.Paths([.. hundred.Select(p => (string?)p)]));
    }

    [Trait("Req", "S1")]
    [Fact] // U-F12-03: attached objects only go with filesDropped
    public void U_F12_03_attached_objects_on_any_other_message_are_refused()
    {
        Assert.False(DroppedFiles.Accepts(new ReadyMessage("6.5.438"), [@"C:\d\a.pdf"]));
        Assert.False(DroppedFiles.Accepts(new LoadedMessage(1, new string('a', 32)), [@"C:\d\a.pdf"]));
        Assert.True(DroppedFiles.Accepts(new ReadyMessage("6.5.438"), []));
        Assert.True(DroppedFiles.Accepts(new FilesDroppedMessage(), [@"C:\d\a.pdf"]));
        Assert.False(DroppedFiles.Accepts(new FilesDroppedMessage(), []));
        Assert.False(DroppedFiles.Accepts(new FilesDroppedMessage(), [null]));
    }
}

public class FileDialogsTests
{
    [Trait("Req", "F13")]
    [Fact] // U-F13-01
    public void U_F13_01_requests_are_computed_from_the_document()
    {
        Assert.Equal(new FileDialogRequest(FileDialogPurpose.PdfSave, @"C:\d", "a.pdf"), FileDialogs.SaveAs(@"C:\d\a.pdf"));
        Assert.Equal(new FileDialogRequest(FileDialogPurpose.PdfSave, @"C:\d", "a (flattened).pdf"), FileDialogs.Flatten(@"C:\d\a.pdf"));
        Assert.Equal(new FileDialogRequest(FileDialogPurpose.PdfOpen, @"C:\d", null), FileDialogs.Open(@"C:\d\a.pdf"));
        Assert.Equal(new FileDialogRequest(FileDialogPurpose.PdfOpen, null, null), FileDialogs.Open(null));
        Assert.Equal(new FileDialogRequest(FileDialogPurpose.SignatureImage, null, null), FileDialogs.SignatureImage());
        var attachment = FileDialogs.Attachment("report.pdf");
        Assert.Equal(FileDialogPurpose.Attachment, attachment.Purpose);
        Assert.Null(attachment.Folder);
        Assert.Equal("report.pdf", attachment.FileName);
    }

    [Trait("Req", "F13")]
    [Fact] // U-F13-01: Windows keeps one "last folder" per client GUID; the values must never change
    public void U_F13_01_client_guids_are_the_documented_constants()
    {
        Assert.Equal(FileDialogs.ClientGuid(FileDialogPurpose.PdfOpen), FileDialogs.ClientGuid(FileDialogPurpose.PdfSave));
        Assert.Equal(new Guid("39bc882d-aa7a-4180-a736-be4448f4e91c"), FileDialogs.ClientGuid(FileDialogPurpose.PdfOpen));
        Assert.Equal(new Guid("29e27df7-63d9-4e7b-9544-205a14d1112a"), FileDialogs.ClientGuid(FileDialogPurpose.SignatureImage));
        Assert.Equal(new Guid("b9f1c4ec-18eb-4c1d-9312-f61931a670fa"), FileDialogs.ClientGuid(FileDialogPurpose.Attachment));
        var distinct = new[] { FileDialogPurpose.PdfOpen, FileDialogPurpose.SignatureImage, FileDialogPurpose.Attachment }.Select(FileDialogs.ClientGuid).Distinct();
        Assert.Equal(3, distinct.Count());
    }
}

public class DocumentCleanerPureTests
{
    static byte[] Bytes(string s) => Encoding.Latin1.GetBytes(s);

    [Trait("Req", "F14")]
    [Theory] // U-F14-01
    [InlineData("%PDF-1.4\n/ByteRange [0 1 2 3]\n", CleanKind.KeepIncremental)]
    [InlineData("%PDF-1.4\ntrailer << /Encrypt 5 0 R >>\n", CleanKind.KeepIncremental)]
    [InlineData("%PDF-1.4\n/ByteRangeX 1\n", CleanKind.KeepIncremental)]
    [InlineData("%PDF-1.4\n/Subtype /Image\n", CleanKind.Rewrite)]
    [InlineData("%PDF-1.4\n/Byte /Range /Encryption\n", CleanKind.Rewrite)]
    public void U_F14_01_signed_or_encrypted_files_keep_their_incremental_bytes(string content, CleanKind expected)
    {
        Assert.Equal(expected, DocumentCleaner.Classify(Bytes(content)));
    }

    [Trait("Req", "F14")]
    [Theory] // R1: 15 s plus 1 s per 20 MiB, at most 30 s
    [InlineData(0L, 15)]
    [InlineData(20L * 1024 * 1024 - 1, 15)]
    [InlineData(20L * 1024 * 1024, 16)]
    [InlineData(100L * 1024 * 1024, 20)]
    [InlineData(1024L * 1024 * 1024, 30)]
    [InlineData(10L * 1024 * 1024 * 1024, 30)]
    public void R1_the_cleaning_deadline_grows_with_the_size_up_to_30_seconds(long bytes, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), DocumentCleaner.DeadlineFor(bytes));
    }

    static readonly byte[] Good =Bytes("%PDF-1.4\n1 0 obj\n<<>>\nendobj\ntrailer\n<<>>\nstartxref\n0\n%%EOF\n");

    [Trait("Req", "F14")]
    [Fact] // U-F14-02
    public void U_F14_02_a_rewrite_is_accepted_only_when_clean_and_the_page_count_is_unchanged()
    {
        Assert.True(DocumentCleaner.Accept(0, Good, "3\n", 3));
        Assert.True(DocumentCleaner.Accept(0, Good, "3", 3));
        Assert.False(DocumentCleaner.Accept(3, Good, "3\n", 3)); // qpdf repaired the file
        Assert.False(DocumentCleaner.Accept(2, Good, "3\n", 3));
        Assert.False(DocumentCleaner.Accept(0, null, "3\n", 3));
        Assert.False(DocumentCleaner.Accept(0, Bytes("%PDF-1.4\nno end marker"), "3\n", 3));
        Assert.False(DocumentCleaner.Accept(0, Bytes("not a pdf\n%%EOF\n"), "3\n", 3));
        Assert.False(DocumentCleaner.Accept(0, Good, "2\n", 3));
        Assert.False(DocumentCleaner.Accept(0, Good, "unreadable", 3));
        Assert.False(DocumentCleaner.Accept(0, Good, "", 3));
        Assert.False(DocumentCleaner.Accept(0, Good, null, 3));
    }
}

public sealed class RecentFilesTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    static JsonElement[] Json(string array) => [.. JsonDocument.Parse(array).RootElement.EnumerateArray().Select(e => e.Clone())];

    [Trait("Req", "F15")]
    [Fact] // U-F15-01
    public void U_F15_01_most_recent_first_no_case_duplicates_and_at_most_ten()
    {
        var r = new RecentFiles();
        r.Add(@"C:\d\a.pdf");
        r.Add(@"C:\d\b.pdf");
        r.Add(@"C:\d\c.pdf");
        Assert.Equal([@"C:\d\c.pdf", @"C:\d\b.pdf", @"C:\d\a.pdf"], r.Items);
        r.Add(@"c:\D\A.PDF");
        Assert.Equal([@"c:\D\A.PDF", @"C:\d\c.pdf", @"C:\d\b.pdf"], r.Items);
        for (var i = 0; i < 11; i++) r.Add($@"C:\d\n{i}.pdf");
        Assert.Equal(RecentFiles.Max, r.Items.Count);
        Assert.Equal(10, RecentFiles.Max);
        Assert.Equal(@"C:\d\n10.pdf", r.Items[0]);
        r.Remove(@"c:\d\N10.PDF");
        Assert.DoesNotContain(r.Items, p => p.EndsWith("n10.pdf", StringComparison.OrdinalIgnoreCase));
        r.Clear();
        Assert.Empty(r.Items);
    }

    [Trait("Req", "F15")]
    [Fact] // U-F15-01: Validate
    public void U_F15_01_validate_filters_every_invalid_entry_and_keeps_the_first_ten_valid()
    {
        var tooLong = @"C:\" + new string('x', 32_768);
        var json = JsonSerializer.Serialize(new object?[]
        {
            5, new { a = 1 }, "relative\\x.pdf", @"\\?\C:\x.pdf", @"\\.\pipe\x", @"\??\C:\x.pdf", "C:\\x\u0007.pdf", tooLong, "", null,
            @"C:\ok\1.pdf", @"C:\ok\1.PDF", @"C:\ok\2.pdf",
        });
        Assert.Equal([@"C:\ok\1.pdf", @"C:\ok\2.pdf"], RecentFiles.Validate(Json(json)));
        var many = JsonSerializer.Serialize(Enumerable.Range(0, 15).Select(i => $@"C:\ok\{i}.pdf"));
        Assert.Equal(Enumerable.Range(0, 10).Select(i => $@"C:\ok\{i}.pdf"), RecentFiles.Validate(Json(many)));
    }

    [Trait("Req", "F15")]
    [Fact] // U-F15-03
    public void U_F15_03_menu_text_has_a_mnemonic_and_escapes_ampersands()
    {
        Assert.Equal(@"&1 a&&b.pdf", RecentFiles.MenuText(0, @"C:\d\a&b.pdf"));
        Assert.Equal(@"&2 c.pdf", RecentFiles.MenuText(1, @"C:\d\c.pdf"));
        Assert.Equal(@"&9 i.pdf", RecentFiles.MenuText(8, @"C:\d\i.pdf"));
        Assert.Equal(@"1&0 j.pdf", RecentFiles.MenuText(9, @"C:\d\j.pdf"));
    }

    [Trait("Req", "F15")]
    [Fact] // U-F15-02
    public void U_F15_02_settings_round_trip_keeps_the_other_keys()
    {
        var path = _dir.File("settings.json");
        var store = new SettingsStore(path);
        store.SavePlacement(new SavedPlacement(new PixelRect(10, 20, 900, 700), 96, false, null));
        store.SavePreferences(new UiPreferences { ScrollMode = 1 });
        store.SetLastPage(new string('a', 32), 4);
        store.SaveRecentFiles([@"C:\d\a.pdf", @"C:\d\b.pdf"]);
        var again = new SettingsStore(path);
        Assert.Equal([@"C:\d\a.pdf", @"C:\d\b.pdf"], again.LoadRecentFiles());
        Assert.NotNull(again.LoadPlacement());
        Assert.Equal(1, again.LoadPreferences().ScrollMode);
        Assert.Equal(4, Assert.Single(again.LoadLastPages()).Page);
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(2, doc.RootElement.GetProperty("recentFiles").GetArrayLength());
        again.SetLastPage(new string('b', 32), 2);
        again.SavePreferences(new UiPreferences { ScrollMode = 2 });
        Assert.Equal(2, new SettingsStore(path).LoadRecentFiles().Count);
    }

    [Trait("Req", "F15")]
    [Theory] // U-F15-02: unreadable or invalid content gives an empty list
    [InlineData("{broken")]
    [InlineData("[]")]
    [InlineData("{\"recentFiles\":5}")]
    [InlineData("{\"recentFiles\":{\"a\":1}}")]
    public void U_F15_02_unusable_settings_give_an_empty_list(string content)
    {
        var path = _dir.File("settings.json");
        File.WriteAllText(path, content);
        Assert.Empty(new SettingsStore(path).LoadRecentFiles());
        Assert.Empty(new SettingsStore(_dir.File("missing.json")).LoadRecentFiles());
    }
}

public class AppIconTests
{
    static readonly int[] Sizes = [16, 20, 24, 32, 40, 48, 64, 256];

    [Trait("Req", "F16")]
    [Fact] // U-F16-01
    public void U_F16_01_icon_file_has_the_eight_png_images_with_alpha()
    {
        var bytes = File.ReadAllBytes(RepoPaths.Combine("src", "VersoPdf", "Resources", "app.ico"));
        Assert.Equal(0, BitConverter.ToUInt16(bytes, 0));
        Assert.Equal(1, BitConverter.ToUInt16(bytes, 2));
        var count = BitConverter.ToUInt16(bytes, 4);
        Assert.Equal(8, count);
        var seen = new List<int>();
        for (var i = 0; i < count; i++)
        {
            var e = 6 + i * 16;
            var size = bytes[e] == 0 ? 256 : bytes[e];
            Assert.Equal(size, bytes[e + 1] == 0 ? 256 : bytes[e + 1]);
            seen.Add(size);
            var length = BitConverter.ToInt32(bytes, e + 8);
            var offset = BitConverter.ToInt32(bytes, e + 12);
            var png = bytes.AsSpan(offset, length).ToArray();
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);
            Assert.Equal(size, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
            Assert.Equal(size, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
            using var bitmap = new Bitmap(new MemoryStream(png));
            Assert.Equal(size, bitmap.Width);
            foreach (var (x, y) in new[] { (0, 0), (size - 1, 0), (0, size - 1), (size - 1, size - 1) })
                Assert.Equal(0, bitmap.GetPixel(x, y).A);
        }
        Assert.Equal(Sizes, seen.Order());
    }

    [Trait("Req", "F16")]
    [Fact] // U-F16-01: the icon can be loaded at each small size
    public void U_F16_01_icon_loads_at_every_size_up_to_64()
    {
        foreach (var n in Sizes.Where(s => s <= 64))
        {
            using var stream = File.OpenRead(RepoPaths.Combine("src", "VersoPdf", "Resources", "app.ico"));
            using var icon = new Icon(stream, n, n);
            Assert.Equal(n, icon.Width);
        }
    }
}

// Edge cases of F12 to F16 and S1.
public sealed class Step7EdgeCaseTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Trait("Req", "S1")]
    [Theory] // a path given by the page that is a network or device path is refused with the whole message
    [InlineData(@"\\host\share\x.pdf")]
    [InlineData(@"\\host@SSL\DavWWWRoot\x.pdf")]
    [InlineData(@"\\.\pipe\x")]
    [InlineData(@"\\?\C:\x.pdf")]
    [InlineData("//host/share/x.pdf")]
    public void U_S1_02_dropped_paths_starting_with_two_separators_are_refused(string path)
    {
        Assert.Null(DroppedFiles.Paths([path]));
        Assert.Null(DroppedFiles.Paths([@"C:\local\a.pdf", path]));
    }

    [Trait("Req", "S1")]
    [Fact] // local paths are still taken as they are
    public void U_S1_03_local_dropped_paths_are_kept()
    {
        Assert.Equal([@"C:\local\a.pdf", @"D:\é 東京\b.pdf"], DroppedFiles.Paths([@"C:\local\a.pdf", @"D:\é 東京\b.pdf"]));
    }

    [Trait("Req", "F14")]
    [Fact] // an unexpected failure while cleaning never fails the save: the bytes of pdf.js come back
    public async Task U_F14_03_an_unexpected_exception_in_the_cleaner_gives_not_cleaned_with_the_input_bytes()
    {
        var blocker = _dir.File("blocker");
        File.WriteAllText(blocker, "a file where the working folder should be created");
        var runner = new VersoPdf.Flatten.QpdfRunner(_dir.File("no-qpdf.exe"), TimeSpan.FromSeconds(5), 1L << 30);
        var cleaner = new DocumentCleaner(runner, Path.Combine(blocker, "tmp"));
        var input = Encoding.Latin1.GetBytes("%PDF-1.4\n1 0 obj\n<<>>\nendobj\ntrailer\n<<>>\nstartxref\n0\n%%EOF\n");
        var result = await cleaner.CleanAsync(input, 1, TestContext.Current.CancellationToken);
        Assert.Equal(CleanOutcome.NotCleaned, result.Outcome);
        Assert.Equal(input, result.Bytes);
        Assert.False(string.IsNullOrEmpty(result.Reason));
    }

    [Trait("Req", "S1")]
    [Theory] // device-namespace spellings are not recent-file entries
    [InlineData("//./pipe/x")]
    [InlineData(@"/\?\C:\x.pdf")]
    [InlineData(@"\\.\pipe\x")]
    [InlineData(@"\\?\C:\x.pdf")]
    [InlineData("//?/C:/x.pdf")]
    public void U_S1_04_recent_entries_in_the_device_namespace_are_refused(string path)
    {
        var json = JsonSerializer.Serialize(new[] { path, @"C:\ok\a.pdf" });
        var entries = JsonDocument.Parse(json).RootElement.EnumerateArray().Select(e => e.Clone());
        Assert.Equal([@"C:\ok\a.pdf"], RecentFiles.Validate(entries));
    }

    [Trait("Req", "S1")]
    [Fact] // FileIdentity.Of is for ordinary files; a device spelling of a real file gives no identity
    public void U_S1_05_file_identity_refuses_device_paths_after_normalization()
    {
        var real = _dir.File("real.pdf");
        File.WriteAllText(real, "%PDF-1.4\n");
        Assert.NotNull(FileIdentity.Of(real));
        Assert.Null(FileIdentity.Of(@"\\?\" + real));
        Assert.Null(FileIdentity.Of(@"\\.\" + real));
        Assert.Null(FileIdentity.Of("//?/" + real.Replace('\\', '/')));
        Assert.Null(FileIdentity.Of("//./" + real.Replace('\\', '/')));
        Assert.Null(FileIdentity.Of(@"/\?\" + real));
        Assert.Null(FileIdentity.Of("//./pipe/x"));
    }

    [Trait("Req", "F15")]
    [Fact] // the displayed name has no direction or other format characters and no control characters
    public void U_F15_04_menu_text_strips_bidi_format_and_control_characters()
    {
        var text = RecentFiles.MenuText(0, "C:\\d\\a\u202Eb\u2066c\u200Bd\u0007e\tf.pdf");
        Assert.StartsWith("&1 ", text, StringComparison.Ordinal);
        Assert.DoesNotContain(text, c => char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.Control);
        Assert.Contains("abcd", text.Replace(" ", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }
}
