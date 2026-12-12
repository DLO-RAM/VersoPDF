using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VersoPdf.Documents;
using VersoPdf.Web;
using Xunit;

namespace VersoPdf.Tests;

// U-WEB-* and U-DOC-02. Requirements: S1, S2, F3 (files served).
public sealed class WebServerTests : IDisposable
{
    const string Origin = "https://versopdf-1.invalid";
    static readonly byte[] PdfBytes = Encoding.ASCII.GetBytes("%PDF-1.4\n% fixture bytes\n%%EOF\n");

    readonly TempDir _dir = new();
    readonly Dictionary<string, byte[]> _files = new()
    {
        ["pdfjs/web/viewer.html"] = Encoding.UTF8.GetBytes("<!doctype html><title>v</title>"),
        ["pdfjs/web/viewer.mjs"] = Encoding.UTF8.GetBytes("export const a = 1;"),
        ["pdfjs/web/viewer.css"] = Encoding.UTF8.GetBytes("body{}"),
        ["pdfjs/build/pdf.worker.mjs"] = Encoding.UTF8.GetBytes("export const w = 1;"),
        ["pdfjs/web/wasm/openjpeg.wasm"] = [0, 0x61, 0x73, 0x6d, 1, 0, 0, 0],
        ["pdfjs/web/locale/locale.json"] = Encoding.UTF8.GetBytes("{\"en-us\":\"en-US/viewer.ftl\"}"),
        ["pdfjs/web/locale/en-US/viewer.ftl"] = Encoding.UTF8.GetBytes("key = value\n"),
        ["pdfjs/web/cmaps/Adobe-Japan1-0.bcmap"] = [1, 2, 3, 4],
        ["pdfjs/web/standard_fonts/FoxitSans.pfb"] = [5, 6, 7, 8],
        ["pdfjs/web/images/logo.png"] = [0x89, 0x50, 0x4e, 0x47],
        ["pdfjs/web/images/icon.svg"] = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"),
    };

    static readonly Dictionary<string, string> ExpectedMime = new()
    {
        [".html"] = "text/html", [".mjs"] = "text/javascript", [".css"] = "text/css", [".wasm"] = "application/wasm",
        [".json"] = "application/json", [".ftl"] = "text/plain", [".bcmap"] = "application/octet-stream",
        [".pfb"] = "application/octet-stream", [".png"] = "image/png", [".svg"] = "image/svg+xml",
    };

    static readonly string[] Unlisted = ["pdfjs/build/pdf.sandbox.mjs", "pdfjs/web/wasm/quickjs-eval.js", "pdfjs/web/wasm/quickjs-eval.wasm", "pdfjs/web/wasm/LICENSE_QUICKJS", "pdfjs/web/wasm/LICENSE_PDFJS_QUICKJS"];

    readonly DocumentSnapshot _doc;
    readonly WebServer _server;

