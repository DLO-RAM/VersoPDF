using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Xunit;
using VersoPdf.Testing;

namespace VersoPdf.Facts;

public sealed record FieldFact(string Name, string? Value, int Page);

// Dest: the 1-based output page an explicit destination points at; null for a named destination or a dangling one.
public sealed record AnnotFact(int Page, string Subtype, string? Contents, bool HasAppearance, int? Dest);

// The structure and the text of a PDF as the file says it (the common oracle):
// qpdf --json=2 --json-stream-data=none, qpdf --check, mutool draw -F txt per page, and a search in the raw bytes and in every
// decompressed stream. Used by VersoPdf.IntegrationTests and, linked in, by VersoPdf.E2E. Not a PDF parser: it asks the real tools.
// Needs the published qpdf (artifacts/app/qpdf, build.ps1 publish) and mutool (artifacts/mutool, build.ps1 test).
public sealed class PdfFacts
{
    static readonly string Root = Repo.Root;
    public static readonly string QpdfExe = Path.Combine(Root, "artifacts", "app", "qpdf", "qpdf.exe");
    public static readonly string MutoolExe = Repo.MutoolExe;

    readonly JsonElement _json;
    readonly Dictionary<string, JsonElement> _objects = new(StringComparer.Ordinal);
    readonly byte[] _bytes;
    readonly string _decoded;

    public int Pages { get; }
    public IReadOnlyList<string> PageTexts { get; }
    public IReadOnlyList<FieldFact> Fields { get; }
    public IReadOnlyList<string> Labels { get; }
    public IReadOnlyList<int> Rotate { get; }
    public IReadOnlyList<AnnotFact> Annotations { get; }
    public IReadOnlySet<string> CatalogKeys { get; }
    public string? Id0 { get; }
    public string Encryption { get; }
    public int CheckExitCode { get; }

    public static PdfFacts Of(string path) => new(path, File.ReadAllBytes(path));

    // Written to a temporary file next to nothing the user owns; the file is removed once the facts are read.
    public static PdfFacts Of(byte[] bytes)
    {
        var dir = Path.Combine(Path.GetTempPath(), "versopdf-facts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "facts.pdf");
            File.WriteAllBytes(path, bytes);
            return new PdfFacts(path, bytes);
        }
        finally
        {
            try
            {
                Directory.Delete(dir, true);
            }
            catch (IOException) { }
        }
    }

