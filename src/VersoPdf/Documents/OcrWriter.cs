using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VersoPdf.Flatten;
using VersoPdf.Ocr;

namespace VersoPdf.Documents;

// A page read: the size of its picture, and what was read in it.
public sealed record OcrPicture(int Page, int Width, int Height, OcrReading Reading);

// Bytes: the document with the text of Written pages. Detail: for the log (no user path).
public sealed record OcrWriteResult(byte[]? Bytes, IReadOnlyList<int> Written, string? Detail, bool Repaired = false);

// F27, with qpdf only, on a private copy like PageWriter: each page read gets one more content stream, its recognised text, unseen. It comes before
// the page's own content, which is neither decoded nor changed: both start from a clean state, so nothing the page draws can move.
public sealed class OcrWriter(IQpdfRunner qpdf, string tempRoot)
{
    const int MaxRounds = 64;
    const string Input = "in.pdf", Update = "update.json", Arguments = "objects.args", Output = "out.pdf";
    // qpdf reads a stream's base64 straight from the file: an escaped "+" (\u002B, what .NET writes by default) is not base64 to it.
    static readonly JsonSerializerOptions s_plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public async Task<OcrWriteResult> WriteAsync(byte[] source, IReadOnlyList<OcrPicture> pictures, int pages, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(pictures);
        var dir = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(Path.Combine(dir, Input), source, cancellation).ConfigureAwait(false);
            var tree = (await JsonAsync(dir, ["--json=2", "--json-key=pages", Input], cancellation).ConfigureAwait(false))["pages"]!.AsArray();
            if (tree.Count != pages) throw new FormatException("page count " + tree.Count.ToString(CultureInfo.InvariantCulture));
            var head = (JsonObject)(await JsonAsync(dir, ["--json=2", "--json-key=qpdf", "--json-stream-data=none", "--json-object=trailer", Input], cancellation).ConfigureAwait(false))["qpdf"]![0]!.DeepClone();
            var objects = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
            var wanted = pictures.Select(p => (Picture: p, Reference: (string)tree[p.Page - 1]!["object"]!)).DistinctBy(p => p.Reference).ToList();
            await LoadAsync(dir, objects, wanted.Select(w => w.Reference), cancellation).ConfigureAwait(false);

            var next = head["maxobjectid"]!.GetValue<int>() + 1;
            var changed = new JsonObject();
            var placed = new List<(OcrContent Content, JsonObject Fonts, string Name)>();
            var written = new List<int>();
            foreach (var (picture, reference) in wanted)
            {
                var page = (JsonObject)(Value(objects, reference) as JsonObject ?? throw new FormatException("not a page")).DeepClone();
                if (await BoxAsync(dir, objects, page, cancellation).ConfigureAwait(false) is not { } box || !SameShape(box, picture)) continue;
                var resources = (await InheritedAsync(dir, objects, page, "/Resources", cancellation).ConfigureAwait(false) as JsonObject)?.DeepClone() as JsonObject ?? [];
                var fonts = (await ResolveAsync(dir, objects, resources["/Font"], cancellation).ConfigureAwait(false))?.DeepClone() as JsonObject ?? [];
                // "/VersoOcr1w550": none of the page's own begins like it.
                var name = Enumerable.Range(1, 10_000).Select(i => "/VersoOcr" + i.ToString(CultureInfo.InvariantCulture) + "w").First(n => !fonts.Any(f => f.Key.StartsWith(n, StringComparison.Ordinal)));
                if (OcrLayout.Content(picture.Reading.Page!, picture.Width, picture.Height, picture.Reading.Turns, box, name) is not { } content) continue;
                placed.Add((content, fonts, name));
                resources["/Font"] = fonts;
                page["/Resources"] = resources;
                var contents = new JsonArray(AddStream(changed, ref next, [], Encoding.ASCII.GetBytes(content.Commands)));
                foreach (var c in tree[picture.Page - 1]!["contents"]!.AsArray()) contents.Add((string)c!);
                page["/Contents"] = contents;
                changed["obj:" + reference] = new JsonObject { ["value"] = page };
                written.Add(picture.Page);
            }
            if (written.Count == 0) return new OcrWriteResult(null, [], "no page could be placed");
            var added = AddFonts(changed, ref next, placed.SelectMany(p => p.Content.Widths).Distinct(), placed.SelectMany(p => p.Content.Characters).ToHashSet());
            foreach (var (content, fonts, name) in placed)
            {
                foreach (var width in content.Widths) fonts[name + width.ToString(CultureInfo.InvariantCulture)] = added[width];
            }

            await File.WriteAllTextAsync(Path.Combine(dir, Update), new JsonObject { ["qpdf"] = new JsonArray(head, changed) }.ToJsonString(s_plain), new UTF8Encoding(false), cancellation).ConfigureAwait(false);
            var run = await RunAsync(dir, [Input, "--update-from-json=" + Update, Output], cancellation).ConfigureAwait(false);
            var count = await RunAsync(dir, ["--show-npages", Output], cancellation).ConfigureAwait(false);
            if (new FileInfo(Path.Combine(dir, Output)).Length > DocumentRegistry.MaxDocumentBytes) throw new FormatException("output too large");
            var bytes = await File.ReadAllBytesAsync(Path.Combine(dir, Output), cancellation).ConfigureAwait(false);
            if (!DocumentCleaner.Accept(0, bytes, count.Stdout, pages)) throw new FormatException("output refused: page count " + count.Stdout.Trim());
            return new OcrWriteResult(bytes, written, null, run.ExitCode == 3);
        }
        // Unexpected shapes of qpdf's JSON included: nothing is written, the document stays as it is.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NullReferenceException or ArgumentOutOfRangeException || QpdfJson.IsMalformed(e) || e is OperationCanceledException && !cancellation.IsCancellationRequested)
        {
            return new OcrWriteResult(null, [], e.GetType().Name + ": " + e.Message.Replace(dir, "<tmp>", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            FlattenService.DeleteFolder(dir);
        }
    }

    // The picture has the shape of the page: the box read here is the one the page was drawn with.
    static bool SameShape(PageBox box, OcrPicture picture)
    {
        var (w, h) = box.Rotate % 180 == 0 ? (box.X1 - box.X0, box.Y1 - box.Y0) : (box.Y1 - box.Y0, box.X1 - box.X0);
        return Math.Abs(w * picture.Height - h * picture.Width) <= 2 * Math.Max(w, h); // sides rounded to whole pixels
    }

    // One font for each width, all the rest shared.
    static Dictionary<int, string> AddFonts(JsonObject changed, ref int next, IEnumerable<int> widths, IReadOnlyCollection<char> used)
    {
        var file = AddStream(changed, ref next, new JsonObject { ["/Length1"] = InvisibleFont.FontFile().Length }, InvisibleFont.FontFile());
        var map = AddStream(changed, ref next, [], InvisibleFont.GlyphMap(used));
        var unicode = AddStream(changed, ref next, [], Encoding.ASCII.GetBytes(InvisibleFont.ToUnicode(used)));
        var descriptor = Add(changed, ref next, new JsonObject
        {
            ["/Type"] = "/FontDescriptor",
            ["/FontName"] = "/VersoOcr",
            ["/Flags"] = 4,
            ["/FontBBox"] = new JsonArray(0, InvisibleFont.Descent, 1000, InvisibleFont.Ascent),
            ["/ItalicAngle"] = 0,
            ["/Ascent"] = InvisibleFont.Ascent,
            ["/Descent"] = InvisibleFont.Descent,
            ["/CapHeight"] = InvisibleFont.Ascent,
            ["/StemV"] = 80,
            ["/FontFile2"] = file,
        });
        var fonts = new Dictionary<int, string>();
        foreach (var width in widths)
        {
            var descendant = Add(changed, ref next, new JsonObject
            {
                ["/Type"] = "/Font",
                ["/Subtype"] = "/CIDFontType2",
                ["/BaseFont"] = "/VersoOcr",
                ["/CIDSystemInfo"] = new JsonObject { ["/Registry"] = "u:Adobe", ["/Ordering"] = "u:Identity", ["/Supplement"] = 0 },
                ["/FontDescriptor"] = descriptor,
                ["/DW"] = width,
                // Character 0, never used, for pdf.js: it takes fonts that differ by /DW alone for one and the same, and a font whose widths are all equal
                // for a typewriter's, which moves the selection within a line.
                ["/W"] = new JsonArray(0, new JsonArray(width + 1)),
                ["/CIDToGIDMap"] = map,
            });
            fonts[width] = Add(changed, ref next, new JsonObject
            {
                ["/Type"] = "/Font",
                ["/Subtype"] = "/Type0",
                ["/BaseFont"] = "/VersoOcr",
                ["/Encoding"] = "/Identity-H",
                ["/DescendantFonts"] = new JsonArray(descendant),
                ["/ToUnicode"] = unicode,
            });
        }
        return fonts;
    }

    static string Add(JsonObject changed, ref int next, JsonObject value) => AddObject(changed, ref next, new JsonObject { ["value"] = value });

    static string AddStream(JsonObject changed, ref int next, JsonObject dict, byte[] data)
    {
        dict["/Filter"] = "/FlateDecode";
        return AddObject(changed, ref next, new JsonObject { ["stream"] = new JsonObject { ["dict"] = dict, ["data"] = Convert.ToBase64String(InvisibleFont.Compress(data)) } });
    }

    static string AddObject(JsonObject changed, ref int next, JsonObject o)
    {
        var reference = next++.ToString(CultureInfo.InvariantCulture) + " 0 R";
        changed["obj:" + reference] = o;
        return reference;
    }

    // The visible box as pdf.js computes it: the crop box within the media box, or the media box when they do not meet.
    async Task<PageBox?> BoxAsync(string dir, Dictionary<string, JsonNode?> objects, JsonObject page, CancellationToken cancellation)
    {
        async Task<double[]?> Rectangle(string name)
        {
            if (await InheritedAsync(dir, objects, page, name, cancellation).ConfigureAwait(false) is not JsonArray { Count: 4 } a) return null;
            if (a.Any(n => n?.GetValueKind() != JsonValueKind.Number)) return null;
            var v = a.Select(n => n!.GetValue<double>()).ToArray();
            double[] r = [Math.Min(v[0], v[2]), Math.Min(v[1], v[3]), Math.Max(v[0], v[2]), Math.Max(v[1], v[3])];
            return r[2] > r[0] && r[3] > r[1] ? r : null;
        }
        var media = await Rectangle("/MediaBox").ConfigureAwait(false) ?? [0, 0, 612, 792];
        var crop = await Rectangle("/CropBox").ConfigureAwait(false) ?? media;
        double[] both = [Math.Max(media[0], crop[0]), Math.Max(media[1], crop[1]), Math.Min(media[2], crop[2]), Math.Min(media[3], crop[3])];
        var box = both[2] > both[0] && both[3] > both[1] ? both : media;
        var rotate = await InheritedAsync(dir, objects, page, "/Rotate", cancellation).ConfigureAwait(false) is JsonValue r && r.GetValueKind() == JsonValueKind.Number ? r.GetValue<double>() : 0;
        if (rotate % 90 != 0) rotate = 0; // as pdf.js
        return new PageBox(box[0], box[1], box[2], box[3], (int)((rotate % 360 + 360) % 360));
    }

    // ---- qpdf ----

    static bool IsReference(JsonNode? node) => node is JsonValue v && v.GetValueKind() == JsonValueKind.String && ((string)v!).EndsWith(" 0 R", StringComparison.Ordinal);
    static JsonNode? Value(Dictionary<string, JsonNode?> objects, string reference) => objects.TryGetValue(reference, out var o) ? o?["value"] : throw new FormatException("missing object");

    async Task<JsonNode?> ResolveAsync(string dir, Dictionary<string, JsonNode?> objects, JsonNode? node, CancellationToken cancellation)
    {
        for (var i = 0; i < MaxRounds && IsReference(node); i++)
        {
            await LoadAsync(dir, objects, [(string)node!], cancellation).ConfigureAwait(false);
            node = Value(objects, (string)node!);
        }
        return node;
    }

    // A page attribute, its own or that of the nearest parent that has it.
    async Task<JsonNode?> InheritedAsync(string dir, Dictionary<string, JsonNode?> objects, JsonObject page, string name, CancellationToken cancellation)
    {
        var node = page;
        for (var i = 0; i < MaxRounds; i++)
        {
            if (node[name] is { } value) return await ResolveAsync(dir, objects, value, cancellation).ConfigureAwait(false);
            if (await ResolveAsync(dir, objects, node["/Parent"], cancellation).ConfigureAwait(false) is not JsonObject parent) return null;
            node = parent;
        }
        return null;
    }

    // Objects not read yet, and those they name that a page needs: one run of qpdf for all, rather than one for each page.
    async Task LoadAsync(string dir, Dictionary<string, JsonNode?> objects, IEnumerable<string> references, CancellationToken cancellation)
    {
        var missing = references.Where(r => !objects.ContainsKey(r)).Distinct().ToList();
        for (var round = 0; round < MaxRounds && missing.Count > 0; round++)
        {
            List<string> args = ["--json=2", "--json-key=qpdf", "--json-stream-data=none", .. missing.Select(r => "--json-object=" + r.Split(' ')[0]), Input];
            // In a file: no limit on the number of pages from the length of a command line.
            await File.WriteAllTextAsync(Path.Combine(dir, Arguments), string.Join('\n', args) + "\n", new UTF8Encoding(false), cancellation).ConfigureAwait(false);
            var read = (JsonObject)(await JsonAsync(dir, ["@" + Arguments], cancellation).ConfigureAwait(false))["qpdf"]![1]!;
            foreach (var r in missing) objects[r] = read["obj:" + r];
            var loaded = missing;
            missing = [.. loaded.Select(r => objects[r]?["value"] as JsonObject).OfType<JsonObject>()
                .SelectMany(o => new[] { o["/Resources"], o["/Parent"], (o["/Resources"] as JsonObject)?["/Font"], o["/MediaBox"], o["/CropBox"] })
                .Where(IsReference).Select(n => (string)n!).Where(r => !objects.ContainsKey(r)).Distinct()];
        }
    }

    async Task<QpdfResult> RunAsync(string dir, IReadOnlyList<string> args, CancellationToken cancellation, int limit = QpdfRunner.MaxOutputBytes)
    {
        var r = await qpdf.RunAsync(args, dir, cancellation, limit).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        // Exit 3: a damaged file that qpdf repaired; the caller never writes it over the original (F21).
        if (r.Outcome is not (QpdfOutcome.Success or QpdfOutcome.SuccessWithWarnings)) throw new FormatException($"qpdf {r.Outcome} {r.ExitCode} {r.Stderr}");
        if (r.StdoutBytes.Length >= limit) throw new FormatException("qpdf output too large");
        return r;
    }

    async Task<JsonObject> JsonAsync(string dir, IReadOnlyList<string> args, CancellationToken cancellation)
    {
        var r = await RunAsync(dir, args, cancellation, FlattenVerifier.MaxJsonBytes).ConfigureAwait(false);
        return JsonNode.Parse(r.StdoutBytes, documentOptions: new JsonDocumentOptions { MaxDepth = 64 }) as JsonObject ?? throw new FormatException("no object");
    }
}
