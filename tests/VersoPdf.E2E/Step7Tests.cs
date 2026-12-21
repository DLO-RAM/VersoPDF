using System.Diagnostics;
using System.Drawing;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Xunit;

namespace VersoPdf.E2E;

// F12 to F17 (with F5, S1, S6). Test-mode contract (control pipe):
//   state.browserSettings.allowExternalDrop ; state.prompts[i] gains folder (string|null) and purpose (FileDialogPurpose name|null) ;
//   state.recentFiles = [path] ; state.fileMenu = [{id, text, shortcut, enabled}] for open, recent, save, saveAs, flatten, closeTab, exit (separators omitted) ;
//   state.window.icon.matchesAppIcon ; state.tabs[i].banner also none|saveNotCleaned|saveIncremental ;
//   commands: menu {id} (id = open|recent:<i>|clearRecent|save|saveAs|flatten|closeTab|exit), dismissBanner {index} ;
//   option --qpdf-dir=<folder> (test DLL only) replaces <app>\qpdf. Prompt kinds: saveFile/openFile/imageFile (text, folder, purpose), recentMissing (info),
//   error (text contains "is not a PDF file" for a refused drop), confirmClose.
internal static partial class RawPdf
{
    public static int Images(string path) => ImageRegex().Count(Encoding.Latin1.GetString(File.ReadAllBytes(path)));
    public static int Stamps(string path) => StampRegex().Count(Encoding.Latin1.GetString(File.ReadAllBytes(path)));
    public static int Revisions(string path) => Regex.Count(Encoding.Latin1.GetString(File.ReadAllBytes(path)), "startxref");

    [GeneratedRegex(@"/Subtype\s*/Image\b")]
    private static partial Regex ImageRegex();

    [GeneratedRegex(@"/Subtype\s*/Stamp\b")]
    private static partial Regex StampRegex();
}

