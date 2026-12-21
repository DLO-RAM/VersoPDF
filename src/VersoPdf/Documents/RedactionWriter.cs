using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VersoPdf.Flatten;

namespace VersoPdf.Documents;

// Pages: those to turn into pictures, the marked ones included; null: it cannot be told. Detail: for the log (no user path).
public sealed record RedactionPlan(IReadOnlyList<int>? Pages, string? Detail);

public sealed record RedactionResult(byte[]? Bytes, string? Detail, bool Repaired = false);

// F28, with qpdf only, on a private copy like PageWriter. Nothing is taken out of a redacted page: a new page takes its place, which holds its picture
// and nothing else. The rest of the document is built from lists of what may stay, never of what must go: whatever is not known here is left out.
public sealed class RedactionWriter(IQpdfRunner qpdf, string tempRoot)
{
    const string Input = "in.pdf", Whole = "whole.pdf", Update = "update.json", Arguments = "objects.args", Output = "out.pdf", Label = "/MSIP_Label_";
    // As in qpdf's JSON: an escaped "+" would be read as it stands.
    static readonly JsonSerializerOptions s_plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    static readonly string[] s_page = ["/Type", "/Parent", "/MediaBox", "/CropBox", "/BleedBox", "/TrimBox", "/ArtBox", "/Rotate", "/UserUnit", "/Contents", "/Resources", "/Annots", "/Group"];
    static readonly string[] s_tree = ["/Type", "/Kids", "/Count"];
    static readonly string[] s_picturePage = ["/Type", "/Parent", "/MediaBox", "/Contents", "/Resources"];
    // Extensions: added by qpdf for the encryption of a document with restrictions.
    static readonly string[] s_catalog = ["/Type", "/Pages", "/AcroForm", "/OCProperties", "/Extensions"];
    // The second line: how qpdf stores the table of the objects, when it compresses it.
    static readonly string[] s_trailer =
    [
        "/Root", "/Info", "/Size", "/ID", "/Encrypt",
        "/Type", "/W", "/Index", "/Filter", "/DecodeParms", "/Length",
    ];
    // Those left out hold a file or a script.
    static readonly string[] s_annotations =
    [
        "/Link", "/Text", "/FreeText", "/Line", "/Square", "/Circle", "/Polygon", "/PolyLine", "/Highlight", "/Underline", "/Squiggly", "/StrikeOut",
        "/Stamp", "/Caret", "/Ink", "/Popup", "/Widget",
    ];
    // Programs add to forms and pictures what nothing draws: their own data, an older version, the whole drawing, a path on the author's PC.
    static readonly string[] s_form = ["/Type", "/Subtype", "/FormType", "/BBox", "/Matrix", "/Resources", "/Group", "/OC", "/Filter", "/DecodeParms"];
    static readonly string[] s_image =
    [
        "/Type", "/Subtype", "/Width", "/Height", "/ColorSpace", "/BitsPerComponent", "/Intent", "/ImageMask", "/Mask", "/Decode", "/Interpolate", "/SMask",
        "/SMaskInData", "/Matte", "/OC", "/Filter", "/DecodeParms",
    ];
    static readonly string[] s_private = ["/PieceInfo", "/Metadata", "/AF"];

    public Task<RedactionPlan> PlanAsync(byte[] source, IReadOnlyCollection<int> marked, int pages, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(marked);
        return RunAsync(source, async dir =>
        {
            var (document, _) = await OpenAsync(dir, pages, cancellation).ConfigureAwait(false);
            var chosen = marked.ToHashSet();
            for (var more = true; more;)
            {
                var sharing = await SharingContentAsync(dir, document, chosen, cancellation).ConfigureAwait(false);
                more = sharing.Count > 0;
                chosen.UnionWith(sharing);
            }
            return new RedactionPlan([.. chosen.Order()], null);
        }, detail => new RedactionPlan(null, detail), cancellation);
    }

    public Task<RedactionResult> WriteAsync(byte[] source, IReadOnlyList<PagePicture> pictures, int pages, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(pictures);
        return RunAsync(source, async dir =>
        {
            var replaced = pictures.Select(p => p.Page).ToHashSet();
            if (replaced.Count == 0 || replaced.Count != pictures.Count || replaced.Any(p => p < 1 || p > pages)) throw new FormatException("pages of the pictures");
            if (replaced.Count == pages) return await WriteAllAsync(dir, [.. pictures.OrderBy(p => p.Page)], cancellation).ConfigureAwait(false);
            var (document, repaired) = await OpenAsync(dir, pages, cancellation).ConfigureAwait(false);
            if ((await SharingContentAsync(dir, document, replaced, cancellation).ConfigureAwait(false)).Count > 0) throw new FormatException("a page left alone shares the content of a redacted one");
            await BuildAsync(dir, document, pictures, cancellation).ConfigureAwait(false);
            return new RedactionResult(await FinishAsync(dir, document, [Whole, "--update-from-json=" + Update], replaced, pages, cancellation).ConfigureAwait(false), null, repaired);
        }, detail => new RedactionResult(null, detail), cancellation);
    }

