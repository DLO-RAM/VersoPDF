using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VersoPdf.Flatten;

namespace VersoPdf.Documents;

// A page's content stream, decoded, and the names of its fonts by resource name ("/F1" -> "/ABCDEF+Calibri").
public sealed record TextPageContent(byte[] Content, IReadOnlyDictionary<string, string> Fonts);

// Bytes: the document with the edited paragraph, not checked by the page yet. Detail: for the log (no user path).
public sealed record TextEditResult(byte[]? Bytes, string? Detail, bool Repaired = false);

// F24, with qpdf only, on private copies like PageWriter. The new text is printed apart as a one-page PDF; qpdf --overlay brings it and
// its fonts into the document, and --update-from-json then gives the page its own content back, without the old paragraph and followed
// by the new text. The overlay's own result is never kept: it wraps the whole page in a form, which renderers may draw differently.
public sealed class TextEditWriter(IQpdfRunner qpdf, string tempRoot)
{
    const int MaxContentBytes = 48 << 20;
    const int MaxParents = 32;
    // qpdf reads a stream's base64 straight from the file: an escaped "+" (\u002B, what .NET writes by default) is not base64 to it.
    static readonly JsonSerializerOptions s_plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    const string Input = "in.pdf", Text = "text.pdf", Combined = "combined.pdf", Update = "update.json", Output = "out.pdf";

    // Null content: the page cannot be read that way (the detail says why).
    public async Task<(TextPageContent? Content, string? Detail)> ReadAsync(byte[] source, int page, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return await InFolderAsync<(TextPageContent?, string?)>(async dir =>
        {
            await File.WriteAllBytesAsync(Path.Combine(dir, Input), source, cancellation).ConfigureAwait(false);
            var (reference, contents) = await PageAsync(dir, Input, page, cancellation).ConfigureAwait(false);
            if (contents.Count == 0) return (null, "no content");
            var streams = await ObjectsAsync(dir, Input, contents, data: true, cancellation).ConfigureAwait(false);
            using var content = new MemoryStream();
            foreach (var c in contents)
            {
                var stream = streams[Key(c)]?["stream"] ?? throw new FormatException("content is not a stream");
                if (stream["dict"]?["/Filter"] is not null) throw new FormatException("content filter not supported");
                content.Write(Convert.FromBase64String((string?)stream["data"] ?? ""));
                content.WriteByte((byte)'\n');
            }
            var fonts = new Dictionary<string, string>(StringComparer.Ordinal);
            if (await InheritedAsync(dir, Input, reference, "/Resources", cancellation).ConfigureAwait(false) is JsonObject resources
                && await ResolveAsync(dir, Input, resources["/Font"], cancellation).ConfigureAwait(false) is JsonObject list)
            {
                var indirect = list.Where(f => IsReference(f.Value)).ToDictionary(f => f.Key, f => (string)f.Value!);
                var objects = indirect.Count == 0 ? [] : await ObjectsAsync(dir, Input, [.. indirect.Values.Distinct().Take(500)], data: false, cancellation).ConfigureAwait(false);
                foreach (var (name, value) in list)
                {
                    var font = indirect.TryGetValue(name, out var r) ? objects[Key(r)]?["value"] : value;
                    if ((font as JsonObject)?["/BaseFont"] is JsonValue b && b.GetValueKind() == JsonValueKind.String) fonts[name] = (string)b!;
                }
            }
            return (new TextPageContent(content.ToArray(), fonts), null);
        }, detail => (null, detail), cancellation).ConfigureAwait(false);
    }