internal static class Step7Files
{
    // RGBA PNG with a transparent background and an opaque diagonal band (a real soft mask in the PDF).
    public static byte[] TransparentPng(int width, int height)
    {
        var raw = new byte[(width * 4 + 1) * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var o = y * (width * 4 + 1) + 1 + x * 4;
                if (Math.Abs(x - y * width / height) < 12)
                {
                    raw[o] = 0xCC;
                    raw[o + 1] = 0x22;
                    raw[o + 2] = 0x00;
                    raw[o + 3] = 0xFF;
                }
            }
        }
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8;
        ihdr[9] = 6; // RGBA
        Chunk(png, "IHDR", ihdr);
        using var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Optimal, leaveOpen: true)) zs.Write(raw);
        Chunk(png, "IDAT", z.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    static void Chunk(Stream s, string type, byte[] data)
    {
        var length = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        s.Write(length);
        var body = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        s.Write(body);
        var crc = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(body));
        s.Write(crc);
    }

    static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    // n blank pages of 612 x 792, each with a text marker "Page i"; catalogEntries are added to the catalog (F23: /PageLabels).
    public static byte[] Pages(int n, string catalogEntries = "")
    {
        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        void Obj(string body)
        {
            offsets.Add(sb.Length);
            sb.Append(offsets.Count).Append(" 0 obj\n").Append(body).Append("\nendobj\n");
        }
        Obj($"<< /Type /Catalog /Pages 2 0 R {catalogEntries}>>");
        Obj($"<< /Type /Pages /Kids [{string.Join(' ', Enumerable.Range(0, n).Select(i => $"{4 + 2 * i} 0 R"))}] /Count {n} >>");
        Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        for (var i = 0; i < n; i++)
        {
            Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents {5 + 2 * i} 0 R /Resources << /Font << /F1 3 0 R >> >> >>");
            var content = $"BT /F1 24 Tf 72 700 Td (Page {i + 1}) Tj ET";
            Obj($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        }
        var xref = sb.Length;
        sb.Append("xref\n0 ").Append(offsets.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append(o.ToString("D10")).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(offsets.Count + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }
}

internal static class S7
{
    public static IEnumerable<JsonElement> Prompts(JsonElement state, string kind) =>
        state.GetProperty("prompts").EnumerateArray().Where(p => p.GetProperty("kind").GetString() == kind);

    public static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static async Task<JsonElement> WaitPromptsAsync(AppHost app, string kind, int count) =>
        await app.WaitForStateAsync(s => Prompts(s, kind).Count() >= count, $"{count} prompt(s) of kind {kind}");

    public static async Task WaitTabsAsync(AppHost app, int count) =>
        await app.WaitForStateAsync(s => s.GetProperty("tabs").GetArrayLength() == count && s.GetProperty("tabs").EnumerateArray().All(t => t.GetProperty("state").GetString() == "Ready"), $"{count} ready tab(s)");

    public static string[] Recent(JsonElement state) => [.. state.GetProperty("recentFiles").EnumerateArray().Select(e => e.GetString()!)];

    public static async Task<IPage> TabPageAsync(AppHost app, int tab)
    {
        var origin = (await app.GetStateAsync()).GetProperty("tabs")[tab].GetProperty("origin").GetString()!;
        return await app.GetPageByOriginAsync(origin);
    }

    // A real drag-and-drop of files onto the middle of the document (CDP Input.dispatchDragEvent with data.files, S1).
    public static Task DropAsync(IPage page, params string[] files) => DropWithItemsAsync(page, null, files);

    // items: extra non-file drag items, e.g. { mimeType = "text/uri-list", data = "https://example.com/" }.
    public static async Task DropWithItemsAsync(IPage page, object[]? items, params string[] files)
    {
        var box = await page.Locator("#viewerContainer").BoundingBoxAsync();
        Assert.NotNull(box);
        var x = box!.X + box.Width / 2;
        var y = box.Y + box.Height / 2;
        var cdp = await page.Context.NewCDPSessionAsync(page);
        try
        {
            foreach (var type in new[] { "dragEnter", "dragOver", "drop" })
            {
                await cdp.SendAsync("Input.dispatchDragEvent", new Dictionary<string, object>
                {
                    ["type"] = type,
                    ["x"] = x,
                    ["y"] = y,
                    ["data"] = new Dictionary<string, object> { ["items"] = items ?? Array.Empty<object>(), ["files"] = files, ["dragOperationsMask"] = 1 },
                });
            }
        }
        finally
        {
            await cdp.DetachAsync();
        }
    }

    public static string Banner(JsonElement state, int tab = 0) => state.GetProperty("tabs")[tab].GetProperty("banner").GetString()!;

    public static int PageObjects(string pdf) => Qpdf.Dictionaries(pdf).Count(d => Qpdf.Str(d, "/Type") == "/Page");

    // Adds the host signature image (a transparent PNG) and inserts it on page 1, then saves (the same calls as E-F7-01).
    public static async Task InsertAndSaveSignatureAsync(AppHost app, string png)
    {
        await app.AnswerNextPromptAsync(png);
        await app.CommandAsync("addSignature");
        await app.WaitForStateAsync(x => x.GetProperty("signatures").GetArrayLength() == 1, "signature listed");
        await app.CommandAsync("insertSignature", new { index = 0 });
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
    }

    // Image tool on, click the stamp, Delete: the host sees the tab modified again.
    public static async Task DeleteSignatureAsync(AppHost app, IPage page)
    {
        await AppHost.WaitFirstCanvasAsync(page);
        await page.EvaluateAsync("PDFViewerApplication.eventBus.dispatch('switchannotationeditormode', { source: null, mode: 13 })");
        var stamp = page.Locator(".stampEditor").First;
        await stamp.WaitForAsync(new() { Timeout = 20_000 });
        await stamp.ClickAsync();
        await page.Keyboard.PressAsync("Delete");
        await page.WaitForFunctionAsync("() => document.querySelectorAll('.stampEditor').length === 0");
        await page.EvaluateAsync("PDFViewerApplication.eventBus.dispatch('switchannotationeditormode', { source: null, mode: 0 })");
        await Edit.WaitDirtyAsync(app, true);
    }
}

// F12: a PDF dropped anywhere in the window opens in a tab; pdf.js never replaces the tab's document (S1).
public class DropTests
{
    [Trait("Req", "F12")]
    [Fact(Timeout = 180_000)] // E-F12-01
    public async Task E_F12_01_a_pdf_dropped_on_the_document_opens_in_a_new_tab_and_leaves_the_tab_alone()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf");
        var b = files.Pdf("b.pdf", "three-pages.pdf");
        await using var app = await AppHost.LaunchAsync([a]);
        var before = (await app.WaitForTabAsync("Ready")).GetProperty("tabs")[0];
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        await page.EvaluateAsync("() => { window.__marker = 'A'; window.__loads = 0; PDFViewerApplication.eventBus.on('documentloaded', () => window.__loads++); }");

        await S7.DropAsync(page, b);

        var s = await app.WaitForStateAsync(x => x.GetProperty("tabs").GetArrayLength() == 2 && x.GetProperty("activeTab").GetInt32() == 1
            && x.GetProperty("tabs").EnumerateArray().All(t => t.GetProperty("state").GetString() == "Ready"), "b.pdf in a new active tab");
        Assert.Equal(b, s.GetProperty("tabs")[1].GetProperty("path").GetString(), ignoreCase: true);
        var after = s.GetProperty("tabs")[0];
        Assert.Equal(before.GetProperty("fingerprint").GetString(), after.GetProperty("fingerprint").GetString());
        Assert.Equal(before.GetProperty("numPages").GetInt32(), after.GetProperty("numPages").GetInt32());
        Assert.Equal(0, after.GetProperty("reloads").GetInt32());
        Assert.Equal(before.GetProperty("rejectedMessages").GetInt32(), after.GetProperty("rejectedMessages").GetInt32());
        Assert.Equal("A", await page.EvaluateAsync<string>("window.__marker"));
        Assert.Equal(0, await page.EvaluateAsync<int>("window.__loads"));
        Assert.Equal(before.GetProperty("fingerprint").GetString(), await page.EvaluateAsync<string>("PDFViewerApplication.pdfDocument.fingerprints[0]"));
    }

    [Trait("Req", "F12")]
    [Fact(Timeout = 180_000)] // E-F12-02 (several files)
    public async Task E_F12_02_two_pdfs_and_a_text_file_give_two_tabs_and_an_error()
    {
        using var files = new TempFiles();
        var c = files.Pdf("c.pdf");
        var d = files.Pdf("d.pdf");
        var e = Path.Combine(files.Dir, "e.txt");
        File.WriteAllText(e, "hello");
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);

        await S7.DropAsync(page, c, d, e);

        var s = await app.WaitForStateAsync(x => x.GetProperty("tabs").GetArrayLength() == 3
            && S7.Prompts(x, "error").Any(p => p.GetProperty("text").GetString()!.Contains("is not a PDF file", StringComparison.Ordinal)), "two tabs and the refusal of e.txt");
        Assert.Equal([c, d], s.GetProperty("tabs").EnumerateArray().Skip(1).Select(t => t.GetProperty("path").GetString()!).ToArray(), StringComparer.OrdinalIgnoreCase);
    }

    [Trait("Req", "F12")]
    [Fact(Timeout = 180_000)] // E-F12-02 (image only): pdf.js keeps its own behaviour, F4
    public async Task E_F12_02_a_png_dropped_alone_becomes_an_image_annotation_not_a_tab()
    {
        using var files = new TempFiles();
        var png = Path.Combine(files.Dir, "pic.png");
        File.WriteAllBytes(png, Step7Files.TransparentPng(60, 30));
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);

        await S7.DropAsync(page, png);

        await page.Locator(".stampEditor").First.WaitForAsync(new() { Timeout = 20_000 });
        await Edit.WaitDirtyAsync(app, true);
        Assert.Equal(1, (await app.GetStateAsync()).GetProperty("tabs").GetArrayLength());
    }

    [Trait("Req", "S1")]
    [Fact(Timeout = 180_000)] // E-F12-03: only real files reach the host, and only with filesDropped
    public async Task E_F12_03_forged_file_objects_and_forged_messages_do_not_open_anything()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        var s0 = await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        var rejected = s0.GetProperty("tabs")[0].GetProperty("rejectedMessages").GetInt32();

        var error = await page.EvaluateAsync<string>(@"() => { try {
            chrome.webview.postMessageWithAdditionalObjects({ v: 1, type: 'filesDropped' }, [new File(['x'], 'x.pdf', { type: 'application/pdf' })]);
            return 'no error'; } catch (e) { return String(e); } }");
        Assert.Contains("not a file on the disk", error);
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        Assert.Equal(1, (await app.GetStateAsync()).GetProperty("tabs").GetArrayLength());

        await page.EvaluateAsync("() => chrome.webview.postMessage({ v: 1, type: 'filesDropped' })");
        await app.WaitForStateAsync(x => x.GetProperty("tabs")[0].GetProperty("rejectedMessages").GetInt32() == rejected + 1, "a filesDropped without a file object is rejected");
        await page.EvaluateAsync(@"() => chrome.webview.postMessage({ v: 1, type: 'filesDropped', path: 'C:\\Windows\\win.ini' })");
        var s = await app.WaitForStateAsync(x => x.GetProperty("tabs")[0].GetProperty("rejectedMessages").GetInt32() == rejected + 2, "a filesDropped with a path is rejected");
        Assert.Equal(1, s.GetProperty("tabs").GetArrayLength());
    }

    [Trait("Req", "F12")]
    [Fact(Timeout = 180_000)] // E-F12-04 (replaces E-S2-04: the requirement changed)
    public async Task E_F12_04_external_drop_is_enabled_on_the_web_view()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        var s = await app.WaitForTabAsync("Ready");
        Assert.True(s.GetProperty("browserSettings").GetProperty("allowExternalDrop").GetBoolean());
    }

    [Trait("Req", "F12")]
    [Fact(Timeout = 180_000)] // E-F12-05
    public async Task E_F12_05_dropping_a_file_that_is_already_open_activates_its_tab()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf");
        var b = files.Pdf("b.pdf");
        await using var app = await AppHost.LaunchAsync([a]);
        Assert.True(app.StartClient(b).WaitForExit(10_000));
        await app.WaitForTabAsync("Ready", 2);
        await app.CommandAsync("activateTab", new { index = 1 });
        var page = await S7.TabPageAsync(app, 1);
        await AppHost.WaitFirstCanvasAsync(page);

        await S7.DropAsync(page, a);

        var s = await app.WaitForStateAsync(x => x.GetProperty("activeTab").GetInt32() == 0, "tab a activated");
        Assert.Equal(2, s.GetProperty("tabs").GetArrayLength());
    }
}