    // Every page a picture: a new document made of them alone. The source is not read, but for its sensitivity labels and its restrictions.
    async Task<RedactionResult> WriteAllAsync(string dir, IReadOnlyList<PagePicture> pictures, CancellationToken cancellation)
    {
        async Task<JsonNode?> Read(string what) =>
            (await JsonAsync(dir, ["--json=2", "--json-key=qpdf", "--json-stream-data=none", "--json-object=" + what.Split(' ')[0], Input], cancellation).ConfigureAwait(false))["qpdf"]![1]![what == "trailer" ? what : "obj:" + what]?["value"];
        async Task<JsonNode?> Value(JsonNode? node) => Document.IsReference(node) ? await Read((string)node!).ConfigureAwait(false) : node;

        var trailer = (JsonObject)(await Read("trailer").ConfigureAwait(false))!;
        var labels = new JsonObject();
        foreach (var (key, value) in await Value(trailer["/Info"]).ConfigureAwait(false) as JsonObject ?? [])
        {
            if (key.StartsWith(Label, StringComparison.Ordinal)) labels[key] = (await Value(value).ConfigureAwait(false))?.DeepClone();
        }
        var document = Document.Empty();
        string root = document.Add(null), tree = document.Add(null);
        var kids = new JsonArray();
        foreach (var picture in pictures)
        {
            var (width, height) = (Math.Round(picture.Width / picture.Scale, 4), Math.Round(picture.Height / picture.Scale, 4));
            kids.Add((JsonNode)document.Add(await PageAsync(dir, document, picture, tree, width, height, cancellation).ConfigureAwait(false)));
        }
        document.Set(tree, new JsonObject { ["/Type"] = "/Pages", ["/Count"] = kids.Count, ["/Kids"] = kids });
        document.Set(root, new JsonObject { ["/Type"] = "/Catalog", ["/Pages"] = tree });
        document.SetTrailer(Trailer(document, root, labels));
        string[] restrictions = trailer.ContainsKey("/Encrypt") ? ["--copy-encryption=" + Input] : [];
        return new RedactionResult(await FinishAsync(dir, document, ["--json-input", Update, .. restrictions], pictures.Select(p => p.Page).ToHashSet(), pictures.Count, cancellation).ConfigureAwait(false), null);
    }

    static JsonObject Trailer(Document document, string root, JsonObject labels)
    {
        var trailer = new JsonObject { ["/Root"] = root, ["/Size"] = 1 }; // the size: qpdf counts again, but wants one
        // The sensitivity labels of Microsoft 365: they are about the document, and a copy without them would escape the rules they carry.
        if (labels.Count > 0) trailer["/Info"] = document.Add(labels);
        return trailer;
    }

