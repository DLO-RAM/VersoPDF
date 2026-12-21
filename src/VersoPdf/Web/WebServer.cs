using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using VersoPdf.Documents;

namespace VersoPdf.Web;

public sealed record WebRequest(string Method, string Url, IReadOnlyDictionary<string, string>? Headers = null);

public sealed record WebResponse(int StatusCode, IReadOnlyDictionary<string, string> Headers, Stream? Body);

public sealed record ServedRequest(string Method, string Path, int Status, bool HasRange);

// Serves one tab's origin from an allowlist (manifest) plus that tab's document (S2).
public sealed partial class WebServer
{
    // Sent on every response: workers (pdf.worker.mjs) take their CSP from their own response (CSP3).
    // pdf.js also ships a meta CSP in viewer.html (style-src 'self'); both apply. Tuned with E-S2-05.
    public const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self'; img-src 'self' blob: data:; font-src 'self' blob: data:; " +
        "connect-src 'self'; worker-src 'self'; object-src 'none'; frame-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    public const string ViewerPath = "/pdfjs/web/viewer.html";

    // Opaque signature id -> image bytes and type; null = unknown id (set by the window).
    public Func<string, (byte[] Bytes, string ContentType)?>? SignatureResolver { get; set; }
    public const int DefaultRecordLimit = 10_000;

