using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Win32;
using VersoPdf.Bridge;
using VersoPdf.Flatten;
using VersoPdf.Registration;
using VersoPdf.Signatures;
using VersoPdf.Web;
using Xunit;

namespace VersoPdf.Tests;

// QpdfRunner (S5) with VersoPdf.TestHelper as fake qpdf: arguments are "<mode> ...".
[Collection("cwd")]
public sealed class QpdfRunnerTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    static readonly string Helper = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "VersoPdf.TestHelper",
        "bin", new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name, "net11.0", "VersoPdf.TestHelper.exe"));

    Task<QpdfResult> Run(string[] args, int timeoutSec = 30, long memMb = 1024, string? exe = null) =>
        new QpdfRunner(exe ?? Helper, TimeSpan.FromSeconds(timeoutSec), memMb << 20).RunAsync(args, _dir.Path, TestContext.Current.CancellationToken);

    static async Task AssertGone(string pidFile)
    {
        var pid = int.Parse(await File.ReadAllTextAsync(pidFile, TestContext.Current.CancellationToken), CultureInfo.InvariantCulture);
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(5))
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (p.HasExited) return;
            }
            catch (ArgumentException)
            {
                return;
            }
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.Fail($"process {pid} still alive");
    }

    [Trait("Req", "S5")]
    [Fact] // U-QP-01, U-QP-08
    public async Task U_QP_01_exact_argument_list_no_shell_working_directory_and_lookup_only_next_to_the_exe()
    {
        Assert.True(File.Exists(Helper), Helper);
        var args = new[] { "echo-args", "a b", "q\"uote", "\u00e9 \u6771\u4eac", "&calc", "%PATH%" };
        var r = await Run(args);
        Assert.Equal(QpdfOutcome.Success, r.Outcome);
        Assert.Equal([_dir.Path, .. args.Skip(1)], r.Stdout.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(@"C:\app", "qpdf", "qpdf.exe"), QpdfRunner.DefaultPath(@"C:\app"));
        Assert.Equal(QpdfOutcome.NotFound, (await Run(["x"], exe: _dir.File("nope.exe"))).Outcome);
    }

    [Trait("Req", "S5")]
    [Fact] // U-QP-02: timeout kills the process
    public async Task U_QP_02_timeout_kills_the_process()
    {
        var pid = _dir.File("pid.txt");
        var sw = Stopwatch.StartNew();
        var r = await Run(["sleep", "60", pid], timeoutSec: 2);
        Assert.Equal(QpdfOutcome.Timeout, r.Outcome);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(8));
        await AssertGone(pid);
    }

    [Trait("Req", "S5")]
    [Fact] // U-QP-07: the Job Object allows one process only (S5): spawning a child fails, nothing survives
    public async Task U_QP_07_a_child_process_cannot_be_spawned_under_the_runner()
    {
        var pid = _dir.File("pid.txt");
        var r = await Run(["child", "60", pid], timeoutSec: 10);
        Assert.True(r.Outcome is QpdfOutcome.Failed or QpdfOutcome.Crashed, r.Outcome.ToString());
        await AssertGone(pid);
        if (File.Exists(pid + ".child")) await AssertGone(pid + ".child");
    }

    [Trait("Req", "S5")]
    [Fact] // U-QP-03
    public async Task U_QP_03_memory_limit_is_enforced()
    {
        var r = await Run(["alloc", "2048"], memMb: 256);
        Assert.True(r.Outcome is QpdfOutcome.MemoryLimit or QpdfOutcome.Crashed, r.Outcome.ToString());
    }

    [Trait("Req", "S5")]
    [Theory] // U-QP-04, U-QP-05
    [InlineData(3221225477u, QpdfOutcome.Crashed)]
    [InlineData(2u, QpdfOutcome.Failed)]
    [InlineData(3u, QpdfOutcome.SuccessWithWarnings)]
    [InlineData(0u, QpdfOutcome.Success)]
    public async Task U_QP_04_05_exit_codes_map_to_outcomes(uint code, QpdfOutcome expected)
    {
        var r = await Run(["exit", code.ToString(CultureInfo.InvariantCulture), "boom text"]);
        Assert.Equal(expected, r.Outcome);
        if (expected == QpdfOutcome.Failed) Assert.Contains("boom text", r.Stderr);
    }

    [Trait("Req", "S5")]
    [Fact] // U-QP-06
    public async Task U_QP_06_flooding_stdout_and_stderr_neither_blocks_nor_grows_without_bound()
    {
        var r = await Run(["flood", "100"]);
        Assert.Equal(QpdfOutcome.Success, r.Outcome);
        Assert.True(r.Stdout.Length <= QpdfRunner.MaxOutputBytes && r.Stderr.Length <= QpdfRunner.MaxOutputBytes);
        Assert.True(r.Truncated);
    }
}