    public WebServerTests()
    {
        var root = Path.Combine(_dir.Path, "web");
        foreach (var (rel, bytes) in _files)
        {
            var p = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, bytes);
        }
        // present on disk but deliberately absent from the manifest
        foreach (var rel in Unlisted)
        {
            var p = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, [1, 2, 3]);
        }
        var entries = _files.Select(f => new { path = f.Key, sha256 = Convert.ToHexStringLower(SHA256.HashData(f.Value)), size = f.Value.Length });
        File.WriteAllText(Path.Combine(root, "manifest.json"), JsonSerializer.Serialize(new { version = "6.5.438", files = entries }));
        _doc = new DocumentSnapshot(7, @"C:\docs\fixture.pdf", PdfBytes, PdfBytes.Length, DateTime.UtcNow, Convert.ToHexStringLower(SHA256.HashData(PdfBytes)));
        _server = new WebServer(root, 1, _doc);
    }

    public void Dispose() => _dir.Dispose();

    static WebRequest Get(string path, IReadOnlyDictionary<string, string>? headers = null) => new("GET", Origin + path, headers);

    static string Body(WebResponse r)
    {
        if (r.Body == null) return "";
        using var ms = new MemoryStream();
        r.Body.CopyTo(ms);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    static byte[] Bytes(WebResponse r)
    {
        if (r.Body == null) return [];
        using var ms = new MemoryStream();
        r.Body.CopyTo(ms);
        return ms.ToArray();
    }

    [Trait("Req", "S2")]
    [Fact]
    public void Origin_is_per_tab_invalid_host()
    {
        Assert.Equal(Origin, _server.Origin);
    }

    [Trait("Req", "S2")]
    [Fact] // U-WEB-01
    public void U_WEB_01_every_manifest_file_is_served_with_mime_nosniff_and_exact_bytes()
    {
        foreach (var (rel, bytes) in _files)
        {
            var r = _server.Handle(Get("/" + rel));
            Assert.Equal(200, r.StatusCode);
            var mime = ExpectedMime[Path.GetExtension(rel)];
            Assert.StartsWith(mime, r.Headers["Content-Type"]);
            Assert.Equal("nosniff", r.Headers["X-Content-Type-Options"]);
            Assert.Equal(bytes, Bytes(r));
        }
    }

    [Trait("Req", "S2")]
    [Theory] // U-WEB-02
    [InlineData("/pdfjs/../deps.json")]
    [InlineData("/pdfjs/web/%2e%2e%2f%2e%2e%2fmanifest.json")]
    [InlineData("/pdfjs/web/..%5c..%5cmanifest.json")]
    [InlineData("/C:/Windows/win.ini")]
    [InlineData("//server/share")]
    [InlineData("/pdfjs/web/viewer.html::$DATA")]
    [InlineData("/pdfjs/web/viewer.html.")]
    [InlineData("/pdfjs/web/VIEWER~1.HTM")]
    [InlineData("/pdfjs/web/CON")]
    [InlineData("/pdfjs/web/viewer.mjs.map")]
    [InlineData("/pdfjs/web/debugger.mjs")]
    [InlineData("/manifest.json")]
    [InlineData("/")]
    public void U_WEB_02_anything_outside_the_allowlist_is_404(string path)
    {
        Assert.Equal(404, _server.Handle(Get(path)).StatusCode);
    }

    [Trait("Req", "S2")]
    [Theory]
    [InlineData("https://versopdf-2.invalid/pdfjs/web/viewer.html")]
    [InlineData("http://versopdf-1.invalid/pdfjs/web/viewer.html")]
    [InlineData("https://example.com/pdfjs/web/viewer.html")]
    public void Requests_for_another_origin_are_404(string url)
    {
        Assert.Equal(404, _server.Handle(new WebRequest("GET", url)).StatusCode);
    }

    [Trait("Req", "S3")]
    [Theory] // scripting engine files are never served
    [InlineData("/pdfjs/build/pdf.sandbox.mjs")]
    [InlineData("/pdfjs/web/wasm/quickjs-eval.js")]
    [InlineData("/pdfjs/web/wasm/quickjs-eval.wasm")]
    [InlineData("/pdfjs/web/wasm/LICENSE_QUICKJS")]
    public void Scripting_engine_files_are_404(string path)
    {
        Assert.Equal(404, _server.Handle(Get(path)).StatusCode);
    }

    [Trait("Req", "S2")]
    [Fact] // CSP on every 200 (workers get their own policy from their script response)
    public void Csp_is_present_and_identical_on_every_200_response()
    {
        var viewerCsp = _server.Handle(Get("/pdfjs/web/viewer.html")).Headers["Content-Security-Policy"];
        foreach (var rel in _files.Keys.Append("doc/7"))
        {
            var r = _server.Handle(Get("/" + rel));
            Assert.Equal(200, r.StatusCode);
            Assert.True(r.Headers.TryGetValue("Content-Security-Policy", out var csp), rel + ": CSP missing");
            Assert.Equal(viewerCsp, csp);
        }
        Assert.Contains("/pdfjs/build/pdf.worker.mjs", _files.Keys.Select(k => "/" + k));
    }

    [Trait("Req", "S2")]
    [Theory] // U-WEB-03
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("OPTIONS")]
    [InlineData("PATCH")]
    public void U_WEB_03_methods_other_than_get_and_head_are_405(string method)
    {
        Assert.Equal(405, _server.Handle(new WebRequest(method, Origin + "/pdfjs/web/viewer.html")).StatusCode);
        Assert.Equal(405, _server.Handle(new WebRequest(method, Origin + "/doc/7")).StatusCode);
    }

    [Trait("Req", "S2")]
    [Fact]
    public void Head_returns_headers_without_body()
    {
        var r = _server.Handle(new WebRequest("HEAD", Origin + "/pdfjs/web/viewer.mjs"));
        Assert.Equal(200, r.StatusCode);
        Assert.StartsWith("text/javascript", r.Headers["Content-Type"]);
        Assert.Empty(Bytes(r));
    }

    [Trait("Req", "S2")]
    [Fact] // U-WEB-04 (policy checked by directive; exact text in WebServer.ContentSecurityPolicy)
    public void U_WEB_04_viewer_html_carries_a_strict_csp_and_only_viewer_html_needs_it()
    {
        var r = _server.Handle(Get("/pdfjs/web/viewer.html"));
        Assert.True(r.Headers.TryGetValue("Content-Security-Policy", out var csp), "CSP header missing");
        var d = csp!.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToDictionary(s => s.Split(' ')[0], s => s.Split(' ').Skip(1).ToArray());
        foreach (var name in new[] { "default-src", "object-src", "frame-src", "base-uri", "form-action", "frame-ancestors" })
            Assert.Equal(["'none'"], d[name]);
        Assert.Contains("'self'", d["script-src"]);
        Assert.DoesNotContain("'unsafe-eval'", d["script-src"]);
        Assert.DoesNotContain("'unsafe-inline'", d["script-src"]);
        Assert.DoesNotContain(d["script-src"], s => s.Contains('*') || s.StartsWith("http", StringComparison.Ordinal));
        Assert.Equal(["'self'"], d["connect-src"]);
        Assert.Contains("'self'", d["worker-src"]);
    }

    [Trait("Req", "S2")]
    [Theory] // U-WEB-05
    [InlineData("/pdfjs/web/viewer.html?file=/doc/7")]
    [InlineData("/pdfjs/web/viewer.html#page=2")]
    [InlineData("/pdfjs/web/viewer.html?a=b#c")]
    public void U_WEB_05_query_and_fragment_are_ignored_when_looking_up_the_file(string path)
    {
        Assert.Equal(200, _server.Handle(Get(path)).StatusCode);
    }

    [Trait("Req", "S1")]
    [Fact] // U-DOC-02
    public void U_DOC_02_own_document_is_served_whole_with_exact_headers_and_bytes()
    {
        var r = _server.Handle(Get("/doc/7"));
        Assert.Equal(200, r.StatusCode);
        Assert.Equal("application/pdf", r.Headers["Content-Type"]);
        Assert.Equal(PdfBytes.Length.ToString(), r.Headers["Content-Length"]);
        Assert.Equal("no-store", r.Headers["Cache-Control"]);
        Assert.Equal("inline; filename*=UTF-8''fixture.pdf", r.Headers["Content-Disposition"]);
        Assert.Equal("nosniff", r.Headers["X-Content-Type-Options"]);
        Assert.False(r.Headers.ContainsKey("Accept-Ranges"));
        Assert.Equal(PdfBytes, Bytes(r));
    }

    [Trait("Req", "S1")]
    [Fact]
    public void U_DOC_02_unicode_file_name_is_percent_encoded_in_content_disposition()
    {
        var doc = _doc with { Path = "C:\\docs\\\u00e9 \u6771\u4eac.pdf" };
        var server = new WebServer(Path.Combine(_dir.Path, "web"), 1, doc);
        var r = server.Handle(Get("/doc/7"));
        Assert.Equal("inline; filename*=UTF-8''%C3%A9%20%E6%9D%B1%E4%BA%AC.pdf", r.Headers["Content-Disposition"]);
    }

    [Trait("Req", "S1")]
    [Theory]
    [InlineData("/doc/8")]
    [InlineData("/doc/0")]
    [InlineData("/doc/-7")]
    [InlineData("/doc/abc")]
    [InlineData("/doc/")]
    [InlineData("/doc")]
    [InlineData("/doc/7/extra")]
    [InlineData("/doc/7%00")]
    public void U_DOC_02_other_unknown_or_malformed_ids_are_404(string path)
    {
        Assert.Equal(404, _server.Handle(Get(path)).StatusCode);
    }

    [Trait("Req", "S1")]
    [Fact]
    public void U_DOC_02_range_header_is_ignored_full_200()
    {
        var r = _server.Handle(Get("/doc/7", new Dictionary<string, string> { ["Range"] = "bytes=0-9" }));
        Assert.Equal(200, r.StatusCode);
        Assert.Equal(PdfBytes, Bytes(r));
        Assert.False(r.Headers.ContainsKey("Accept-Ranges"));
        Assert.False(r.Headers.ContainsKey("Content-Range"));
    }

    [Trait("Req", "S1")]
    [Fact]
    public void Served_requests_are_recorded_in_order_with_status()
    {
        _server.Handle(Get("/pdfjs/web/viewer.html?file=/doc/7"));
        _server.Handle(Get("/doc/99"));
        Assert.Collection(_server.Served,
            s =>
            {
                Assert.Equal("/pdfjs/web/viewer.html", s.Path);
                Assert.Equal(200, s.Status);
                Assert.Equal("GET", s.Method);
            },
            s =>
            {
                Assert.Equal("/doc/99", s.Path);
                Assert.Equal(404, s.Status);
            });
    }
}