    async Task<byte[]> FinishAsync(string dir, Document document, string[] how, HashSet<int> replaced, int pages, CancellationToken cancellation)
    {
        var update = new JsonObject { ["qpdf"] = new JsonArray(document.Head.DeepClone(), document.Changes()) };
        await File.WriteAllTextAsync(Path.Combine(dir, Update), update.ToJsonString(s_plain), new UTF8Encoding(false), cancellation).ConfigureAwait(false);
        await QpdfAsync(dir, [.. how, Output], cancellation).ConfigureAwait(false);
        if (new FileInfo(Path.Combine(dir, Output)).Length > DocumentRegistry.MaxDocumentBytes) throw new FormatException("output too large");
        Check(await ReadAsync(dir, Output, pages, cancellation).ConfigureAwait(false), replaced);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(dir, Output), cancellation).ConfigureAwait(false);
        return SafeFileWriter.LooksComplete(bytes) ? bytes : throw new FormatException("output is not a whole PDF");
    }

    async Task<T> RunAsync<T>(byte[] source, Func<string, Task<T>> work, Func<string, T> failed, CancellationToken cancellation)
    {
        var dir = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(Path.Combine(dir, Input), source, cancellation).ConfigureAwait(false);
            return await work(dir).ConfigureAwait(false);
        }
        // Unexpected shapes of qpdf's JSON included: nothing is written.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NullReferenceException or OverflowException || QpdfJson.IsMalformed(e) || e is OperationCanceledException && !cancellation.IsCancellationRequested)
        {
            return failed(e.GetType().Name + ": " + e.Message.Replace(dir, "<tmp>", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            FlattenService.DeleteFolder(dir);
        }
    }

    // Rewritten with its own pages first: each one gets an object of its own and all that it inherits, and old revisions are gone.
    async Task<(Document Document, bool Repaired)> OpenAsync(string dir, int pages, CancellationToken cancellation)
    {
        var run = await QpdfAsync(dir, [Input, "--pages", Input, "1-z", "--", Whole], cancellation).ConfigureAwait(false);
        return (await ReadAsync(dir, Whole, pages, cancellation).ConfigureAwait(false), run.ExitCode == 3);
    }

    // ---- What becomes of the document ----

    async Task BuildAsync(string dir, Document document, IReadOnlyList<PagePicture> pictures, CancellationToken cancellation)
    {
        var replaced = pictures.Select(p => document.Pages[p.Page - 1]).ToHashSet(StringComparer.Ordinal);
        var left = document.Pages.Where(p => !replaced.Contains(p)).ToList();
        var catalog = document.Dictionary(document.Trailer["/Root"]) ?? throw new FormatException("no catalog");
        var seen = document.Reachable(replaced);
        var destinations = Destinations(document, catalog);

        // Their notes and fields, wherever they are named: gone.
        var gone = new HashSet<string>(StringComparer.Ordinal);
        foreach (var annotation in replaced.SelectMany(p => document.Items(document.Dictionary(p)!["/Annots"])))
        {
            foreach (var node in new[] { annotation, document.Dictionary(annotation)?["/Popup"] })
            {
                if (Document.IsReference(node)) gone.Add((string)node!);
            }
        }
        var tree = document.Add(new JsonObject { ["/Type"] = "/Pages", ["/Count"] = document.Pages.Count, ["/Kids"] = new JsonArray([.. document.Pages.Select(p => (JsonNode)p)]) });
        foreach (var picture in pictures)
        {
            var (width, height) = Size(document, document.Dictionary(document.Pages[picture.Page - 1]) ?? throw new FormatException("not a page"));
            // The picture has the shape of the page: it was drawn from this one. Its sides are rounded to whole pixels.
            if (Math.Abs(width * picture.Height - height * picture.Width) > 2 * Math.Max(width, height)) throw new FormatException("the picture is not that of its page");
            document.Set(document.Pages[picture.Page - 1], await PageAsync(dir, document, picture, tree, width, height, cancellation).ConfigureAwait(false));
        }

        var widgets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reference in left)
        {
            var page = Only(document.Dictionary(reference)!, s_page);
            var annotations = new JsonArray();
            foreach (var item in document.Items(page["/Annots"]).Where(i => !(Document.IsReference(i) && gone.Contains((string)i!))))
            {
                if (document.Dictionary(item) is not { } annotation || Annotation(document, annotation, destinations) is not { } kept) continue;
                if (Document.IsReference(item))
                {
                    document.Set((string)item!, kept);
                    annotations.Add((JsonNode)(string)item!);
                    if ((string?)kept["/Subtype"] == "/Widget") widgets.Add((string)item!);
                }
                else annotations.Add((JsonNode)kept);
            }
            page["/Parent"] = tree;
            page.Remove("/Annots");
            if (annotations.Count > 0) page["/Annots"] = annotations;
            document.Set(reference, page);
        }
        foreach (var reference in gone) document.Set(reference, null);
        document.CleanStreams(dictionary => (string?)document.Value(dictionary["/Subtype"]) switch
        {
            "/Form" => s_form.Contains,
            "/Image" => s_image.Contains,
            _ => key => !s_private.Contains(key),
        });
        await PruneAsync(dir, document, left, seen, cancellation).ConfigureAwait(false);

        var root = new JsonObject { ["/Type"] = "/Catalog", ["/Pages"] = tree };
        if (Fields(document, document.Dictionary(catalog["/AcroForm"]), widgets) is { } form) root["/AcroForm"] = form;
        if (Layers(document, document.Dictionary(catalog["/OCProperties"]), document.Reachable(left)) is { } layers) root["/OCProperties"] = layers;
        var labels = document.Dictionary(document.Trailer["/Info"])?.Where(p => p.Key.StartsWith(Label, StringComparison.Ordinal)).ToDictionary(p => p.Key, p => document.Value(p.Value)?.DeepClone()) ?? [];
        var trailer = Trailer(document, document.Add(root), new JsonObject(labels));
        // Restrictions set by the author stay: qpdf encrypts the copy with them.
        foreach (var key in (string[])["/Encrypt", "/ID"])
        {
            if (document.Trailer.ContainsKey("/Encrypt") && document.Trailer[key] is { } value) trailer[key] = value.DeepClone();
        }
        document.SetTrailer(trailer);
    }

    // A page that holds its picture, and nothing else. Width, height: points.
    static async Task<JsonObject> PageAsync(string dir, Document document, PagePicture picture, string tree, double width, double height, CancellationToken cancellation)
    {
        var file = string.Create(CultureInfo.InvariantCulture, $"picture{picture.Page}");
        await File.WriteAllBytesAsync(Path.Combine(dir, file), picture.Data, cancellation).ConfigureAwait(false);
        var image = new JsonObject
        {
            ["/Type"] = "/XObject",
            ["/Subtype"] = "/Image",
            ["/Width"] = picture.Width,
            ["/Height"] = picture.Height,
            ["/BitsPerComponent"] = 8,
            ["/ColorSpace"] = picture.Colours == 1 ? "/DeviceGray" : "/DeviceRGB",
            ["/Filter"] = picture.Jpeg ? "/DCTDecode" : "/FlateDecode",
        };
        if (!picture.Jpeg) image["/DecodeParms"] = new JsonObject { ["/Predictor"] = 15, ["/Colors"] = picture.Colours, ["/BitsPerComponent"] = 8, ["/Columns"] = picture.Width };
        var content = string.Create(CultureInfo.InvariantCulture, $"q {width:0.####} 0 0 {height:0.####} 0 0 cm /P Do Q\n");
        return new JsonObject
        {
            ["/Type"] = "/Page",
            ["/Parent"] = tree,
            ["/MediaBox"] = new JsonArray(0, 0, width, height),
            ["/Resources"] = new JsonObject { ["/XObject"] = new JsonObject { ["/P"] = document.AddStream(image, file) } },
            ["/Contents"] = document.AddStream([], Encoding.ASCII.GetBytes(content)),
        };
    }

    // As shown, in points: the crop box within the media box, as pdf.js computes it, turned and scaled.
    static (double Width, double Height) Size(Document document, JsonObject page)
    {
        double Number(string name, double otherwise) => document.Value(page[name]) is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? v.GetValue<double>() : otherwise;
        double[]? Rectangle(string name)
        {
            var sides = document.Items(page[name]).Select(document.Value).ToList();
            if (sides.Count != 4 || sides.Any(n => n?.GetValueKind() != JsonValueKind.Number)) return null;
            var v = sides.Select(n => n!.GetValue<double>()).ToArray();
            double[] r = [Math.Min(v[0], v[2]), Math.Min(v[1], v[3]), Math.Max(v[0], v[2]), Math.Max(v[1], v[3])];
            return r[2] > r[0] && r[3] > r[1] ? r : null;
        }
        var media = Rectangle("/MediaBox") ?? [0, 0, 612, 792];
        var crop = Rectangle("/CropBox") ?? media;
        double[] both = [Math.Max(media[0], crop[0]), Math.Max(media[1], crop[1]), Math.Min(media[2], crop[2]), Math.Min(media[3], crop[3])];
        var box = both[2] > both[0] && both[3] > both[1] ? both : media;
        var unit = Number("/UserUnit", 1) is > 0 and var u ? u : 1;
        var (w, h) = (Math.Round((box[2] - box[0]) * unit, 4), Math.Round((box[3] - box[1]) * unit, 4));
        var rotate = Number("/Rotate", 0);
        return rotate % 90 == 0 && rotate % 180 != 0 ? (h, w) : (w, h);
    }

    static JsonObject Only(JsonObject dictionary, string[] keys) => new(dictionary.Where(p => keys.Contains(p.Key, StringComparer.Ordinal)).ToDictionary(p => p.Key, p => p.Value?.DeepClone()));

    // ---- Annotations, links and fields of the pages left alone ----

    // What stays of an annotation; null: nothing.
    static JsonObject? Annotation(Document document, JsonObject source, Dictionary<string, JsonNode?> destinations)
    {
        var annotation = (JsonObject)source.DeepClone();
        var subtype = (string?)document.Value(annotation["/Subtype"]);
        if (!s_annotations.Contains(subtype, StringComparer.Ordinal)) return null;
        if (subtype == "/Widget" && FieldType(document, annotation) == "/Sig")
        {
            // The document is no longer the one that was signed: only what the signature looks like stays.
            var sides = document.Items(annotation["/Rect"]).Select(n => document.Value(n)!.GetValue<double>()).ToArray();
            if (annotation["/AP"] is null || sides is not [var x0, var y0, var x1, var y1] || x0 == x1 || y0 == y1) return null;
            var stamp = Only(annotation, ["/Type", "/Rect", "/AP", "/AS", "/F"]);
            stamp["/Subtype"] = "/Stamp";
            return stamp;
        }
        var destination = annotation["/Dest"];
        var action = document.Dictionary(annotation["/A"]);
        foreach (var key in (string[])["/Dest", "/A", "/AA", "/AF", "/StructParent", "/PieceInfo"]) annotation.Remove(key);
        if (destination is not null && Destination(document, destination, destinations) is { } target) annotation["/Dest"] = target;
        switch ((string?)document.Value(action?["/S"]))
        {
            case "/GoTo" when Destination(document, action!["/D"], destinations) is { } place:
                annotation["/Dest"] = place;
                break;
            case "/URI":
                annotation["/A"] = new JsonObject { ["/S"] = "/URI", ["/URI"] = document.Value(action!["/URI"])?.DeepClone() };
                break;
            case "/Named":
                annotation["/A"] = new JsonObject { ["/S"] = "/Named", ["/N"] = document.Value(action!["/N"])?.DeepClone() };
                break;
        }
        return annotation;
    }

    static string? FieldType(Document document, JsonObject? field)
    {
        for (var i = 0; i < 64 && field is not null; i++, field = document.Dictionary(field["/Parent"]))
        {
            if (field["/FT"] is { } type) return (string?)document.Value(type);
        }
        return null;
    }

    // Named destinations are written out where they are used: the names, often titles, are not kept.
    static Dictionary<string, JsonNode?> Destinations(Document document, JsonObject catalog)
    {
        var names = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var (name, value) in document.Dictionary(catalog["/Dests"]) ?? []) names[name] = value;
        var nodes = new Stack<JsonNode?>([document.Dictionary(catalog["/Names"])?["/Dests"]]);
        for (var i = 0; i < 100_000 && nodes.TryPop(out var node); i++)
        {
            if (document.Dictionary(node) is not { } tree) continue;
            foreach (var kid in document.Items(tree["/Kids"])) nodes.Push(kid);
            var pairs = document.Items(tree["/Names"]);
            for (var n = 0; n + 1 < pairs.Count; n += 2)
            {
                if (document.Value(pairs[n]) is JsonValue key && key.GetValueKind() == JsonValueKind.String) names.TryAdd((string)key!, pairs[n + 1]);
            }
        }
        return names;
    }

    static JsonArray? Destination(Document document, JsonNode? node, Dictionary<string, JsonNode?> destinations)
    {
        node = document.Value(node);
        if (node is JsonValue name && name.GetValueKind() == JsonValueKind.String) node = document.Value(destinations.GetValueOrDefault((string)name!));
        if (node is JsonObject dictionary) node = document.Value(dictionary["/D"]);
        if (node is not JsonArray { Count: > 0 } place || !Document.IsReference(place[0]) || !document.Pages.Contains((string)place[0]!)) return null;
        // A page, a way to show it and numbers: no text.
        return place.Skip(1).All(n => n is null || n.GetValueKind() == JsonValueKind.Number || n.GetValueKind() == JsonValueKind.String && ((string)n!).StartsWith('/')) ? (JsonArray)place.DeepClone() : null;
    }

    // The form, with the fields shown by the pages left alone only.
    static JsonObject? Fields(Document document, JsonObject? form, HashSet<string> widgets)
    {
        if (form is null) return null;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        bool Keep(JsonNode? node)
        {
            if (!Document.IsReference(node) || !visited.Add((string)node!) || document.Dictionary(node) is not { } field) return false;
            if (document.Value(field["/Kids"]) is not JsonArray kids) return widgets.Contains((string)node!);
            var kept = new JsonArray([.. kids.Where(Keep).Select(k => k!.DeepClone())]);
            if (kept.Count == 0) return false;
            var copy = (JsonObject)field.DeepClone();
            copy.Remove("/AA");
            copy["/Kids"] = kept;
            if (kept.Count < kids.Count && !IsTextOrChoice(document, copy)) KeepShownChoice(document, copy, kept);
            document.Set((string)node!, copy);
            return true;
        }
        var fields = new JsonArray([.. document.Items(form["/Fields"]).Where(Keep).Select(f => f!.DeepClone())]);
        if (fields.Count == 0) return null;
        var result = Only(form, ["/DA", "/Q", "/NeedAppearances"]);
        result["/Fields"] = fields;
        if (document.Dictionary(form["/DR"])?["/Font"] is { } fonts) result["/DR"] = new JsonObject { ["/Font"] = fonts.DeepClone() };
        return result;
    }

    static bool IsTextOrChoice(Document document, JsonObject field) =>
        document.Value(field["/FT"]) is JsonValue type && type.GetValueKind() == JsonValueKind.String && (string)type! is "/Tx" or "/Ch";

    // Buttons of one group each name a choice, and some were on blacked-out pages: the group keeps the choice its widgets left show
    // (their appearance state) and drops its default and option names, which may name the buttons that are gone.
    static void KeepShownChoice(Document document, JsonObject field, JsonArray kept)
    {
        field.Remove("/DV");
        field.Remove("/Opt");
        string? shown = null;
        foreach (var kid in kept)
        {
            if (document.Value(document.Dictionary(kid)?["/AS"]) is JsonValue state && state.GetValueKind() == JsonValueKind.String && (string)state! != "/Off")
            {
                shown = (string)state!;
                break;
            }
        }
        if (shown is null) field.Remove("/V");
        else field["/V"] = shown;
    }

    // The layers the pages left alone use, shown or hidden as before.
    static JsonObject? Layers(Document document, JsonObject? properties, HashSet<string> used)
    {
        JsonArray Used(JsonNode? list) => [.. document.Items(list).Where(n => Document.IsReference(n) && used.Contains((string)n!)).Select(n => n!.DeepClone())];
        var layers = Used(properties?["/OCGs"]);
        if (layers.Count == 0) return null;
        var source = document.Dictionary(properties!["/D"]) ?? [];
        var state = Only(source, ["/BaseState", "/Intent"]);
        foreach (var key in (string[])["/ON", "/OFF", "/Locked"])
        {
            if (source.ContainsKey(key)) state[key] = Used(source[key]);
        }
        // The list shown to the user: its headings are text, and go.
        var listed = new JsonArray();
        var order = new Stack<JsonNode?>(document.Items(source["/Order"]).Reverse());
        for (var i = 0; i < 100_000 && order.TryPop(out var node); i++)
        {
            if (Document.IsReference(node) && used.Contains((string)node!))
            {
                listed.Add((JsonNode)(string)node!);
                continue;
            }
            foreach (var child in document.Items(node).Reverse()) order.Push(child);
        }
        state["/Order"] = listed;
        var events = document.Items(source["/AS"]).Select(document.Dictionary).OfType<JsonObject>().Select(a =>
        {
            var copy = Only(a, ["/Event", "/Category"]);
            copy["/OCGs"] = Used(a["/OCGs"]);
            return (JsonNode)copy;
        }).ToArray();
        if (events.Length > 0) state["/AS"] = new JsonArray(events);
        return new JsonObject { ["/OCGs"] = layers, ["/D"] = state };
    }

    // ---- What pages share ----

    // The other pages with some of their content in common: what one shows, the other may hide outside its visible box. A stream that draws nothing
    // does not count.
    async Task<HashSet<int>> SharingContentAsync(string dir, Document document, HashSet<int> pages, CancellationToken cancellation)
    {
        var contents = pages.Where(p => p >= 1 && p <= document.Pages.Count).SelectMany(p => document.Contents[p - 1]).ToHashSet(StringComparer.Ordinal);
        var others = Enumerable.Range(1, document.Pages.Count).Where(p => !pages.Contains(p))
            .Select(p => (Page: p, Shared: document.Contents[p - 1].Where(contents.Contains).ToList())).Where(p => p.Shared.Count > 0).ToList();
        if (others.Count == 0) return [];
        var empty = new HashSet<string>(StringComparer.Ordinal);
        await DecodeAsync(dir, others.SelectMany(p => p.Shared), (reference, data) =>
        {
            if (data.AsSpan().IndexOfAnyExcept("0123456789+-. \t\r\n\f\0qQcm"u8) < 0) empty.Add(reference);
        }, cancellation).ConfigureAwait(false);
        return [.. others.Where(p => !p.Shared.All(empty.Contains)).Select(p => p.Page)];
    }

    // One list of resources often serves every page: each page left alone keeps only the names its own content uses. The same inside its forms,
    // patterns and drawn fonts. seen: what the redacted pages reached; without anything in common there is nothing to do.
    async Task PruneAsync(string dir, Document document, IReadOnlyList<string> left, HashSet<string> seen, CancellationToken cancellation)
    {
        var reachable = document.Reachable(left);
        if (!reachable.Overlaps(seen)) return;
        var contents = document.Pages.Zip(document.Contents).Where(p => left.Contains(p.First)).ToDictionary(p => p.First, p => p.Second, StringComparer.Ordinal);
        bool Draws(string reference)
        {
            var d = document.Dictionary(reference)!;
            return d.ContainsKey("/Resources") || d.ContainsKey("/PatternType") || (string?)document.Value(d["/Subtype"]) == "/Form";
        }
        var drawn = reachable.Select(r => document.Dictionary(document.Dictionary((JsonNode)r)?["/CharProcs"])).OfType<JsonObject>().SelectMany(Streams);
        var streams = contents.Values.SelectMany(c => c).Concat(drawn).Concat(reachable.Where(r => document.IsStream(r) && Draws(r))).ToHashSet(StringComparer.Ordinal);
        var names = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        await DecodeAsync(dir, streams, (reference, data) => names[reference] = Names(data), cancellation).ConfigureAwait(false);
        new Pruner(document, contents, names).Run(left);
    }

    static IEnumerable<string> Streams(JsonObject procedures) => procedures.Where(p => Document.IsReference(p.Value)).Select(p => (string)p.Value!);

    // contents: the streams of each page; names: those written in each stream.
    sealed class Pruner(Document document, Dictionary<string, IReadOnlyList<string>> contents, Dictionary<string, HashSet<string>> names)
    {
        readonly HashSet<string> _visited = new(StringComparer.Ordinal);

        public void Run(IReadOnlyList<string> pages)
        {
            foreach (var page in pages) Enter(page);
        }

        void Enter(string reference)
        {
            if (document.Dictionary((JsonNode)reference) is { } dictionary)
            {
                var copy = (JsonObject)dictionary.DeepClone();
                Visit(copy, reference);
                document.SetDictionary(reference, copy);
            }
            else Visit(document.Value((JsonNode)reference), null);
        }

        void Visit(JsonNode? node, string? reference)
        {
            if (Document.IsReference(node))
            {
                var next = (string)node!;
                if (!document.Pages.Contains(next) && _visited.Add(next)) Enter(next);
            }
            else if (node is JsonArray array)
            {
                foreach (var item in array) Visit(item, null);
            }
            else if (node is JsonObject dictionary)
            {
                if (dictionary.ContainsKey("/Resources")) dictionary["/Resources"] = Kept(document.Dictionary(dictionary["/Resources"]) ?? [], ContentOf(dictionary, reference));
                foreach (var (key, value) in dictionary.ToList())
                {
                    if (key != "/Parent" || reference is null || !contents.ContainsKey(reference)) Visit(value, null);
                }
            }
        }

        IEnumerable<string> ContentOf(JsonObject dictionary, string? reference)
        {
            if (reference is not null && contents.TryGetValue(reference, out var page)) return page;
            if (reference is not null && names.ContainsKey(reference)) return [reference];
            return document.Dictionary(dictionary["/CharProcs"]) is { } procedures ? Streams(procedures) : throw new FormatException("resources of an unknown kind");
        }

        JsonObject Kept(JsonObject resources, IEnumerable<string> content)
        {
            var used = Used(content, resources, []);
            var kept = new JsonObject();
            foreach (var (kind, list) in resources)
            {
                if (document.Dictionary(list) is not { } entries) continue;
                // Default colours are used without being named.
                var some = entries.Where(e => used.Contains(Name(e.Key)) || kind == "/ColorSpace" && e.Key.StartsWith("/Default", StringComparison.Ordinal)).ToDictionary(e => e.Key, e => e.Value?.DeepClone());
                if (some.Count > 0) kept[kind] = new JsonObject(some);
            }
            return kept;
        }

        // The names used by a content, and by the forms and drawn fonts it uses that have no resources of their own: they take its.
        HashSet<string> Used(IEnumerable<string> streams, JsonObject resources, HashSet<string> done)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var stream in streams.Where(done.Add)) used.UnionWith(names.TryGetValue(stream, out var own) ? own : throw new FormatException("content not read"));
            foreach (var kind in (string[])["/XObject", "/Font"])
            {
                foreach (var (name, value) in document.Dictionary(resources[kind]) ?? [])
                {
                    if (!used.Contains(Name(name)) || document.Dictionary(value) is not { } dictionary || dictionary.ContainsKey("/Resources")) continue;
                    if (document.Dictionary(dictionary["/CharProcs"]) is { } procedures) used.UnionWith(Used(Streams(procedures).Where(s => !done.Contains(s)), resources, done));
                    else if (Document.IsReference(value) && names.ContainsKey((string)value!) && !done.Contains((string)value!)) used.UnionWith(Used([(string)value!], resources, done));
                }
            }
            return used;
        }
    }

    // Every name written in a content. One found in a text or in the data of a picture counts too: something may stay that nothing draws, nothing is missing.
    static HashSet<string> Names(ReadOnlySpan<byte> content)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = content.IndexOf((byte)'/'); i >= 0; i = content.IndexOf((byte)'/'))
        {
            content = content[(i + 1)..];
            var end = content.IndexOfAny("\0\t\n\f\r ()<>[]{}/%"u8);
            names.Add(Name("/" + Encoding.Latin1.GetString(end < 0 ? content : content[..end])));
        }
        return names;
    }

    // A name as its bytes: in a content, "#49" is an I; in qpdf's JSON, a name is UTF-8 or, when it is not, "n:/..." with the same "#49".
    static string Name(string name)
    {
        var escaped = name.StartsWith("n:", StringComparison.Ordinal) ? name[2..] : name.Any(c => c > 0xFF) ? Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(name)) : name;
        if (!escaped.Contains('#', StringComparison.Ordinal)) return escaped;
        var plain = new StringBuilder();
        for (var i = 0; i < escaped.Length; i++)
        {
            if (escaped[i] == '#' && i + 2 < escaped.Length && int.TryParse(escaped.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
            {
                plain.Append((char)code);
                i += 2;
            }
            else plain.Append(escaped[i]);
        }
        return plain.ToString();
    }

    // ---- The judge of the result ----

    // The file read again: the redacted pages hold their picture only, and nothing is at the top of the document that was not put there.
    static void Check(Document written, HashSet<int> replaced)
    {
        static void Expect(bool ok, string what)
        {
            if (!ok) throw new FormatException("result refused: " + what);
        }
        static bool Within(JsonObject? dictionary, string[] keys) => dictionary is not null && dictionary.All(p => keys.Contains(p.Key, StringComparer.Ordinal));
        Expect(Within(written.Trailer, s_trailer), "trailer");
        Expect(written.Trailer["/Info"] is null || written.Dictionary(written.Trailer["/Info"])!.All(p => p.Key.StartsWith(Label, StringComparison.Ordinal)), "properties");
        var catalog = written.Dictionary(written.Trailer["/Root"]);
        Expect(Within(catalog, s_catalog), "catalog");
        // One tree of one level: its kids are the pages.
        Expect(Within(written.Dictionary(catalog!["/Pages"]), s_tree) && written.Items(written.Dictionary(catalog["/Pages"])!["/Kids"]).Select(k => (string?)k).SequenceEqual(written.Pages), "tree of the pages");
        for (var page = 1; page <= written.Pages.Count; page++)
        {
            var reference = written.Pages[page - 1];
            var dictionary = written.Dictionary((JsonNode)reference);
            Expect(Within(dictionary, replaced.Contains(page) ? s_picturePage : s_page) && (string?)dictionary!["/Parent"] == (string?)catalog["/Pages"], "page");
            if (!replaced.Contains(page)) continue;
            // Its content and its picture, two objects.
            Expect(written.Reachable([reference]).Count == 2, "objects of a picture");
            Expect(written.Dictionary(dictionary!["/Resources"]) is { Count: 1 } resources && written.Dictionary(resources["/XObject"]) is { Count: 1 } drawn
                && Within(written.Dictionary(drawn.First().Value), [.. s_image, "/Length"]) && Within(written.Dictionary(dictionary["/Contents"]), ["/Filter", "/DecodeParms", "/Length"]), "picture");
        }
    }

    // ---- qpdf ----

    async Task<QpdfResult> QpdfAsync(string dir, IReadOnlyList<string> args, CancellationToken cancellation, int limit = QpdfRunner.MaxOutputBytes)
    {
        var r = await qpdf.RunAsync(args, dir, cancellation, limit).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        // Exit 3: a damaged file that qpdf repaired; said to the user, and the copy is checked like any other.
        if (r.Outcome is not (QpdfOutcome.Success or QpdfOutcome.SuccessWithWarnings)) throw new FormatException($"qpdf {r.Outcome} {r.ExitCode} {r.Stderr}");
        if (r.StdoutBytes.Length >= limit) throw new FormatException("qpdf output too large");
        return r;
    }

    async Task<Document> ReadAsync(string dir, string file, int pages, CancellationToken cancellation)
    {
        var document = new Document(await JsonAsync(dir, ["--json=2", "--json-key=qpdf", "--json-key=pages", "--json-stream-data=none", file], cancellation).ConfigureAwait(false));
        return document.Pages.Count == pages ? document : throw new FormatException("page count " + document.Pages.Count.ToString(CultureInfo.InvariantCulture));
    }

    async Task<JsonObject> JsonAsync(string dir, IReadOnlyList<string> args, CancellationToken cancellation)
    {
        var r = await QpdfAsync(dir, args, cancellation, FlattenVerifier.MaxJsonBytes).ConfigureAwait(false);
        return JsonNode.Parse(r.StdoutBytes, documentOptions: new JsonDocumentOptions { MaxDepth = 64 }) as JsonObject ?? throw new FormatException("no object");
    }

    // The content of streams, decompressed by qpdf into files, read one at a time. One that qpdf cannot decompress stops everything: what it uses
    // cannot be told.
    async Task DecodeAsync(string dir, IEnumerable<string> references, Action<string, byte[]> read, CancellationToken cancellation)
    {
        var wanted = references.Distinct(StringComparer.Ordinal).ToList();
        if (wanted.Count == 0) return;
        List<string> args =
        [
            "--json=2", "--json-key=qpdf", "--decode-level=generalized", "--json-stream-data=file", "--json-stream-prefix=content",
            .. wanted.Select(r => "--json-object=" + r.Split(' ')[0]), Whole,
        ];
        await File.WriteAllTextAsync(Path.Combine(dir, Arguments), string.Join('\n', args) + "\n", new UTF8Encoding(false), cancellation).ConfigureAwait(false);
        var objects = (JsonObject)(await JsonAsync(dir, ["@" + Arguments], cancellation).ConfigureAwait(false))["qpdf"]![1]!;
        foreach (var reference in wanted)
        {
            if (objects["obj:" + reference]?["stream"] is not JsonObject stream || stream["dict"]!.AsObject().ContainsKey("/Filter")) throw new FormatException("content not decompressed");
            var path = Path.Combine(dir, "content-" + reference.Split(' ')[0]);
            read(reference, await File.ReadAllBytesAsync(path, cancellation).ConfigureAwait(false));
            File.Delete(path);
        }
    }

    // The objects of a document as qpdf's JSON gives them, and the changes made to them.
    sealed class Document
    {
        readonly JsonObject _objects;
        readonly HashSet<string> _changed = new(StringComparer.Ordinal);
        readonly HashSet<string> _pages;
        int _next;

        public Document(JsonObject json)
        {
            Head = json["qpdf"]![0]!;
            _objects = (JsonObject)json["qpdf"]![1]!;
            _next = Head["maxobjectid"]!.GetValue<int>() + 1;
            var pages = json["pages"]!.AsArray();
            Pages = [.. pages.Select(p => (string)p!["object"]!)];
            _pages = Pages.ToHashSet(StringComparer.Ordinal);
            Contents = [.. pages.Select(p => (IReadOnlyList<string>)[.. p!["contents"]!.AsArray().Select(c => (string)c!)])];
        }

        public static Document Empty() => new(new JsonObject
        {
            ["qpdf"] = new JsonArray(
                new JsonObject { ["jsonversion"] = 2, ["pdfversion"] = "1.7", ["pushedinheritedpageresources"] = false, ["calledgetallpages"] = false, ["maxobjectid"] = 0 },
                new JsonObject()),
            ["pages"] = new JsonArray(),
        });

        public JsonNode Head { get; }
        public IReadOnlyList<string> Pages { get; }
        // The content streams of each page.
        public IReadOnlyList<IReadOnlyList<string>> Contents { get; }
        public JsonObject Trailer => (JsonObject)_objects["trailer"]!["value"]!;

        // Text is "u:..." or "b:..." and a name "/...": nothing else looks like this.
        public static bool IsReference(JsonNode? node) => node is JsonValue v && v.GetValueKind() == JsonValueKind.String && (string)v! is [>= '0' and <= '9', .., ' ', 'R'];

        public bool IsStream(string reference) => _objects["obj:" + reference]?["stream"] is JsonObject;

        public JsonNode? Value(JsonNode? node)
        {
            for (var i = 0; i < 64 && IsReference(node); i++)
            {
                var o = _objects["obj:" + (string)node!];
                node = o?["stream"] is { } stream ? stream["dict"] : o?["value"];
            }
            return node;
        }

        public JsonObject? Dictionary(JsonNode? node) => Value(node) as JsonObject;

        public IReadOnlyList<JsonNode?> Items(JsonNode? node) => Value(node) is JsonArray array ? [.. array] : [];

        // Everything these pages lead to, the other pages left out. No other name is skipped: a picture may be called "/P" or "/Parent".
        public HashSet<string> Reachable(IEnumerable<string> pages)
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            var nodes = new Stack<JsonNode?>(pages.SelectMany(r => Dictionary((JsonNode)r)!.Where(p => p.Key != "/Parent").Select(p => p.Value)));
            while (nodes.TryPop(out var node))
            {
                if (IsReference(node))
                {
                    var reference = (string)node!;
                    if (!_pages.Contains(reference) && found.Add(reference)) nodes.Push(Value(node));
                }
                else if (node is JsonArray array)
                {
                    foreach (var item in array) nodes.Push(item);
                }
                else if (node is JsonObject dictionary)
                {
                    foreach (var (_, value) in dictionary) nodes.Push(value);
                }
            }
            return found;
        }

        public void Set(string reference, JsonNode? value)
        {
            _objects["obj:" + reference] = new JsonObject { ["value"] = value };
            _changed.Add("obj:" + reference);
        }

        // Of a stream: its data stays as it is.
        public void SetDictionary(string reference, JsonObject dictionary)
        {
            if (!IsStream(reference))
            {
                Set(reference, dictionary);
                return;
            }
            dictionary.Remove("/Length");
            _objects["obj:" + reference]!["stream"]!["dict"] = dictionary;
            _changed.Add("obj:" + reference);
        }

        public void SetTrailer(JsonObject value)
        {
            _objects["trailer"] = new JsonObject { ["value"] = value };
            _changed.Add("trailer");
        }

        public string Add(JsonNode? value)
        {
            var reference = NextReference();
            Set(reference, value);
            return reference;
        }

        public string AddStream(JsonObject dictionary, byte[] data)
        {
            using var packed = new MemoryStream();
            using (var z = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(data);
            dictionary["/Filter"] = "/FlateDecode";
            return AddStream(new JsonObject { ["dict"] = dictionary, ["data"] = Convert.ToBase64String(packed.ToArray()) });
        }

        // file: in the private folder, its data already as the dictionary says.
        public string AddStream(JsonObject dictionary, string file) => AddStream(new JsonObject { ["dict"] = dictionary, ["datafile"] = file });

        string AddStream(JsonObject stream)
        {
            var reference = NextReference();
            _objects["obj:" + reference] = new JsonObject { ["stream"] = stream };
            _changed.Add("obj:" + reference);
            return reference;
        }

        string NextReference() => (_next++).ToString(CultureInfo.InvariantCulture) + " 0 R";

        // stays: for the dictionary of a stream, the keys to keep.
        public void CleanStreams(Func<JsonObject, Func<string, bool>> stays)
        {
            foreach (var (name, o) in _objects.ToList())
            {
                if (o?["stream"]?["dict"] is not JsonObject dictionary) continue;
                var stay = stays(dictionary);
                var leave = dictionary.Select(p => p.Key).Where(k => k != "/Length" && !stay(k)).ToList();
                if (leave.Count == 0) continue;
                foreach (var key in leave) dictionary.Remove(key);
                dictionary.Remove("/Length");
                _changed.Add(name);
            }
        }

        public JsonObject Changes() => new(_changed.ToDictionary(n => n, n => _objects[n]?.DeepClone()));
    }
}