// F13: dialog folders and names (the real dialogs cannot be shown; only the request is observable).
public class DialogFolderTests
{
    [Trait("Req", "F13")]
    [Fact(Timeout = 180_000)] // E-F13-01
    public async Task E_F13_01_dialogs_start_in_the_documents_folder_and_the_signature_picker_is_separate()
    {
        using var files = new TempFiles();
        using var other = new TempFiles();
        var doc = files.Pdf("doc.pdf");
        var png = Path.Combine(other.Dir, "sig.png");
        File.WriteAllBytes(png, Step7Files.TransparentPng(60, 30));
        await using var app = await AppHost.LaunchAsync([doc]);
        await app.WaitForTabAsync("Ready");

        await app.CommandAsync("saveAs");
        var save = S7.Prompts(await S7.WaitPromptsAsync(app, "saveFile", 1), "saveFile").Last();
        Assert.Equal(files.Dir, S7.Str(save, "folder"), ignoreCase: true);
        Assert.Equal("doc.pdf", S7.Str(save, "text"));
        Assert.Equal("PdfSave", S7.Str(save, "purpose"));

        await app.CommandAsync("flatten");
        var flatten = S7.Prompts(await S7.WaitPromptsAsync(app, "saveFile", 2), "saveFile").Last();
        Assert.Equal(files.Dir, S7.Str(flatten, "folder"), ignoreCase: true);
        Assert.Equal("doc (flattened).pdf", S7.Str(flatten, "text"));

        await app.CommandAsync("open");
        var open = S7.Prompts(await S7.WaitPromptsAsync(app, "openFile", 1), "openFile").Last();
        Assert.Equal(files.Dir, S7.Str(open, "folder"), ignoreCase: true);
        Assert.Equal("PdfOpen", S7.Str(open, "purpose"));

        await app.AnswerNextPromptAsync(png);
        await app.CommandAsync("addSignature");
        var image = S7.Prompts(await S7.WaitPromptsAsync(app, "imageFile", 1), "imageFile").Last();
        Assert.Equal("SignatureImage", S7.Str(image, "purpose"));
        Assert.Null(S7.Str(image, "folder"));
        await app.WaitForStateAsync(x => x.GetProperty("signatures").GetArrayLength() == 1, "signature listed");

        await app.CommandAsync("saveAs");
        var again = S7.Prompts(await S7.WaitPromptsAsync(app, "saveFile", 3), "saveFile").Last();
        Assert.Equal(files.Dir, S7.Str(again, "folder"), ignoreCase: true);

        await app.CommandAsync("closeTab");
        await app.WaitForStateAsync(x => x.GetProperty("tabs").GetArrayLength() == 0, "no tab");
        await app.CommandAsync("open");
        var none = S7.Prompts(await S7.WaitPromptsAsync(app, "openFile", 2), "openFile").Last();
        Assert.Null(S7.Str(none, "folder"));
    }
}

// F14: nothing deleted stays hidden in the saved file. Oracle: raw bytes of the file as saved.
public class CleanSaveTests
{
    static async Task RunScenarioAsync(bool reopen)
    {
        using var files = new TempFiles();
        var doc = files.Pdf("doc.pdf");
        var png = Path.Combine(files.Dir, "sig.png");
        File.WriteAllBytes(png, Step7Files.TransparentPng(600, 200));
        var baseline = RawPdf.Images(doc);
        await using var app = await AppHost.LaunchAsync([doc]);
        await app.WaitForTabAsync("Ready");

        await S7.InsertAndSaveSignatureAsync(app, png);
        Assert.Equal(baseline + 2, RawPdf.Images(doc)); // positive control: image + /SMask
        Assert.Equal(1, RawPdf.Stamps(doc));
        Assert.Equal(1, RawPdf.Revisions(doc));
        Assert.Equal("none", S7.Banner(await app.GetStateAsync()));

        if (reopen)
        {
            await app.CommandAsync("closeTab");
            await app.WaitForStateAsync(x => x.GetProperty("tabs").GetArrayLength() == 0, "tab closed");
            await app.AnswerNextPromptAsync(doc);
            await app.CommandAsync("open");
            await app.WaitForTabAsync("Ready");
        }
        var page = await S7.TabPageAsync(app, 0);
        await S7.DeleteSignatureAsync(app, page);
        await Edit.SaveCleanAsync(app);

        Assert.Equal(baseline, RawPdf.Images(doc));
        Assert.Equal(0, RawPdf.Stamps(doc));
        Assert.Equal(1, RawPdf.Revisions(doc));
        Qpdf.Check(doc);
        Assert.Equal(1, S7.PageObjects(doc));
        Assert.Equal("none", S7.Banner(await app.GetStateAsync()));
    }