    // textPage: the new text printed as a PDF of one page the size of the document's page; null when the paragraph is only removed.
    public async Task<TextEditResult> AttachAsync(byte[] source, TextEdit edit, byte[]? textPage, int pages, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(edit);
        return await InFolderAsync(async dir =>
        {
            await File.WriteAllBytesAsync(Path.Combine(dir, Input), source, cancellation).ConfigureAwait(false);
            var file = Input;
            var repaired = false;
            if (textPage is not null)
            {
                await File.WriteAllBytesAsync(Path.Combine(dir, Text), textPage, cancellation).ConfigureAwait(false);
                var overlay = await RunAsync(dir, [Input, "--overlay", Text, "--to=" + edit.Page.ToString(CultureInfo.InvariantCulture), "--", Combined], cancellation).ConfigureAwait(false);
                repaired = overlay.ExitCode == 3;
                file = Combined;
            }
            var (reference, _) = await PageAsync(dir, file, edit.Page, cancellation).ConfigureAwait(false);
            var page = (JsonObject)(await ValueAsync(dir, file, reference, cancellation).ConfigureAwait(false)).DeepClone();
            if (page.ContainsKey("/UserUnit")) throw new FormatException("user unit");

            using var content = new MemoryStream();
            content.Write("q\n"u8);
            content.Write(edit.Content);
            content.Write("\nQ\n"u8);
            if (textPage is not null) content.Write(Encoding.ASCII.GetBytes(await AddTextAsync(dir, page, edit, cancellation).ConfigureAwait(false)));

            var head = (JsonObject)(await HeadAsync(dir, file, cancellation).ConfigureAwait(false)).DeepClone();
            var added = (head["maxobjectid"]!.GetValue<int>() + 1).ToString(CultureInfo.InvariantCulture) + " 0 R";
            page["/Contents"] = added;
            var update = new JsonObject
            {
                ["qpdf"] = new JsonArray(head, new JsonObject
                {
                    [Key(reference)] = new JsonObject { ["value"] = page },
                    [Key(added)] = new JsonObject { ["stream"] = new JsonObject { ["dict"] = new JsonObject(), ["data"] = Convert.ToBase64String(content.ToArray()) } },
                }),
            };
            await File.WriteAllTextAsync(Path.Combine(dir, Update), update.ToJsonString(s_plain), new UTF8Encoding(false), cancellation).ConfigureAwait(false);
            var written = await RunAsync(dir, [file, "--update-from-json=" + Update, Output], cancellation).ConfigureAwait(false);

            var count = await RunAsync(dir, ["--show-npages", Output], cancellation).ConfigureAwait(false);
            if (new FileInfo(Path.Combine(dir, Output)).Length > DocumentRegistry.MaxDocumentBytes) throw new FormatException("output too large");
            var bytes = await File.ReadAllBytesAsync(Path.Combine(dir, Output), cancellation).ConfigureAwait(false);
            if (!DocumentCleaner.Accept(0, bytes, count.Stdout, pages)) throw new FormatException("output refused: page count " + count.Stdout.Trim());
            return new TextEditResult(bytes, null, repaired || written.ExitCode == 3);
        }, detail => new TextEditResult(null, detail), cancellation).ConfigureAwait(false);
    }

    // After the overlay the page draws two forms: the page as it was (/Fx0) and the new text (/Fx1). The page gets its own resources
    // back, plus the new text; returns the commands that draw it, described so that the paragraph can be edited again.
    async Task<string> AddTextAsync(string dir, JsonObject page, TextEdit edit, CancellationToken cancellation)
    {
        var forms = await ResolveAsync(dir, Combined, (await ResolveAsync(dir, Combined, page["/Resources"], cancellation).ConfigureAwait(false))?["/XObject"], cancellation).ConfigureAwait(false);
        if (forms is not { Count: 2 } || !IsReference(forms["/Fx0"]) || !IsReference(forms["/Fx1"])) throw new FormatException("overlay not understood");
        string original = (string)forms["/Fx0"]!, text = (string)forms["/Fx1"]!;
        var both = await ObjectsAsync(dir, Combined, [original, text], data: false, cancellation).ConfigureAwait(false);
        var resources = (await ResolveAsync(dir, Combined, both[Key(original)]?["stream"]?["dict"]?["/Resources"], cancellation).ConfigureAwait(false))?.DeepClone() as JsonObject ?? [];
        var objects = (await ResolveAsync(dir, Combined, resources["/XObject"], cancellation).ConfigureAwait(false))?.DeepClone() as JsonObject ?? [];
        var box = both[Key(text)]?["stream"]?["dict"]?["/BBox"]?.AsArray() ?? throw new FormatException("text without box");
        var name = Enumerable.Range(1, 10_000).Select(i => "/VersoText" + i.ToString(CultureInfo.InvariantCulture)).First(n => !objects.ContainsKey(n));
        objects[name] = text;
        resources["/XObject"] = objects;
        page["/Resources"] = resources;
        // Placed by its own box, the top edges together: Chromium rounds the paper to whole pixels.
        var up = edit.Y1 - box[3]!.GetValue<double>();
        return string.Create(CultureInfo.InvariantCulture, $"{edit.ToMarkedContent()}\nq 1 0 0 1 {edit.X0:0.####} {up:0.####} cm {name} Do Q\nEMC\n");
    }

    // ---- qpdf ----

    static bool IsReference(JsonNode? node) => node is JsonValue v && v.GetValueKind() == JsonValueKind.String && ((string)v!).EndsWith(" 0 R", StringComparison.Ordinal);
    static string Key(string reference) => "obj:" + reference;