// FlattenVerifier works on qpdf JSON v2 (--json-key=pages --json-key=qpdf --json-stream-data=none); DisplayText is the untrusted-text filter.
public class FlattenVerifierTests
{
    static string Doc(params (int Obj, string Dict)[] objects)
    {
        var pages = objects.Where(o => o.Dict.Contains("\"/Type\":\"/Page\"", StringComparison.Ordinal)).Select((o, i) => $"{{\"object\":\"{o.Obj} 0 R\",\"pageposfrom1\":{i + 1}}}");
        return $"{{\"version\":2,\"pages\":[{string.Join(",", pages)}],\"qpdf\":[{{\"jsonversion\":2}},{{{string.Join(",", objects.Select(o => $"\"obj:{o.Obj} 0 R\":{{\"value\":{o.Dict}}}"))}}}]}}";
    }

    static string Annot(string subtype, string extra = "") => $"{{\"/Type\":\"/Annot\",\"/Subtype\":\"/{subtype}\"{extra}}}";
    static VerifierResult Analyze(string json) => FlattenVerifier.Analyze(new MemoryStream(Encoding.UTF8.GetBytes(json)));
    const string Ap = ",\"/AP\":{\"/N\":\"20 0 R\"}";

    [Trait("Req", "F6")]
    [Fact] // U-FV-01
    public void U_FV_01_lists_only_annotations_qpdf_will_leave_in_place()
    {
        var r = Analyze(Doc(
            (3, "{\"/Type\":\"/Page\",\"/Annots\":[\"10 0 R\",\"11 0 R\",\"12 0 R\",\"13 0 R\",\"14 0 R\",\"15 0 R\",\"16 0 R\"]}"),
            (4, "{\"/Type\":\"/Page\",\"/Annots\":[\"17 0 R\"]}"),
            (10, Annot("FreeText", ",\"/Contents\":\"u:Sign\\u00e9 \\u2713 \\u6771\\u4eac\"")),   // no /AP
            (11, Annot("Link")), (12, Annot("Popup")), (13, Annot("Widget")),                    // ignored kinds
            (14, Annot("Stamp", Ap)),                                                            // fine
            (15, Annot("Stamp", ",\"/AP\":{\"/D\":\"20 0 R\"}")),                                // /AP without /N
            (16, Annot("FreeText", Ap + ",\"/Contents\":\"u:ok\"")),
            (17, Annot("Square"))));
        Assert.True(r.Possible);
        Assert.Collection(r.Items,
            a =>
            {
                Assert.Equal(1, a.Page);
                Assert.Equal("FreeText", a.Subtype);
                Assert.Equal("Sign\u00e9 \u2713 \u6771\u4eac", a.Excerpt);
                Assert.Equal("\u2713\u6771\u4eac", a.BadChars);
            },
            a =>
            {
                Assert.Equal(1, a.Page);
                Assert.Equal("Stamp", a.Subtype);
            },
            a =>
            {
                Assert.Equal(2, a.Page);
                Assert.Equal("Square", a.Subtype);
            });
        Assert.Empty(Analyze(Doc((3, "{\"/Type\":\"/Page\"}"))).Items);
    }

    [Trait("Req", "F6")]
    [Fact] // U-FV-02
    public void U_FV_02_only_characters_outside_windows_1252_are_reported()
    {
        Assert.Equal("", FlattenVerifier.NonWinAnsiChars("\u00e9\u20ac\u2019\u0153 plain"));
        Assert.Equal("\u2713\u6771\u202f\u0142", FlattenVerifier.NonWinAnsiChars("\u2713 \u6771 \u202f \u0142 \u00e9"));
    }

    [Trait("Req", "F6")]
    [Theory] // U-FV-03
    [InlineData(0, PasswordState.PasswordProtected)]
    [InlineData(3, PasswordState.RestrictionsOnly)]
    [InlineData(2, PasswordState.NotEncrypted)]
    [InlineData(1, PasswordState.Unknown)]
    public void U_FV_03_requires_password_exit_code_is_read_correctly(int code, PasswordState expected) => Assert.Equal(expected, QpdfRunner.InterpretRequiresPassword(code));

    [Trait("Req", "S5")]
    [Fact] // U-FV-04
    public void U_FV_04_sanitize_strips_controls_and_direction_marks_and_truncates_by_text_element()
    {
        var evil = "\u202efdp.exe\u2066\u2069\u200e\u200f\u061c\u200b\ufeff\r\n\t\u0001A";
        var clean = DisplayText.Sanitize(evil);
        Assert.All(clean, c => Assert.True(!char.IsControl(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format, $"U+{(int)c:X4}"));
        Assert.Contains("fdp.exe", clean);
        Assert.Contains('\ufffd', DisplayText.Sanitize("a\ud800b"));                           // lone surrogate
        var cut = DisplayText.Sanitize(new string('x', 59) + "\U0001F600" + new string('y', 440));
        Assert.True(cut.EndsWith('\u2026'));
        Assert.Equal(61, new StringInfo(cut).LengthInTextElements);                          // 60 elements + ellipsis, emoji intact
        Assert.Contains("\U0001F600", cut);
        Assert.Equal(60, new StringInfo(DisplayText.Sanitize(new string('e', 59) + "e\u0301" + "z")[..^1]).LengthInTextElements);
        var items = Enumerable.Range(0, 25).Select(i => new UnflattenableAnnotation(1, "FreeText", "EXCERPT" + i + "\u202e\n", "\u2713")).ToList();
        var notice = FlattenVerifier.FormatNotice(items);
        Assert.Equal(20, System.Text.RegularExpressions.Regex.Matches(notice, "EXCERPT").Count);
        Assert.Contains("5", notice);
        Assert.DoesNotContain(notice, c => c == '\u202e' || c == '\r' || c == '\u200b');
    }

    [Trait("Req", "S5")]
    [Fact] // U-FV-05
    public void U_FV_05_hostile_qpdf_output_gives_precheck_impossible_never_an_exception()
    {
        using var huge = new ZeroStream(17L << 20);
        Assert.False(FlattenVerifier.Analyze(huge).Possible);
        Assert.False(Analyze(string.Concat(Enumerable.Repeat("[", 1000)) + string.Concat(Enumerable.Repeat("]", 1000))).Possible);
        var r = Analyze(Doc((3, "{\"/Type\":\"/Page\",\"/Annots\":[\"10 0 R\"]}"), (10, Annot("Evil\\u202eText"))));
        Assert.Equal("other", Assert.Single(r.Items).Subtype);
    }

    sealed class ZeroStream(long length) : Stream
    {
        long _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }

        public override int Read(byte[] b, int o, int c)
        {
            var n = (int)Math.Min(c, length - _pos);
            Array.Fill(b, (byte)' ', o, n);
            _pos += n;
            return n;
        }

        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }
}