    [Trait("Req", "F14")]
    [Fact(Timeout = 240_000)] // E-F14-01: the reported scenario (save, close, reopen, delete, save)
    public Task E_F14_01_a_signature_deleted_after_reopening_leaves_no_image_in_the_file() => RunScenarioAsync(reopen: true);

    [Trait("Req", "F14")]
    [Fact(Timeout = 240_000)] // E-F14-02: same session
    public Task E_F14_02_a_signature_deleted_in_the_same_session_leaves_no_image_in_the_file() => RunScenarioAsync(reopen: false);

    [Trait("Req", "F14")]
    [Fact(Timeout = 240_000)] // E-F14-03: signed files keep incremental updates and the user is told once
    public async Task E_F14_03_a_signed_file_is_saved_incrementally_with_a_notice_shown_once()
    {
        using var files = new TempFiles();
        var doc = files.Pdf("signed.pdf", "signed-fake.pdf");
        var original = File.ReadAllBytes(doc);
        var revisions = RawPdf.Revisions(doc);
        await using var app = await AppHost.LaunchAsync([doc]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();

        await Edit.WaitPageFreeAsync(app, page);
        await Edit.FreeTextAsync(page, "Added after signing");
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        var saved = File.ReadAllBytes(doc);
        Assert.True(saved.Length > original.Length);
        Assert.Equal(original, saved[..original.Length]);
        Assert.Equal(revisions + 1, RawPdf.Revisions(doc));
        Assert.Equal("saveIncremental", S7.Banner(await app.GetStateAsync()));

        await app.CommandAsync("dismissBanner", new { index = 0 });
        await app.WaitForStateAsync(x => S7.Banner(x) == "none", "banner dismissed");
        await Edit.WaitPageFreeAsync(app, page);                                                  // the save made the page busy until its policy
        await Edit.FreeTextAsync(page, "Second text", dx: 200, dy: 300);
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        Assert.Equal("none", S7.Banner(await app.GetStateAsync()));
    }

    [Trait("Req", "F14")]
    [Fact(Timeout = 240_000)] // E-F14-04: when cleaning is impossible the save still succeeds
    public async Task E_F14_04_a_save_succeeds_with_a_notice_when_qpdf_is_unavailable()
    {
        using var files = new TempFiles();
        var empty = Path.Combine(files.Dir, "no-qpdf");
        Directory.CreateDirectory(empty);
        var doc = files.Pdf("doc.pdf");
        await using var app = await AppHost.LaunchAsync([doc], extraArgs: [$"--qpdf-dir={empty}"]);
        await app.WaitForTabAsync("Ready");

        await Edit.FreeTextAsync(await app.GetPageAsync(), "Kept as pdf.js wrote it");
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);

        Assert.Equal(2, RawPdf.Revisions(doc)); // the original plus pdf.js's incremental update
        Qpdf.Check(doc);
        Assert.Contains("Kept as pdf.js wrote it", Qpdf.Text(Assert.Single(Qpdf.Annotations(doc, "FreeText")), "/Contents"));
        var s = await app.GetStateAsync();
        Assert.Equal("saveNotCleaned", S7.Banner(s));
        Assert.False(s.GetProperty("tabs")[0].GetProperty("dirty").GetBoolean());
    }
}

// F15: File menu and recent files.
public class FileMenuTests
{
    // The ribbon's File menu (F29): the recent files are beside these, with "Clear".
    static readonly string[] Ids = ["open", "reload", "save", "saveAs", "flatten", "print", "properties", "closeTab", "restoreSession", "register", "unregister", "about", "exit", "clearRecent"];

    static JsonElement Item(JsonElement state, string id) => state.GetProperty("fileMenu").EnumerateArray().First(i => i.GetProperty("id").GetString() == id);

    [Trait("Req", "F15")]
    [Fact(Timeout = 180_000)] // E-F15-01
    public async Task E_F15_01_menu_items_shortcuts_and_enabled_state()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([]);
        var empty = await app.WaitForStateAsync(s => s.GetProperty("windowCount").GetInt32() == 1, "window");
        Assert.Equal(Ids, empty.GetProperty("fileMenu").EnumerateArray().Select(i => i.GetProperty("id").GetString()!).ToArray());
        foreach (var id in new[] { "reload", "save", "saveAs", "flatten", "print", "properties", "closeTab", "clearRecent" }) Assert.False(Item(empty, id).GetProperty("enabled").GetBoolean(), id);
        foreach (var id in new[] { "open", "exit", "restoreSession", "register", "unregister", "about" }) Assert.True(Item(empty, id).GetProperty("enabled").GetBoolean(), id);
        Assert.Equal("Ctrl+O", S7.Str(Item(empty, "open"), "shortcut"));
        Assert.Equal("F5", S7.Str(Item(empty, "reload"), "shortcut")); // F30
        Assert.Equal("Ctrl+S", S7.Str(Item(empty, "save"), "shortcut"));
        Assert.Equal("Ctrl+Shift+S", S7.Str(Item(empty, "saveAs"), "shortcut"));
        Assert.Equal("Ctrl+W", S7.Str(Item(empty, "closeTab"), "shortcut"));
        Assert.True(string.IsNullOrEmpty(S7.Str(Item(empty, "flatten"), "shortcut")));
        Assert.True(string.IsNullOrEmpty(S7.Str(Item(empty, "exit"), "shortcut")));