    PdfFacts(string path, byte[] bytes)
    {
        _bytes = bytes;
        var run = Run(QpdfExe, "--json=2", "--json-stream-data=none", path);
        Assert.True(run.Code is 0 or 3, $"qpdf --json exit {run.Code}: {run.Err}");
        _json = JsonDocument.Parse(run.Out).RootElement.Clone();
        foreach (var o in _json.GetProperty("qpdf")[1].EnumerateObject().Where(o => o.Name.StartsWith("obj:", StringComparison.Ordinal)))
        {
            if (o.Value.TryGetProperty("stream", out var s) && s.TryGetProperty("dict", out var d)) _objects[o.Name[4..]] = d;
            else if (o.Value.TryGetProperty("value", out var v)) _objects[o.Name[4..]] = v;
        }
        var pageObjects = _json.GetProperty("pages").EnumerateArray().Select(p => p.GetProperty("object").GetString()!).ToList();
        Pages = pageObjects.Count;
        Labels = [.. _json.GetProperty("pages").EnumerateArray().Select(Label)];
        Rotate = [.. pageObjects.Select(o => Resolve(_objects[o]).TryGetProperty("/Rotate", out var r) && r.ValueKind == JsonValueKind.Number ? r.GetInt32() : 0)];
        Annotations = [.. pageObjects.SelectMany((o, i) => AnnotsOf(_objects[o], i + 1, pageObjects))];
        Fields = _json.TryGetProperty("acroform", out var form) && form.TryGetProperty("fields", out var fields)
            ? [.. fields.EnumerateArray().Select(f => new FieldFact(f.GetProperty("fullname").GetString()!, Value(f), f.GetProperty("pageposfrom1").GetInt32()))]
            : [];
        var trailer = _json.GetProperty("qpdf")[1].GetProperty("trailer").GetProperty("value");
        CatalogKeys = trailer.TryGetProperty("/Root", out var root) && _objects.TryGetValue(root.GetString()!, out var catalog)
            ? catalog.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal)
            : [];
        Id0 = trailer.TryGetProperty("/ID", out var id) && id.GetArrayLength() > 0 ? id[0].GetString() : null;
        Encryption = Run(QpdfExe, "--show-encryption", path).Out;
        CheckExitCode = Run(QpdfExe, "--check", path).Code;
        var qdf = Path.Combine(Path.GetTempPath(), "versopdf-facts-" + Guid.NewGuid().ToString("N") + ".qdf");
        try
        {
            Assert.True(Run(QpdfExe, "--qdf", "--object-streams=disable", path, qdf).Code is 0 or 3, "qpdf --qdf failed");
            _decoded = Encoding.Latin1.GetString(File.ReadAllBytes(qdf));
        }
        finally
        {
            File.Delete(qdf);
        }
        PageTexts = [.. Enumerable.Range(1, Pages).Select(n => Run(MutoolExe, "draw", "-F", "txt", "-o", "-", path, n.ToString(System.Globalization.CultureInfo.InvariantCulture)).Out)];
    }

    // True when the text is anywhere in the raw bytes or in any stream once decompressed (object streams opened too).
    public bool BytesContain(string text) =>
        Encoding.Latin1.GetString(_bytes).Contains(text, StringComparison.Ordinal) || _decoded.Contains(text, StringComparison.Ordinal);

    public bool RawContains(string text) => Encoding.Latin1.GetString(_bytes).Contains(text, StringComparison.Ordinal);

    public static (int Code, string Out, string Err) Run(string exe, params string[] args)
    {
        Assert.True(File.Exists(exe), exe + " missing (build.ps1 restore / publish)");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        psi.StandardOutputEncoding = Encoding.UTF8;
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        Assert.True(p.WaitForExit(60_000), exe + " timed out");
        return (p.ExitCode, o.Result, e.Result);
    }

    JsonElement Resolve(JsonElement e) => e.ValueKind == JsonValueKind.String && e.GetString() is { } r && _objects.TryGetValue(r, out var v) ? v : e;

    static string? Value(JsonElement field) =>
        field.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? Plain(v.GetString()!) : null;

    // qpdf JSON v2 text strings: "u:<text>" (unicode); names stay "/Yes".
    static string Plain(string s) => s.StartsWith("u:", StringComparison.Ordinal) ? s[2..] : s;

    // The page's label as a viewer shows it: prefix + number in the style of the range ("A-3", "ii"). qpdf gives the dictionary of the
    // page with /St already moved to the page's own number.
    static string Label(JsonElement page)
    {
        if (!page.TryGetProperty("label", out var l) || l.ValueKind != JsonValueKind.Object) return "";
        var prefix = l.TryGetProperty("/P", out var p) ? Plain(p.GetString()!) : "";
        var number = l.TryGetProperty("/St", out var st) ? st.GetInt32() : 1;
        var style = l.TryGetProperty("/S", out var s) ? s.GetString() : null;
        return prefix + style switch { "/D" => number.ToString(System.Globalization.CultureInfo.InvariantCulture), "/r" => Roman(number).ToLowerInvariant(), "/R" => Roman(number), _ => "" };
    }

    static string Roman(int n)
    {
        var sb = new StringBuilder();
        foreach (var (value, text) in new[] { (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I") })
            for (; n >= value; n -= value) sb.Append(text);
        return sb.ToString();
    }

    IEnumerable<AnnotFact> AnnotsOf(JsonElement pageDict, int number, List<string> pageObjects)
    {
        if (!pageDict.TryGetProperty("/Annots", out var annots) || Resolve(annots) is not { ValueKind: JsonValueKind.Array } list) yield break;
        foreach (var a in list.EnumerateArray())
        {
            var dict = Resolve(a);
            if (dict.ValueKind != JsonValueKind.Object) continue;
            var subtype = dict.TryGetProperty("/Subtype", out var st) ? st.GetString()!.TrimStart('/') : "";
            var contents = dict.TryGetProperty("/Contents", out var c) && c.ValueKind == JsonValueKind.String ? Plain(c.GetString()!) : null;
            var hasAp = dict.TryGetProperty("/AP", out var ap) && Resolve(ap).ValueKind == JsonValueKind.Object;
            int? dest = null;
            if (dict.TryGetProperty("/Dest", out var d) && d.ValueKind == JsonValueKind.Array && d.GetArrayLength() > 0 && d[0].ValueKind == JsonValueKind.String)
            {
                var index = pageObjects.IndexOf(d[0].GetString()!);
                if (index >= 0) dest = index + 1;
            }
            yield return new AnnotFact(number, subtype, contents, hasAp, dest);
        }
    }
}