    // Exit 0, or 3 (a damaged file qpdf repaired: the caller never writes it over the original, F21). Anything else throws.
    async Task<QpdfResult> RunAsync(string dir, IReadOnlyList<string> args, CancellationToken cancellation, int limit = QpdfRunner.MaxOutputBytes)
    {
        var r = await qpdf.RunAsync(args, dir, cancellation, limit).ConfigureAwait(false);
        if (r.Outcome is not (QpdfOutcome.Success or QpdfOutcome.SuccessWithWarnings)) throw new FormatException($"qpdf {r.Outcome} {r.ExitCode} {r.Stderr}");
        if (r.StdoutBytes.Length >= limit) throw new FormatException("qpdf output too large");
        return r;
    }

    async Task<JsonObject> JsonAsync(string dir, IReadOnlyList<string> args, CancellationToken cancellation, int limit = FlattenVerifier.MaxJsonBytes)
    {
        var r = await RunAsync(dir, args, cancellation, limit).ConfigureAwait(false);
        return JsonNode.Parse(r.StdoutBytes, documentOptions: new JsonDocumentOptions { MaxDepth = 64 }) as JsonObject ?? throw new FormatException("no object");
    }

    // The reference of a page and those of its content streams.
    async Task<(string Page, IReadOnlyList<string> Contents)> PageAsync(string dir, string file, int number, CancellationToken cancellation)
    {
        var root = await JsonAsync(dir, ["--json=2", "--json-key=pages", file], cancellation).ConfigureAwait(false);
        var page = root["pages"]!.AsArray()[number - 1]!;
        return ((string)page["object"]!, [.. page["contents"]!.AsArray().Select(c => (string)c!).Take(2000)]);
    }

    async Task<JsonObject> HeadAsync(string dir, string file, CancellationToken cancellation) =>
        (JsonObject)(await JsonAsync(dir, ["--json=2", "--json-key=qpdf", "--json-stream-data=none", "--json-object=trailer", file], cancellation).ConfigureAwait(false))["qpdf"]![0]!;

    async Task<JsonObject> ObjectsAsync(string dir, string file, IReadOnlyList<string> references, bool data, CancellationToken cancellation)
    {
        List<string> args = ["--json=2", "--json-key=qpdf", data ? "--json-stream-data=inline" : "--json-stream-data=none"];
        if (data) args.Add("--decode-level=generalized");
        args.AddRange(references.Select(r => "--json-object=" + r.Split(' ')[0]));
        args.Add(file);
        // Base64 of the largest content accepted, and its wrapping.
        return (JsonObject)(await JsonAsync(dir, args, cancellation, data ? MaxContentBytes / 3 * 4 + (1 << 20) : FlattenVerifier.MaxJsonBytes).ConfigureAwait(false))["qpdf"]![1]!;
    }

    async Task<JsonObject> ValueAsync(string dir, string file, string reference, CancellationToken cancellation) =>
        (await ObjectsAsync(dir, file, [reference], data: false, cancellation).ConfigureAwait(false))[Key(reference)]?["value"] as JsonObject ?? throw new FormatException("not a dictionary");

    async Task<JsonObject?> ResolveAsync(string dir, string file, JsonNode? node, CancellationToken cancellation) =>
        IsReference(node) ? await ValueAsync(dir, file, (string)node!, cancellation).ConfigureAwait(false) : node as JsonObject;

    // A page attribute, its own or that of the nearest parent that has it.
    async Task<JsonObject?> InheritedAsync(string dir, string file, string reference, string name, CancellationToken cancellation)
    {
        for (var i = 0; i < MaxParents; i++)
        {
            var node = await ValueAsync(dir, file, reference, cancellation).ConfigureAwait(false);
            if (node[name] is { } value) return await ResolveAsync(dir, file, value, cancellation).ConfigureAwait(false);
            if (!IsReference(node["/Parent"])) return null;
            reference = (string)node["/Parent"]!;
        }
        return null;
    }

    async Task<T> InFolderAsync<T>(Func<string, Task<T>> work, Func<string, T> failed, CancellationToken cancellation)
    {
        var dir = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            return await work(dir).ConfigureAwait(false);
        }
        // Unexpected shapes of qpdf's JSON included: the edit is then refused, the document stays as it is.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NullReferenceException || QpdfJson.IsMalformed(e) || e is OperationCanceledException && !cancellation.IsCancellationRequested)
        {
            return failed(e.GetType().Name + ": " + e.Message.Replace(dir, "<tmp>", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            FlattenService.DeleteFolder(dir);
        }
    }
}