        await app.AnswerNextPromptAsync(files.Pdf("a.pdf"));
        await app.CommandAsync("open");
        var open = await app.WaitForStateAsync(s => S9.TabCount(s) == 1 && Item(s, "saveAs").GetProperty("enabled").GetBoolean(), "a document's commands");
        foreach (var id in Ids.Except(["save"])) Assert.True(Item(open, id).GetProperty("enabled").GetBoolean(), id);
        Assert.False(Item(open, "save").GetProperty("enabled").GetBoolean()); // nothing to save yet
    }

    [Trait("Req", "F15")]
    [Fact(Timeout = 180_000)] // E-F15-02
    public async Task E_F15_02_menu_items_have_the_effect_of_the_existing_commands()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf");
        var b = files.Pdf("b.pdf");
        await using var app = await AppHost.LaunchAsync([a]);
        await app.WaitForTabAsync("Ready");

        await app.AnswerNextPromptAsync(b);
        await app.CommandAsync("menu", new { id = "open" });
        await app.WaitForTabAsync("Ready", 2);

        await app.WaitForStateAsync(s => Item(s, "saveAs").GetProperty("enabled").GetBoolean(), "a document's commands"); // once the page says what it shows (F29)
        await app.CommandAsync("menu", new { id = "saveAs" });
        Assert.Equal("b.pdf", S7.Str(S7.Prompts(await S7.WaitPromptsAsync(app, "saveFile", 1), "saveFile").Last(), "text"));
        await app.CommandAsync("menu", new { id = "flatten" });
        Assert.Equal("b (flattened).pdf", S7.Str(S7.Prompts(await S7.WaitPromptsAsync(app, "saveFile", 2), "saveFile").Last(), "text"));

        await app.CommandAsync("menu", new { id = "closeTab" });
        var s = await app.WaitForStateAsync(x => x.GetProperty("tabs").GetArrayLength() == 1, "tab closed");
        Assert.Equal(a, s.GetProperty("tabs")[0].GetProperty("path").GetString(), ignoreCase: true);

        await Edit.FreeTextAsync(await app.GetPageAsync(), "unsaved");
        await Edit.WaitDirtyAsync(app, true);
        await app.CommandAsync("menu", new { id = "exit" });
        await S7.WaitPromptsAsync(app, "confirmClose", 1); // answered Cancel: the window stays
        Assert.False(app.Process.HasExited);
    }

    [Trait("Req", "F15")]
    [Fact(Timeout = 240_000)] // E-F15-03 (order, duplicates, limit)
    public async Task E_F15_03_recent_files_are_ordered_unique_and_limited_to_ten()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf");
        var b = files.Pdf("b.pdf");
        var c = files.Pdf("c.pdf");
        await using var app = await AppHost.LaunchAsync([a, b, c]);
        var s = await app.WaitForTabAsync("Ready", 3);
        Assert.Equal([c, b, a], S7.Recent(s), StringComparer.OrdinalIgnoreCase);

        await app.AnswerNextPromptAsync(a);
        await app.CommandAsync("open");
        s = await app.WaitForStateAsync(x => S7.Recent(x).Length == 3 && string.Equals(S7.Recent(x)[0], a, StringComparison.OrdinalIgnoreCase), "a most recent");
        Assert.Equal([a, c, b], S7.Recent(s), StringComparer.OrdinalIgnoreCase);

        var more = Enumerable.Range(0, 9).Select(i => files.Pdf($"m{i}.pdf")).ToArray();
        Assert.True(app.StartClient(more).WaitForExit(30_000));
        s = await app.WaitForTabAsync("Ready", 12);
        var recent = S7.Recent(s);
        Assert.Equal(10, recent.Length);
        Assert.Equal(more[^1], recent[0], ignoreCase: true);
    }

    [Trait("Req", "F15")]
    [Fact(Timeout = 240_000)] // E-F15-03 (missing file)
    public async Task E_F15_03_a_missing_recent_file_is_reported_and_removed()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf");
        var b = files.Pdf("b.pdf");
        await using var app = await AppHost.LaunchAsync([a, b]);
        await app.WaitForTabAsync("Ready", 2);
        await app.CommandAsync("closeTab", new { index = 1 });
        await app.WaitForStateAsync(x => x.GetProperty("tabs").GetArrayLength() == 1, "b closed");
        File.Delete(b);

        var index = Array.FindIndex(S7.Recent(await app.GetStateAsync()), p => string.Equals(p, b, StringComparison.OrdinalIgnoreCase));
        Assert.True(index >= 0, "b is in the recent list before its removal");
        await app.CommandAsync("menu", new { id = $"recent:{index}" });

        var s = await app.WaitForStateAsync(x => S7.Prompts(x, "recentMissing").Any(), "recentMissing notice");
        Assert.Contains("b.pdf", S7.Prompts(s, "recentMissing").First().GetProperty("text").GetString());
        Assert.DoesNotContain(S7.Recent(s), p => string.Equals(p, b, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, s.GetProperty("tabs").GetArrayLength());
        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(app.DataRoot, "settings.json")));
        Assert.DoesNotContain(settings.RootElement.GetProperty("recentFiles").EnumerateArray(), e => string.Equals(e.GetString(), b, StringComparison.OrdinalIgnoreCase));
    }

    [Trait("Req", "F15")]
    [Fact(Timeout = 240_000)] // E-F15-03 (clear, restore on relaunch)
    public async Task E_F15_03_the_list_survives_a_relaunch_and_can_be_cleared()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf");
        var b = files.Pdf("b.pdf");
        var root = Path.Combine(Path.GetTempPath(), "versopdf-e2e-recent-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (var first = await AppHost.LaunchAsync([a, b], dataRoot: root))
            {
                await first.WaitForTabAsync("Ready", 2);
            }
            await using var second = await AppHost.LaunchAsync([], dataRoot: root);
            var s = await second.WaitForStateAsync(x => x.GetProperty("windowCount").GetInt32() == 1, "window");
            Assert.Equal([b, a], S7.Recent(s), StringComparer.OrdinalIgnoreCase);

            await second.CommandAsync("menu", new { id = "clearRecent" });
            s = await second.WaitForStateAsync(x => S7.Recent(x).Length == 0, "list cleared");
            using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "settings.json")));
            Assert.Equal(0, settings.RootElement.GetProperty("recentFiles").GetArrayLength());
        }
        finally
        {
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException) { }
        }
    }

    [Trait("Req", "F15")]
    [Fact(Timeout = 180_000)] // E-F15-03 (settings.json prepared by hand)
    public async Task E_F15_03_invalid_entries_in_settings_are_filtered()
    {
        using var files = new TempFiles();
        var valid = Path.Combine(files.Dir, "kept.pdf");
        var json = JsonSerializer.Serialize(new { recentFiles = new object[] { 5, new { a = 1 }, "relative.pdf", @"\\?\C:\x.pdf", "C:\\ctl\u0007.pdf", valid, valid.ToUpperInvariant() } });
        await using var app = await AppHost.LaunchAsync([], prepareDataRoot: dir => File.WriteAllText(Path.Combine(dir, "settings.json"), json));
        var s = await app.WaitForStateAsync(x => x.GetProperty("windowCount").GetInt32() == 1, "window");
        Assert.Equal([valid], S7.Recent(s), StringComparer.OrdinalIgnoreCase);
    }
}