    static readonly Dictionary<string, string> s_mime = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8", [".mjs"] = "text/javascript; charset=utf-8", [".js"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8", [".json"] = "application/json", [".ftl"] = "text/plain; charset=utf-8",
        [".wasm"] = "application/wasm", [".svg"] = "image/svg+xml", [".png"] = "image/png", [".gif"] = "image/gif",
        [".ttf"] = "font/ttf", [".bcmap"] = "application/octet-stream", [".pfb"] = "application/octet-stream", [".icc"] = "application/octet-stream",
    };

    readonly string _host;
    DocumentSnapshot _document;
    readonly Dictionary<string, string> _files; // URL path -> disk path (shared by every tab, never modified)
    readonly List<ServedRequest> _served = [];
    readonly Lock _servedLock = new();
    readonly int _recordLimit;

    // recordLimit: served requests kept for the test control pipe (0 in production).
    public WebServer(string webRoot, int slot, DocumentSnapshot document, int recordLimit = DefaultRecordLimit)
        : this(webRoot, OriginHost(slot), document, recordLimit) { }

    // host: a NewHost() name in production, never reused within or across sessions.
    public WebServer(string webRoot, string host, DocumentSnapshot document, int recordLimit = DefaultRecordLimit)
    {
        ArgumentNullException.ThrowIfNull(document);
        _host = host;
        Origin = "https://" + _host;
        _document = document;
        _recordLimit = recordLimit;
        _files = Manifest(webRoot);
    }

    // The allowlist of the web root, read once per manifest version and shared by every tab (F20 performance: a pending tab reads
    // no file).
    static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Root, DateTime Written, long Length), Dictionary<string, string>> s_manifests = new();

    static Dictionary<string, string> Manifest(string webRoot)
    {
        var root = Path.GetFullPath(webRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var info = new FileInfo(Path.Combine(root, "manifest.json"));
        return s_manifests.GetOrAdd((root, info.Exists ? info.LastWriteTimeUtc : default, info.Exists ? info.Length : -1), key => ReadManifest(key.Root));
    }

    static Dictionary<string, string> ReadManifest(string root)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal); // URL path -> disk path
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "manifest.json")));
        foreach (var f in manifest.RootElement.GetProperty("files").EnumerateArray())
        {
            var rel = f.GetProperty("path").GetString() ?? "";
            if (rel.Length == 0 || rel.Contains('\\', StringComparison.Ordinal) || rel.Contains(':', StringComparison.Ordinal)) continue;
            var full = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) files["/" + rel] = full;
        }
        return files;
    }

    public static string OriginHost(int slot) => Product.OriginHostPrefix + slot.ToString(CultureInfo.InvariantCulture) + ".invalid";

    // A fresh origin per tab: nothing a page stored can be read by a later page (with InPrivate controllers).
    public static string NewHost() => Product.OriginHostPrefix + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)) + ".invalid";

    public string Origin { get; }

    // After a save, the written bytes become what /doc/<id> serves (same DocId, maybe a new path after Save As).
    // F20: the document of a tab created pending (DocId 0), once, at its first activation.
    public void Assign(DocumentSnapshot document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (_document.DocId != 0) throw new InvalidOperationException("the document is already assigned");
        _document = document;
    }

    public void SetDocument(DocumentSnapshot document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.DocId != _document.DocId) throw new ArgumentException("another document id", nameof(document));
        _document = document;
    }

    // F21: an inserted PDF not saved yet, served instead of the document's bytes (DocumentTab.WorkingCopy); null = the document.
    public byte[]? WorkingCopy { get; set; }

    // F24: what the page reads while a text is edited, one at a time: a page's content stream, then the candidate document.
    (string Id, byte[] Bytes, string ContentType)? _textEdit;

    // Its URL: a new random id each time. Null bytes: nothing is served any more.
    public string ServeTextEdit(byte[]? bytes, string contentType = "application/octet-stream")
    {
        if (bytes is null)
        {
            _textEdit = null;
            return "";
        }
        var id = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        _textEdit = (id, bytes, contentType);
        return "/edit/" + id;
    }

    // F28: the redacted copy the page checks before it is saved. Its URL: a new random id each time; null: nothing is served any more.
    (string Id, byte[] Bytes)? _copy;

    public string ServeCopy(byte[]? bytes)
    {
        var id = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        _copy = bytes is null ? null : (id, bytes);
        return bytes is null ? "" : "/copy/" + id;
    }

    public IReadOnlyList<ServedRequest> Served { get
    {
        lock (_servedLock) return [.. _served];
    } }

    public WebResponse Handle(WebRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var path = Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) ? uri.AbsolutePath : request.Url;
        var hasRange = request.Headers?.Keys.Any(k => string.Equals(k, "Range", StringComparison.OrdinalIgnoreCase)) ?? false;
        var response = Respond(request.Method, uri, path);
        lock (_servedLock) if (_served.Count < _recordLimit) _served.Add(new ServedRequest(request.Method, path, response.StatusCode, hasRange));
        return response;
    }

    WebResponse Respond(string method, Uri? uri, string path)
    {
        var head = method == "HEAD";
        if (!head && method != "GET") return Status(405, ("Allow", "GET, HEAD"));
        if (uri is null || uri.Scheme != Uri.UriSchemeHttps || uri.Host != _host || !uri.IsDefaultPort || uri.UserInfo.Length > 0) return Status(404);

        var doc = DocPath().Match(path);
        if (doc.Success)
        {
            if (!int.TryParse(doc.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id != _document.DocId) return Status(404);
            // Whole document, Range ignored (disableRange).
            return Ok("application/pdf", WorkingCopy ?? _document.Bytes, head,
                ("Cache-Control", "no-store"),
                ("Content-Disposition", "inline; filename*=UTF-8''" + Uri.EscapeDataString(Path.GetFileName(_document.Path))));
        }
        // Signature images by opaque id (F7): only ids the host issued, never a file name.
        if (SignaturePath().Match(path) is { Success: true } sig)
            return SignatureResolver?.Invoke(sig.Groups[1].Value) is { } image ? Ok(image.ContentType, image.Bytes, head, ("Cache-Control", "no-store")) : Status(404);
        if (_textEdit is { } edit && path == "/edit/" + edit.Id) return Ok(edit.ContentType, edit.Bytes, head, ("Cache-Control", "no-store"));
        if (_copy is { } copy && path == "/copy/" + copy.Id) return Ok("application/pdf", copy.Bytes, head, ("Cache-Control", "no-store"));
        if (!_files.TryGetValue(path, out var file)) return Status(404);
        var mime = s_mime.GetValueOrDefault(Path.GetExtension(path), "application/octet-stream");
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Status(404);
        }
        return Ok(mime, bytes, head);
    }

    static WebResponse Ok(string mime, byte[] bytes, bool head, params (string Name, string Value)[] extra)
    {
        var headers = Headers(extra);
        headers["Content-Type"] = mime;
        headers["Content-Length"] = bytes.Length.ToString(CultureInfo.InvariantCulture);
        return new WebResponse(200, headers, head ? null : new MemoryStream(bytes, writable: false));
    }

    static WebResponse Status(int code, params (string Name, string Value)[] extra) => new(code, Headers(extra), null);

    static Dictionary<string, string> Headers((string Name, string Value)[] extra)
    {
        var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["X-Content-Type-Options"] = "nosniff",
            ["Content-Security-Policy"] = ContentSecurityPolicy,
        };
        foreach (var (n, v) in extra) h[n] = v;
        return h;
    }

    [GeneratedRegex(@"^/doc/([1-9][0-9]{0,9})$", RegexOptions.CultureInvariant)]
    private static partial Regex DocPath();

    [GeneratedRegex(@"^/signature/([A-Za-z0-9]{1,64})$", RegexOptions.CultureInvariant)]
    private static partial Regex SignaturePath();
}