// F7: signature images. The page only ever sees opaque ids.
public sealed class SignatureTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();
    static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    static readonly byte[] Jpg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];

    string Put(string name, byte[] bytes, int pad = 0)
    {
        var p = _dir.File(name);
        File.WriteAllBytes(p, [.. bytes, .. new byte[pad]]);
        return p;
    }

    [Trait("Req", "F7")]
    [Fact] // U-SG-01, U-SG-02, U-SG-03
    public void U_SG_01_03_only_real_small_png_and_jpeg_are_listed_with_opaque_ids()
    {
        Put("good.png", Png);
        Put("Photo.JPG", Jpg);
        Put("x.jpeg", Jpg);
        Put("fake.png", Encoding.ASCII.GetBytes("not an image"));
        Put("big.png", Png, 5 * 1024 * 1024);
        Put("a.gif", Encoding.ASCII.GetBytes("GIF89a"));
        Directory.CreateDirectory(_dir.File("dir.png"));
        var store = new SignatureStore(_dir.Path);
        var list = store.List();
        Assert.Equal(new[] { "Photo.JPG", "good.png", "x.jpeg" },list.Select(s => s.DisplayName).Order(StringComparer.Ordinal));
        Assert.All(list, s => Assert.DoesNotContain(Path.GetFileNameWithoutExtension(s.DisplayName), s.Id, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(Png, store.TryGet(list.Single(s => s.DisplayName == "good.png").Id)!.Bytes);
        Assert.Null(store.TryGet("nope"));
        Assert.Null(store.TryGet(@"..\..\good.png"));
        Assert.Null(store.TryGet(_dir.File("good.png")));
        Assert.Empty(new SignatureStore(_dir.File("absent")).List());
    }

    [Trait("Req", "F7")]
    [Fact] // host command "add a signature image": copies a valid image, never overwrites, refuses anything else
    public void Import_copies_valid_images_without_overwriting_and_refuses_others()
    {
        var store = new SignatureStore(_dir.File("sigs"));
        var src = Put("mine.png", Png);
        var a = store.Import(src);
        var b = store.Import(src);
        Assert.NotNull(a);
        Assert.NotNull(b);
        Assert.Equal(2, store.List().Count);
        Assert.Equal(Png, File.ReadAllBytes(src));
        Assert.Null(store.Import(Put("bad.png", Encoding.ASCII.GetBytes("text"))));
        Assert.Null(store.Import(_dir.File("missing.png")));
        Assert.Equal(2, store.List().Count);
    }

    [Trait("Req", "F7")]
    [Theory] // U-SG-04: 5 cm wide (141.73 pt), at most 3 cm (85.04 pt) high
    [InlineData(600, 200, 141.73, 47.24)]
    [InlineData(200, 600, 28.35, 85.04)]
    [InlineData(300, 300, 85.04, 85.04)]
    public void U_SG_04_default_size(int w, int h, double expectedW, double expectedH)
    {
        var (pw, ph) = SignatureSize.Default(w, h);
        Assert.Equal(expectedW, pw, 0.01);
        Assert.Equal(expectedH, ph, 0.01);
    }

    [Trait("Req", "S1")]
    [Fact] // the page never names a file: it cannot ask for an insertion, a flatten or a path
    public void Page_cannot_send_signature_or_flatten_requests_or_paths()
    {
        var v = new BridgeValidator("https://versopdf-1.invalid");
        const string src = "https://versopdf-1.invalid/pdfjs/web/viewer.html";
        Assert.True(v.Validate("{\"v\":1,\"type\":\"ready\",\"pdfjsVersion\":\"6.5.438\"}", src).Accepted);
        Assert.True(v.Validate("{\"v\":1,\"type\":\"loaded\",\"numPages\":1,\"fingerprint\":\"0123456789abcdef0123456789abcdef\"}", src).Accepted);
        foreach (var t in new[] { "insertSignature", "addSignature", "flatten", "flattenSaveAs", "openExternal" })
            Assert.False(v.Validate($"{{\"v\":1,\"type\":\"{t}\",\"url\":\"C:\\\\x.png\"}}", src).Accepted, t);
        v.BeginRequest(3);
        Assert.False(v.Validate("{\"v\":1,\"type\":\"signatureInserted\",\"requestId\":3,\"ok\":true,\"path\":\"C:\\\\x\"}", src).Accepted);
        Assert.True(v.Validate("{\"v\":1,\"type\":\"signatureInserted\",\"requestId\":3,\"ok\":true}", src).Accepted);
    }

    [Trait("Req", "S1")]
    [Fact] // U-SG-03 (server side): /signature/<id> serves only known ids with the right type
    public void Signature_route_serves_only_ids_the_host_issued()
    {
        var root = _dir.File("web");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "manifest.json"), "{\"version\":\"6.5.438\",\"files\":[]}");
        var server = new WebServer(root, 1, new VersoPdf.Documents.DocumentSnapshot(1, @"C:\a.pdf", [1], 1, DateTime.UtcNow, "x"))
        { SignatureResolver = id => id == "abc123" ? (Png, "image/png") : null };
        var ok = server.Handle(new WebRequest("GET", "https://versopdf-1.invalid/signature/abc123"));
        Assert.Equal(200, ok.StatusCode);
        Assert.Equal("image/png", ok.Headers["Content-Type"]);
        foreach (var bad in new[] { "/signature/other", "/signature/", "/signature/..%5Cx", "/signature/abc123/extra" })
            Assert.Equal(404, server.Handle(new WebRequest("GET", "https://versopdf-1.invalid" + bad)).StatusCode);
    }
}