// F16: application icon.
public class IconTests
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string file, int index, IntPtr[] large, IntPtr[] small, uint count);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    static int BluePixels(IntPtr handle)
    {
        using var icon = Icon.FromHandle(handle);
        using var bitmap = icon.ToBitmap();
        var count = 0;
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                var p = bitmap.GetPixel(x, y);
                if (p.A > 200 && Math.Abs(p.R - 0x1F) < 28 && Math.Abs(p.G - 0x57) < 28 && Math.Abs(p.B - 0x9E) < 28) count++;
            }
        }
        return count;
    }

    [Trait("Req", "F16")]
    [Fact(Timeout = 180_000)] // E-F16-01
    public async Task E_F16_01_the_exe_carries_the_icon_and_the_window_uses_it()
    {
        var large = new IntPtr[1];
        var small = new IntPtr[1];
        Assert.True(ExtractIconExW(Paths.Exe("e2e-app"), 0, large, small, 1) >= 1, "no icon in the exe");
        try
        {
            Assert.True(BluePixels(large[0]) >= 10, "large icon does not have the blue band");
            Assert.True(BluePixels(small[0]) >= 10, "small icon does not have the blue band");
        }
        finally
        {
            DestroyIcon(large[0]);
            DestroyIcon(small[0]);
        }
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        var s = await app.WaitForTabAsync("Ready");
        Assert.True(s.GetProperty("window").GetProperty("icon").GetProperty("matchesAppIcon").GetBoolean());
    }
}

// F17: wheel in "page by page" scroll mode (settings: scrollMode 3).
public class WheelTests
{
    static Task<AppHost> LaunchAsync(string pdf, int scrollMode) =>
        AppHost.LaunchAsync([pdf], prepareDataRoot: dir =>
            File.WriteAllText(Path.Combine(dir, "settings.json"), $"{{\"preferences\":{{\"scrollMode\":{scrollMode},\"defaultZoom\":\"page-fit\"}}}}"));

    // [page, scrollTop, max scrollTop, scale %]
    static Task<double[]> ViewAsync(IPage page) => page.EvaluateAsync<double[]>(
        "() => { const c = document.getElementById('viewerContainer'); return [PDFViewerApplication.page, c.scrollTop, c.scrollHeight - c.clientHeight, PDFViewerApplication.pdfViewer.currentScale * 100]; }");

    static async Task<IPage> ReadyPageAsync(AppHost app, int scrollMode)
    {
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        await page.WaitForFunctionAsync($"() => PDFViewerApplication.pdfViewer.scrollMode === {scrollMode}");
        var box = await page.Locator("#viewerContainer").BoundingBoxAsync();
        await page.Mouse.MoveAsync(box!.X + box.Width / 2, box.Y + box.Height / 2);
        return page;
    }

    static async Task WaitPageAsync(IPage page, int number) => await page.WaitForFunctionAsync($"() => PDFViewerApplication.page === {number}", null, new() { Timeout = 10_000 });

    [Trait("Req", "F17")]
    [Fact(Timeout = 240_000)] // E-F17-01 (page mode)
    // Contract: in pixel delta mode (what Playwright and trackpads send) 100 px of deltaY accumulated at the page edge
    // = one notch = one page; in line or page delta modes one event = one notch. Every notch at the edge turns one page.
    public async Task E_F17_01_every_notch_at_the_edge_turns_one_page()
    {
        using var files = new TempFiles();
        var pdf = Path.Combine(files.Dir, "six.pdf");
        File.WriteAllBytes(pdf, Step7Files.Pages(6));
        await using var app = await LaunchAsync(pdf, 3);
        var page = await ReadyPageAsync(app, 3);
        Assert.Equal(1, (await ViewAsync(page))[0]);

        for (var i = 0; i < 3; i++) // (a) three separate notches: three pages
        {
            await page.Mouse.WheelAsync(0, 100);
            await Task.Delay(300, TestContext.Current.CancellationToken);
        }
        await WaitPageAsync(page, 4);

        for (var i = 0; i < 10; i++) await page.Mouse.WheelAsync(0, 100); // (b) a spin: ten notches at once, stops at the last page
        await WaitPageAsync(page, 6);
        await Task.Delay(800, TestContext.Current.CancellationToken);
        Assert.Equal(6, (await ViewAsync(page))[0]); // never beyond, never wraps

        for (var i = 0; i < 2; i++) // (d) going up by notches
        {
            await page.Mouse.WheelAsync(0, -100);
            await Task.Delay(300, TestContext.Current.CancellationToken);
        }
        await WaitPageAsync(page, 4);
        var up = await ViewAsync(page);
        Assert.True(up[1] >= up[2] - 2, $"scrollTop {up[1]} is not at the bottom {up[2]}"); // arriving at the bottom of the previous page
        for (var i = 0; i < 10; i++) await page.Mouse.WheelAsync(0, -100);
        await WaitPageAsync(page, 1);
        await Task.Delay(800, TestContext.Current.CancellationToken);
        Assert.Equal(1, (await ViewAsync(page))[0]); // stops at page 1

        for (var i = 0; i < 30; i++) // (c) trackpad-like stream of small deltas summing to 3 notches (300 px): three pages
        {
            await page.Mouse.WheelAsync(0, 10);
            await Task.Delay(16, TestContext.Current.CancellationToken);
        }
        await WaitPageAsync(page, 4);
        await Task.Delay(800, TestContext.Current.CancellationToken);
        Assert.Equal(4, (await ViewAsync(page))[0]);

        await page.EvaluateAsync("PDFViewerApplication.pdfViewer.currentScaleValue = '2'"); // 200 %: the page is taller than the view
        await page.WaitForFunctionAsync("() => Math.round(PDFViewerApplication.pdfViewer.currentScale * 100) === 200");
        await page.EvaluateAsync("document.getElementById('viewerContainer').scrollTop = 0");
        await Task.Delay(500, TestContext.Current.CancellationToken);
        await page.Mouse.WheelAsync(0, 100);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        var v = await ViewAsync(page);
        Assert.Equal(4, v[0]);
        Assert.True(v[1] > 20, "a notch inside a tall page must scroll it");

        await page.EvaluateAsync("(() => { const c = document.getElementById('viewerContainer'); c.scrollTop = c.scrollHeight; })()");
        await Task.Delay(500, TestContext.Current.CancellationToken);
        await page.Mouse.WheelAsync(0, 100);
        await WaitPageAsync(page, 5);

        await Task.Delay(500, TestContext.Current.CancellationToken);
        var scale = (await ViewAsync(page))[3];
        await page.Keyboard.DownAsync("Control");
        await page.Mouse.WheelAsync(0, -100);
        await page.Keyboard.UpAsync("Control");
        await page.WaitForFunctionAsync($"() => Math.abs(PDFViewerApplication.pdfViewer.currentScale * 100 - {scale.ToString(System.Globalization.CultureInfo.InvariantCulture)}) > 1", null, new() { Timeout = 10_000 });
        Assert.Equal(5, (await ViewAsync(page))[0]); // Ctrl+wheel zooms, never turns the page
    }

