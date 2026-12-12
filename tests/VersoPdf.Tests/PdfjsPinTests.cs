using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace VersoPdf.Tests;

// S7: pdf.js is pinned by SHA-256 (zip), then per-file manifest. Requires `build.ps1 restore` first.
public class PdfjsPinTests
{
    const string Version = "6.5.438";
    const string ZipSha256 = "fcbe9ba21d9911843e3502adc178a7f549a524a4055f887bedc942e5490c6ba1";
    const string ZipUrl = "https://github.com/mozilla/pdf.js/releases/download/v6.5.438/pdfjs-6.5.438-dist.zip";

    static string WebDir => RepoPaths.Combine("artifacts", "web");
    static string ZipPath => RepoPaths.Combine(".cache", "pdfjs-6.5.438-dist.zip");
    static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    static (string Path, string Sha256)[] LoadManifest()
    {
        var p = Path.Combine(WebDir, "manifest.json");
        Assert.True(File.Exists(p), "artifacts/web/manifest.json missing: run build.ps1 restore");
        using var doc = JsonDocument.Parse(File.ReadAllText(p));
        return doc.RootElement.GetProperty("files").EnumerateArray()
            .Select(e => (e.GetProperty("path").GetString()!, e.GetProperty("sha256").GetString()!)).ToArray();
    }

    [Trait("Req", "S7")]
    [Fact]
    public void Deps_json_pins_pdfjs_version_url_and_sha256()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(RepoPaths.Combine("deps.json")));
        var pdfjs = doc.RootElement.GetProperty("pdfjs");
        Assert.Equal(Version, pdfjs.GetProperty("version").GetString());
        Assert.Equal(ZipUrl, pdfjs.GetProperty("url").GetString());
        Assert.Equal(ZipSha256, pdfjs.GetProperty("sha256").GetString());
    }

    [Trait("Req", "S7")]
    [Fact]
    public void Cached_zip_matches_the_pinned_sha256()
    {
        Assert.True(File.Exists(ZipPath), ".cache/pdfjs-6.5.438-dist.zip missing: run build.ps1 restore");
        Assert.Equal(ZipSha256, Sha(File.ReadAllBytes(ZipPath)));
    }

    [Trait("Req", "S7")]
    [Fact]
    public void Manifest_lists_exactly_the_files_on_disk_with_matching_hashes()
    {
        var manifest = LoadManifest();
        Assert.NotEmpty(manifest);
        var root = Path.Combine(WebDir, "pdfjs");
        var onDisk = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => "pdfjs/" + Path.GetRelativePath(root, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(onDisk, manifest.Select(m => m.Path).Order(StringComparer.Ordinal).ToArray());
        foreach (var (path, sha) in manifest)
            Assert.Equal(sha, Sha(File.ReadAllBytes(Path.Combine(WebDir, path))));
    }

    [Trait("Req", "S7")]
    [Fact]
    public void Every_shipped_file_is_byte_identical_to_the_official_zip_entry_and_no_pdfjs_file_is_modified()
    {
        using var zip = ZipFile.OpenRead(ZipPath);
        foreach (var (path, sha) in LoadManifest())
        {
            var entry = zip.GetEntry(path["pdfjs/".Length..]);
            Assert.NotNull(entry);
            using var s = entry!.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            Assert.Equal(Sha(ms.ToArray()), sha);
        }
    }

    [Trait("Req", "S7")]
    [Fact]
    public void Filter_drops_maps_debugger_sample_pdf_and_unshipped_locales()
    {
        var paths = LoadManifest().Select(m => m.Path).ToArray();
        Assert.DoesNotContain(paths, p => p.EndsWith(".map", StringComparison.Ordinal));
        Assert.DoesNotContain(paths, p => Path.GetFileName(p).StartsWith("debugger.", StringComparison.Ordinal));
        Assert.DoesNotContain(paths, p => p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase));
        var locale = paths.Where(p => p.StartsWith("pdfjs/web/locale/", StringComparison.Ordinal)).ToArray();
        Assert.Contains("pdfjs/web/locale/locale.json", locale);
        Assert.Contains("pdfjs/web/locale/en-US/viewer.ftl", locale);
        Assert.All(locale, p => Assert.True(p == "pdfjs/web/locale/locale.json" || p.StartsWith("pdfjs/web/locale/en-US/", StringComparison.Ordinal), p));
        Assert.Contains("pdfjs/web/viewer.html", paths);
        Assert.Contains("pdfjs/web/viewer.mjs", paths);
        Assert.Contains("pdfjs/build/pdf.mjs", paths);
        Assert.Contains("pdfjs/build/pdf.worker.mjs", paths);
    }

    [Trait("Req", "S3")]
    [Fact] // no scripting engine (sandbox, QuickJS wasm and licences) is shipped or listed
    public void Scripting_engine_files_are_neither_shipped_nor_in_the_manifest()
    {
        bool Bad(string p) => p.Contains("sandbox", StringComparison.OrdinalIgnoreCase) || p.Contains("quickjs", StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(LoadManifest().Select(m => m.Path), Bad);
        var root = Path.Combine(WebDir, "pdfjs");
        Assert.DoesNotContain(Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f)), Bad);
        foreach (var rel in new[] { "build/pdf.sandbox.mjs", "web/wasm/quickjs-eval.js", "web/wasm/quickjs-eval.wasm" })
            Assert.False(File.Exists(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))), rel);
    }

    [Trait("Req", "S7")]
    [Fact]
    public void Shipped_pdfjs_reports_the_pinned_version()
    {
        var pdf = File.ReadAllText(Path.Combine(WebDir, "pdfjs", "build", "pdf.mjs"));
        Assert.Contains("\"" + Version + "\"", pdf);
    }
}
