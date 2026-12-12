using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Xunit;
using Xunit.Sdk;

namespace VersoPdf.E2E;

// One PDF from the command line shows read-only in one tab. Requirements: F1 (window/tab, no 2nd window), F3 (display), S1 (read-only, no handle).
public class OpenPdfTests(ITestOutputHelper output)
{
    static string CopyToTemp(string fixture, out string dir)
    {
        dir = Path.Combine(Path.GetTempPath(), "versopdf-e2e-src-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var p = Path.Combine(dir, fixture);
        File.Copy(Paths.Fixture(fixture), p);
        return p;
    }

    [Trait("Req", "F1")]
    [Fact(Timeout = 120_000)] // E-F1-01 (+ E-PERF-01 timings, reported not asserted)
    public async Task E_F1_01_launch_with_one_pdf_gives_one_window_one_tab_and_renders_first_page()
    {
        var sw = Stopwatch.StartNew();
        await using var app = await AppHost.LaunchAsync([Paths.Fixture("simple-text.pdf")]);
        var pipeMs = sw.ElapsedMilliseconds;
        var state = await app.WaitForTabAsync("Ready");
        Assert.Equal(1, state.GetProperty("windowCount").GetInt32());
        Assert.Contains("[TEST]", state.GetProperty("windowTitle").GetString());
        var tab = Assert.Single(state.GetProperty("tabs").EnumerateArray());
        Assert.Equal(Paths.Fixture("simple-text.pdf"), tab.GetProperty("path").GetString(), ignoreCase: true);
        Assert.Matches(@"^https://versopdf-[0-9a-f]{16}\.invalid$", tab.GetProperty("origin").GetString());
        Assert.Equal(1, tab.GetProperty("numPages").GetInt32());
        Assert.Matches("^[0-9a-f]{32}$", tab.GetProperty("fingerprint").GetString());

        var page = await app.GetPageAsync();
        var origin = tab.GetProperty("origin").GetString();
        Assert.Matches("^" + System.Text.RegularExpressions.Regex.Escape(origin + "/pdfjs/web/viewer.html?file=/doc/") + @"\d+$", page.Url);
        await AppHost.WaitFirstCanvasAsync(page);
        output.WriteLine($"E-PERF-01 control pipe ready after {pipeMs} ms; canvas present after {sw.ElapsedMilliseconds} ms");

        // text layer proves real parsing; canvas proves painting
        await page.WaitForSelectorAsync("#viewer .textLayer span");
        var text = await page.EvaluateAsync<string>("document.querySelector('#viewer .textLayer').textContent");
        Assert.Contains("Hello VersoPDF fixture", text);
        var hasInk = await page.EvaluateAsync<bool>(@"async () => {
            const c = document.querySelector('#viewer .page canvas');
            const d = c.getContext('2d').getImageData(0, 0, c.width, c.height).data;
            for (let i = 0; i < d.length; i += 4) if (d[i] < 100 && d[i+3] > 0) return true;
            return false; }");
        Assert.True(hasInk, "canvas has no dark pixel: page not painted");
    }

    [Trait("Req", "F3")]
    [Fact(Timeout = 120_000)]
    public async Task Three_page_pdf_reports_three_pages()
    {
        await using var app = await AppHost.LaunchAsync([Paths.Fixture("three-pages.pdf")]);
        var state = await app.WaitForTabAsync("Ready");
        Assert.Equal(3, state.GetProperty("tabs")[0].GetProperty("numPages").GetInt32());
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        Assert.Equal(3, await page.EvaluateAsync<int>("PDFViewerApplication.pagesCount"));
    }

    [Trait("Req", "S1")]
    [Fact(Timeout = 120_000)] // read-only: file untouched, nothing created beside it, no handle kept
    public async Task Open_is_read_only_leaves_no_files_and_keeps_no_handle()
    {
        var path = CopyToTemp("simple-text.pdf", out var dir);
        var before = File.ReadAllBytes(path);
        var stamp = File.GetLastWriteTimeUtc(path);
        try
        {
            await using (var app = await AppHost.LaunchAsync([path]))
            {
                await app.WaitForTabAsync("Ready");
                var page = await app.GetPageAsync();
                await AppHost.WaitFirstCanvasAsync(page);
                var moved = path + ".moved";
                File.Move(path, moved);   // would fail if the host still held the file open
                File.Move(moved, path);
            }
            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
            Assert.Equal([path], Directory.GetFileSystemEntries(dir));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Trait("Req", "F3")]
    [Fact(Timeout = 120_000)] // the page makes exactly one document request, whole file, no Range (disableRange)
    public async Task Document_is_requested_once_whole_without_range()
    {
        await using var app = await AppHost.LaunchAsync([Paths.Fixture("simple-text.pdf")]);
        await app.WaitForTabAsync("Ready");
        var served = (await app.GetStateAsync()).GetProperty("servedRequests").EnumerateArray().ToList();
        var docs = served.Where(s => s.GetProperty("path").GetString()!.StartsWith("/doc/", StringComparison.Ordinal)).ToList();
        var doc = Assert.Single(docs);
        Assert.Equal(200, doc.GetProperty("status").GetInt32());
        Assert.False(doc.GetProperty("hasRange").GetBoolean());
    }

    [Trait("Req", "F3")]
    [Fact(Timeout = 120_000)] // malformed document: tab Failed with reason 'invalid', application alive
    public async Task Malformed_pdf_puts_the_tab_in_failed_state_without_crashing()
    {
        await using var app = await AppHost.LaunchAsync([Paths.Fixture("malformed-garbage.pdf")]);
        var state = await app.WaitForTabAsync("Failed");
        Assert.Equal("invalid", state.GetProperty("tabs")[0].GetProperty("failureReason").GetString());
        Assert.False(app.Process.HasExited);
    }

    [Trait("Req", "S1")]
    [Theory(Timeout = 120_000)] // non-PDF and missing files are refused by the host; window stays open and empty (F2)
    [InlineData("not-a-pdf.pdf")]
    [InlineData("does-not-exist.pdf")]
    public async Task Non_pdf_or_missing_file_is_refused_with_a_message_and_no_tab(string name)
    {
        await using var app = await AppHost.LaunchAsync([Paths.Fixture(name)]);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        System.Text.Json.JsonElement state;
        do
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            state = await app.GetStateAsync();
        }
        while (state.GetProperty("prompts").GetArrayLength() == 0 && DateTime.UtcNow < deadline);
        Assert.True(state.GetProperty("prompts").GetArrayLength() >= 1, "no message shown to the user");
        Assert.Equal(0, state.GetProperty("tabs").GetArrayLength());
        Assert.Equal(1, state.GetProperty("windowCount").GetInt32());
        Assert.False(app.Process.HasExited);
    }

    [Trait("Req", "F3")]
    [Fact(Timeout = 120_000, DisableParallelization = true)] // E-PERF-02: 100 MB PDF, first page in < 3 s (otherwise: PostSharedBufferToScript fallback)
    public async Task E_PERF_02_hundred_megabyte_pdf_renders_first_page_in_under_three_seconds()
    {
        var dir = Path.Combine(Path.GetTempPath(), "versopdf-e2e-big-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "big.pdf");
        try
        {
            WriteLargePdf(path, 100L * 1024 * 1024);
            await using var app = await AppHost.LaunchAsync([path]);
            // measure from the moment the tab exists, to exclude process and WebView2 startup
            var sw = new Stopwatch();
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while ((await app.GetStateAsync()).GetProperty("tabs").GetArrayLength() == 0 && DateTime.UtcNow < deadline) await Task.Delay(20, TestContext.Current.CancellationToken);
            sw.Start();
            var page = await app.GetPageAsync(30_000);
            await AppHost.WaitFirstCanvasAsync(page);
            sw.Stop();
            output.WriteLine($"E-PERF-02 first page after {sw.ElapsedMilliseconds} ms");
            Assert.True(sw.ElapsedMilliseconds < 3000, $"first page took {sw.ElapsedMilliseconds} ms (>= 3000): consider serving the document through PostSharedBufferToScript instead");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // Valid 1-page PDF plus one big unused stream object.
    static void WriteLargePdf(string path, long size)
    {
        var l1 = Encoding.Latin1;
        var offsets = new List<long>();
        using var f = new FileStream(path, FileMode.Create);
        void W(string s) => f.Write(l1.GetBytes(s));
        W("%PDF-1.4\n");
        offsets.Add(f.Position);
        W("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        offsets.Add(f.Position);
        W("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        offsets.Add(f.Position);
        W("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>\nendobj\n");
        const string content = "BT /F1 24 Tf 72 700 Td (Big file) Tj ET";
        offsets.Add(f.Position);
        W($"4 0 obj\n<< /Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n");
        offsets.Add(f.Position);
        W("5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        var bigLen = size;
        offsets.Add(f.Position);
        W($"6 0 obj\n<< /Length {bigLen} >>\nstream\n");
        var chunk = new byte[1 << 20];
        new Random(1).NextBytes(chunk);
        for (long w = 0; w < bigLen; w += chunk.Length) f.Write(chunk, 0, (int)Math.Min(chunk.Length, bigLen - w));
        W("\nendstream\nendobj\n");
        var xref = f.Position;
        W($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) W($"{o:D10} 00000 n \n");
        W($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    }
}