    [Trait("Req", "F17")]
    [Fact(Timeout = 240_000)] // E-F17-01 (vertical mode is untouched)
    public async Task E_F17_01_in_vertical_scroll_mode_the_wheel_scrolls_normally()
    {
        using var files = new TempFiles();
        var pdf = Path.Combine(files.Dir, "six.pdf");
        File.WriteAllBytes(pdf, Step7Files.Pages(6));
        await using var app = await LaunchAsync(pdf, 0);
        var page = await ReadyPageAsync(app, 0);
        await page.EvaluateAsync("() => { window.__prevented = []; window.addEventListener('wheel', e => window.__prevented.push(e.defaultPrevented), { passive: true }); }");
        var before = (await ViewAsync(page))[1];

        await page.Mouse.WheelAsync(0, 100);
        await page.WaitForFunctionAsync($"() => document.getElementById('viewerContainer').scrollTop > {before.ToString(System.Globalization.CultureInfo.InvariantCulture)}", null, new() { Timeout = 10_000 });
        var prevented = await page.EvaluateAsync<bool[]>("window.__prevented");
        Assert.NotEmpty(prevented);
        Assert.All(prevented, p => Assert.False(p));
    }
}

// bridge.js internal no. 15 canary: pdfViewer members used by the F17 wheel handler.
public class WheelCanaryTests
{
    [Trait("Req", "S6")]
    [Fact(Timeout = 180_000)] // E-PJ-08
    public async Task E_PJ_08_pdfViewer_exposes_what_the_wheel_handler_uses()
    {
        await using var app = await AppHost.LaunchAsync([Paths.Fixture("three-pages.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);

        Assert.Equal("number", await page.EvaluateAsync<string>("typeof PDFViewerApplication.pdfViewer.scrollMode"));
        await page.EvaluateAsync("PDFViewerApplication.eventBus.dispatch('switchscrollmode', { mode: 3 })");
        await page.WaitForFunctionAsync("() => PDFViewerApplication.pdfViewer.scrollMode === 3");
        Assert.Equal("boolean,boolean", await page.EvaluateAsync<string>(
            "[typeof PDFViewerApplication.pdfViewer.isInPresentationMode, typeof PDFViewerApplication.pdfViewer.isChangingPresentationMode].join()"));
        Assert.False(await page.EvaluateAsync<bool>("PDFViewerApplication.pdfViewer.isInPresentationMode"));
        Assert.False(await page.EvaluateAsync<bool>("PDFViewerApplication.pdfViewer.isChangingPresentationMode"));
        Assert.True(await page.EvaluateAsync<bool>("PDFViewerApplication.pdfViewer.container === document.getElementById('viewerContainer')"));

        Assert.Equal("boolean", await page.EvaluateAsync<string>("typeof PDFViewerApplication.pdfViewer.nextPage()"));
        Assert.Equal(2, await page.EvaluateAsync<int>("PDFViewerApplication.pdfViewer.currentPageNumber"));
        Assert.Equal("boolean", await page.EvaluateAsync<string>("typeof PDFViewerApplication.pdfViewer.previousPage()"));
        Assert.Equal(1, await page.EvaluateAsync<int>("PDFViewerApplication.pdfViewer.currentPageNumber"));
    }
}

// Edge cases of F12, F15, F17 and S1.
public class Step7EdgeCaseE2ETests
{
    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-13: closing right after Sign, before the tab is reported modified, still asks (a pending insertion counts)
    public async Task E_F5_13_closing_the_tab_right_after_inserting_a_signature_asks_for_confirmation()
    {
        using var files = new TempFiles();
        var png = Path.Combine(files.Dir, "sig.png");
        File.WriteAllBytes(png, Step7Files.TransparentPng(600, 200));
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        await app.AnswerNextPromptAsync(png);
        await app.CommandAsync("addSignature");
        await app.WaitForStateAsync(x => x.GetProperty("signatures").GetArrayLength() == 1, "signature listed");

        await app.CommandAsync("insertSignature", new { index = 0 });
        await app.CommandAsync("closeTab"); // no answer queued: the confirmation is cancelled

        var s = await S7.WaitPromptsAsync(app, "confirmClose", 1);
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        s = await app.GetStateAsync();
        Assert.Equal(1, s.GetProperty("tabs").GetArrayLength());
        Assert.False(app.Process.HasExited);
    }

    [Trait("Req", "F12")]
    [Fact(Timeout = 180_000)] // an image file with a link item in the same drop stays with pdf.js
    public async Task E_F12_06_an_image_dropped_together_with_a_link_stays_with_pdfjs()
    {
        using var files = new TempFiles();
        var png = Path.Combine(files.Dir, "pic.png");
        File.WriteAllBytes(png, Step7Files.TransparentPng(60, 30));
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);

        await S7.DropWithItemsAsync(page, [new { mimeType = "text/uri-list", data = "https://example.com/" }], png);

        await page.Locator(".stampEditor").First.WaitForAsync(new() { Timeout = 20_000 });
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        var s = await app.GetStateAsync();
        Assert.Equal(1, s.GetProperty("tabs").GetArrayLength());
        Assert.Empty(S7.Prompts(s, "error"));
    }

    [Trait("Req", "S1")]
    [Fact(Timeout = 180_000)] // a UNC path reaches the host only from a drop; it is refused and never opened
    public async Task E_S1_03_a_dropped_network_path_is_refused_and_no_tab_opens()
    {
        using var files = new TempFiles();
        var local = files.Pdf("share.pdf");
        var unc = @"\\localhost\" + local[0] + "$" + local[2..]; // the administrative share of this very file
        if (!File.Exists(unc)) Assert.Skip("the administrative share is not reachable here: " + unc);
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);

        await S7.DropAsync(page, unc);

        await Task.Delay(3000, TestContext.Current.CancellationToken);
        var s = await app.GetStateAsync();
        Assert.Equal(1, s.GetProperty("tabs").GetArrayLength());
        Assert.NotEmpty(S7.Prompts(s, "error"));
    }

    [Trait("Req", "F15")]
    [Fact(Timeout = 180_000)] // an unreachable volume (drive letter absent here) keeps the entry and shows an error
    public async Task E_F15_04_a_recent_entry_on_an_unreachable_drive_is_kept_and_an_error_is_shown()
    {
        var letter = "ZYXWVUTSRQPONMLKJIHGFED".FirstOrDefault(c => !Directory.Exists(c + @":\"));
        if (letter == default) Assert.Skip("every drive letter is in use");
        var gone = letter + @":\no-such-folder\x.pdf";
        var json = JsonSerializer.Serialize(new { recentFiles = new[] { gone } });
        await using var app = await AppHost.LaunchAsync([], prepareDataRoot: dir => File.WriteAllText(Path.Combine(dir, "settings.json"), json));
        await app.WaitForStateAsync(x => S7.Recent(x).Length == 1, "the entry is loaded");

        await app.CommandAsync("menu", new { id = "recent:0" });

        var s = await app.WaitForStateAsync(x => S7.Prompts(x, "error").Any(), "an error message");
        Assert.Empty(S7.Prompts(s, "recentMissing"));
        Assert.Equal([gone], S7.Recent(s), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(0, s.GetProperty("tabs").GetArrayLength());
    }

    [Trait("Req", "F15")]
    [Fact(Timeout = 180_000)] // a deleted folder on a reachable drive is a missing file: reported and removed
    public async Task E_F15_05_a_recent_entry_in_a_deleted_folder_on_an_existing_drive_is_removed_and_reported()
    {
        using var files = new TempFiles();
        var gone = Path.Combine(files.Dir, "deleted-folder", "x.pdf");
        var json = JsonSerializer.Serialize(new { recentFiles = new[] { gone } });
        await using var app = await AppHost.LaunchAsync([], prepareDataRoot: dir => File.WriteAllText(Path.Combine(dir, "settings.json"), json));
        await app.WaitForStateAsync(x => S7.Recent(x).Length == 1, "the entry is loaded");

        await app.CommandAsync("menu", new { id = "recent:0" });

        var s = await app.WaitForStateAsync(x => S7.Prompts(x, "recentMissing").Any(), "recentMissing notice");
        Assert.Empty(S7.Recent(s));
        Assert.Equal(0, s.GetProperty("tabs").GetArrayLength());
    }

    [Trait("Req", "F15")]
    [Fact(Timeout = 180_000)] // opening the file that is already first in the list does not rewrite settings.json
    public async Task E_F15_06_reopening_the_most_recent_file_does_not_rewrite_settings()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf");
        await using var app = await AppHost.LaunchAsync([a]);
        await app.WaitForTabAsync("Ready");
        var settings = Path.Combine(app.DataRoot, "settings.json");
        await app.WaitForStateAsync(x => S7.Recent(x).Length == 1, "a is recent");
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        var written = File.GetLastWriteTimeUtc(settings);
        var bytes = File.ReadAllBytes(settings);

        await app.AnswerNextPromptAsync(a);
        await app.CommandAsync("open"); // activates the existing tab: a is already first
        await S7.WaitPromptsAsync(app, "openFile", 1);
        await Task.Delay(1500, TestContext.Current.CancellationToken);

        Assert.Equal(written, File.GetLastWriteTimeUtc(settings));
        Assert.Equal(bytes, File.ReadAllBytes(settings));
    }

    // One page whose multiline text field holds 60 lines: its textarea scrolls.
    static byte[] MultilineFormPdf()
    {
        var lines = string.Join("\\n", Enumerable.Range(1, 60).Select(i => $"line {i}"));
        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        void Obj(string body)
        {
            offsets.Add(sb.Length);
            sb.Append(offsets.Count).Append(" 0 obj\n").Append(body).Append("\nendobj\n");
        }
        Obj("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R] /DA (/Helv 12 Tf 0 g) /DR << /Font << /Helv 5 0 R >> >> >> >>");
        Obj("<< /Type /Pages /Kids [3 0 R 7 0 R] /Count 2 >>");
        Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> /Annots [6 0 R] >>");
        Obj("<< /Length 0 >>\nstream\n\nendstream");
        Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        Obj($"<< /Type /Annot /Subtype /Widget /FT /Tx /Ff 4096 /T (notes) /V ({lines}) /Rect [72 500 400 700] /F 4 /DA (/Helv 12 Tf 0 g) /P 3 0 R /MK << /BC [0] >> >>");
        Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << >> >>");
        var xref = sb.Length;
        sb.Append("xref\n0 ").Append(offsets.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append(o.ToString("D10")).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(offsets.Count + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    [Trait("Req", "F17")]
    [Fact(Timeout = 240_000)] // page mode, wheel over a text area that can still scroll scrolls the text area
    public async Task E_F17_02_wheel_over_a_scrollable_form_text_area_does_not_turn_the_page()
    {
        using var files = new TempFiles();
        var pdf = Path.Combine(files.Dir, "form.pdf");
        File.WriteAllBytes(pdf, MultilineFormPdf());
        await using var app = await AppHost.LaunchAsync([pdf], prepareDataRoot: dir =>
            File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"preferences\":{\"scrollMode\":3,\"defaultZoom\":\"page-fit\"}}"));
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        await page.WaitForFunctionAsync("() => PDFViewerApplication.pdfViewer.scrollMode === 3");
        var area = page.Locator(".textWidgetAnnotation textarea").First;
        await area.WaitForAsync(new() { Timeout = 20_000 });
        var box = await area.BoundingBoxAsync();
        await page.Mouse.MoveAsync(box!.X + box.Width / 2, box.Y + box.Height / 2);
        Assert.True(await area.EvaluateAsync<bool>("e => e.scrollHeight > e.clientHeight"), "the text area must be scrollable");

        await page.Mouse.WheelAsync(0, 100);
        await Task.Delay(800, TestContext.Current.CancellationToken);

        Assert.Equal(1, await page.EvaluateAsync<int>("() => PDFViewerApplication.page"));
        Assert.True(await area.EvaluateAsync<double>("e => e.scrollTop") > 0, "the text area did not scroll");
    }
}