// F10: everything is written under an injected registry root; the real keys are never touched.
public sealed class FileAssociationTests : IDisposable
{
    readonly string _root = @"Software\VersoPDF.Tests\" + Guid.NewGuid().ToString("N");
    public void Dispose() => TestRegistry.DeleteRoot(_root);
    const string Exe = "C:\\Program Files\\Pdf \u00e9 Reader\\VersoPDF.exe";

    object? Get(string key, string? name = null)
    {
        using var k = Registry.CurrentUser.OpenSubKey(_root + @"\" + key);
        return k?.GetValue(name);
    }

    FileAssociation New(IRegistryWriter? w = null, string? exe = null) => new(w ?? new RegistryWriter(_root), exe ?? Exe);

    List<string> Dump()
    {
        var all = new List<string>();
        void Walk(RegistryKey k, string p)
        {
            foreach (var n in k.GetValueNames()) all.Add($"{p}|{n}={k.GetValue(n)}");
            foreach (var s in k.GetSubKeyNames())
            {
                using var c = k.OpenSubKey(s)!;
                Walk(c, p + @"\" + s);
            }
        }
        using var root = Registry.CurrentUser.OpenSubKey(_root);
        if (root != null) Walk(root, "");
        return all.Order(StringComparer.Ordinal).ToList();
    }

    sealed class Spy : IRegistryWriter
    {
        public List<string> Keys { get; } = [];
        public void SetValue(string keyPath, string? name, string value) => Keys.Add(keyPath);
        public void DeleteValue(string keyPath, string name) => Keys.Add(keyPath);
        public void DeleteKeyTree(string keyPath) => Keys.Add(keyPath);
    }

    [Trait("Req", "F10")]
    [Fact] // U-FA-01, U-FA-03
    public void U_FA_01_03_registers_the_documented_keys_with_a_correctly_quoted_command()
    {
        var existed = Registry.CurrentUser.OpenSubKey(@"Software\Classes\VersoPDF.Document") != null; // a real install would make the next check meaningless
        New().Register();
        Assert.Equal("PDF Document", Get(@"Software\Classes\VersoPDF.Document"));
        Assert.Equal($"\"{Exe}\",0", Get(@"Software\Classes\VersoPDF.Document\DefaultIcon"));
        Assert.Equal($"\"{Exe}\" \"%1\"", Get(@"Software\Classes\VersoPDF.Document\shell\open\command"));
        Assert.NotNull(Get(@"Software\Classes\.pdf\OpenWithProgids", "VersoPDF.Document"));
        Assert.NotNull(Get(@"Software\Classes\Applications\VersoPDF.exe\SupportedTypes", ".pdf"));
        Assert.Equal("VersoPDF.Document", Get(@"Software\VersoPDF\Capabilities\FileAssociations", ".pdf"));
        Assert.NotNull(Get(@"Software\VersoPDF\Capabilities", "ApplicationName"));
        Assert.NotNull(Get(@"Software\VersoPDF\Capabilities", "ApplicationDescription"));
        Assert.Equal(@"Software\VersoPDF\Capabilities", Get(@"Software\RegisteredApplications", "VersoPDF"));
        if (!existed) Assert.Null(Registry.CurrentUser.OpenSubKey(@"Software\Classes\VersoPDF.Document")); // nothing leaked outside the test root
    }

    [Trait("Req", "F10")]
    [Fact] // U-FA-02
    public void U_FA_02_registering_twice_gives_the_same_state()
    {
        New().Register();
        var first = Dump();
        New().Register();
        Assert.Equal(first, Dump());
    }

    [Trait("Req", "F10")]
    [Fact] // U-FA-04 (every write goes through the injected writer, under HKCU "Software\")
    public void U_FA_04_all_writes_stay_under_hkcu_software_and_use_relative_paths()
    {
        var spy = new Spy();
        New(spy).Register();
        New(spy).Unregister();
        Assert.NotEmpty(spy.Keys);
        Assert.All(spy.Keys, k =>
        {
            Assert.StartsWith(@"Software\", k, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("HKEY_", k, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("..", k, StringComparison.Ordinal);
        });
    }

    [Trait("Req", "F10")]
    [Fact] // U-FA-05
    public void U_FA_05_unregister_removes_only_our_entries()
    {
        using (var k = Registry.CurrentUser.CreateSubKey(_root + @"\Software\Classes\.pdf\OpenWithProgids")) k.SetValue("Foreign.App", "");
        New().Register();
        New().Unregister();
        Assert.NotNull(Get(@"Software\Classes\.pdf\OpenWithProgids", "Foreign.App"));
        Assert.Null(Get(@"Software\Classes\.pdf\OpenWithProgids", "VersoPDF.Document"));
        Assert.DoesNotContain(Dump(), l => l.Contains("VersoPDF", StringComparison.Ordinal));
    }
}

// Hostile text and sizes (DisplayText.Sanitize, FlattenVerifier).
public class FlattenHostileInputTests
{
    [Trait("Req", "S5")]
    [Fact] // U-FV-04 (astral format characters, line separators, combining floods, quotes)
    public void U_FV_04_sanitize_handles_astral_format_chars_separators_combining_floods_and_quotes()
    {
        var clean = DisplayText.Sanitize("a\U000E0001b\U000E0041c\U0001D173d" + (char)0x2028 + "e" + (char)0x2029 + "f say \"hi\" x" + new string((char)0x301, 500));
        Assert.DoesNotContain(clean.EnumerateRunes(), r => System.Text.Rune.GetUnicodeCategory(r) == UnicodeCategory.Format);
        Assert.DoesNotContain((char)0x2028, clean);
        Assert.DoesNotContain((char)0x2029, clean);
        Assert.DoesNotContain('"', clean);
        Assert.True(DisplayText.Sanitize("e" + new string((char)0x301, 500)).Length <= 250);
    }

    [Trait("Req", "F6")]
    [Fact] // U-FV-02: an emoji is one character, never a lone surrogate or U+FFFD
    public void U_FV_02_emoji_is_reported_as_one_character()
    {
        var r = FlattenVerifier.NonWinAnsiChars("ok \U0001F600");
        Assert.Equal("\U0001F600", r);
        Assert.DoesNotContain('�', r);
    }

    [Trait("Req", "S5")]
    [Fact] // U-FV-05: 250,000 annotation references on one page: fast, bounded
    public void U_FV_05_huge_annotation_list_completes_quickly_with_a_bounded_item_count()
    {
        var refs = string.Join(",", Enumerable.Repeat("\"10 0 R\"", 250_000));
        var json = "{\"version\":2,\"pages\":[{\"object\":\"3 0 R\",\"pageposfrom1\":1}],\"qpdf\":[{\"jsonversion\":2},{\"obj:3 0 R\":{\"value\":{\"/Type\":\"/Page\",\"/Annots\":[" + refs
            + "]}},\"obj:10 0 R\":{\"value\":{\"/Type\":\"/Annot\",\"/Subtype\":\"/Square\"}}}]}";
        Assert.True(json.Length < 16 << 20);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = FlattenVerifier.Analyze(new MemoryStream(Encoding.UTF8.GetBytes(json)));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), sw.Elapsed.ToString());
        Assert.True(r.Possible);
        Assert.InRange(r.Items.Count, 1, 1000);
    }
}
