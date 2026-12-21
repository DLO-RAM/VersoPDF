using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using VersoPdf.Documents;

namespace VersoPdf.Flatten;

// F6, F14: qpdf takes a flattened annotation off its page, but the annotation stays in the file, with the text and the author of its
// comment, as long as anything refers to it: its popup, left on the page (/Parent), or the structure of a tagged document (/OBJR), as
// Word and Acrobat write it. Nothing shows it, and anyone can read it. The popups without their annotation are taken off the pages, and
// every comment annotation that is on no page loses its texts, whatever refers to it. An annotation still on a page keeps everything.
public static class HiddenComments
{
    static readonly string[] s_texts = ["/Contents", "/RC", "/Subj", "/T", "/Popup", "/Parent"];
    // Only JSON for qpdf: nothing is escaped for HTML.
    static readonly JsonSerializerOptions s_plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // The input of qpdf --update-from-json for the output read (--json-key=pages, --json-key=qpdf), or null when nothing is hidden.
    public static byte[]? Update(Stream json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var parsed = QpdfJson.Read(json) ?? throw new FormatException("too large");
        var changed = new JsonObject();
        var onPages = new HashSet<string>(StringComparer.Ordinal);
        foreach (var page in parsed.Root.GetProperty("pages").EnumerateArray())
        {
            var pageRef = page.GetProperty("object").GetString()!;
            if (!parsed.Resolve(page.GetProperty("object")).TryGetProperty("/Annots", out var annots) || parsed.Resolve(annots) is not { ValueKind: JsonValueKind.Array } list) continue;
            var onPage = list.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.String).Select(a => a.GetString()!).ToHashSet(StringComparer.Ordinal);
            var kept = list.EnumerateArray().Where(a => !IsOrphanPopup(parsed, a, onPage)).ToArray();
            onPages.UnionWith(kept.Where(k => k.ValueKind == JsonValueKind.String).Select(k => k.GetString()!));
            if (kept.Length == list.GetArrayLength()) continue;
            var array = new JsonArray([.. kept.Select(k => JsonNode.Parse(k.GetRawText()))]);
            if (annots.ValueKind == JsonValueKind.String)
                Set(annots.GetString()!, array);
            else
            {
                var dictionary = JsonNode.Parse(parsed.Resolve(page.GetProperty("object")).GetRawText())!.AsObject();
                dictionary["/Annots"] = array;
                Set(pageRef, dictionary);
            }
        }
        foreach (var (name, value) in parsed.Objects)
        {
            if (onPages.Contains(name) || value.ValueKind != JsonValueKind.Object || !IsComment(parsed.Subtype(value)) || !s_texts.Any(t => value.TryGetProperty(t, out _))) continue;
            var dictionary = JsonNode.Parse(value.GetRawText())!.AsObject();
            foreach (var text in s_texts) dictionary.Remove(text);
            Set(name, dictionary);
        }
        if (changed.Count == 0) return null;
        var head = JsonNode.Parse(parsed.Root.GetProperty("qpdf")[0].GetRawText());
        return JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["qpdf"] = new JsonArray(head, changed) }, s_plain);

        void Set(string name, JsonNode value) => changed["obj:" + name] = new JsonObject { ["value"] = value };
    }

    static bool IsComment(string subtype) => subtype == "Popup" || MarkupScan.MarkupSubtypes.Contains(subtype, StringComparer.Ordinal);

    static bool IsOrphanPopup(QpdfJson parsed, JsonElement annotation, HashSet<string> onPage) =>
        parsed.Resolve(annotation) is { ValueKind: JsonValueKind.Object } popup && parsed.Subtype(popup) == "Popup"
        && !(popup.TryGetProperty("/Parent", out var parent) && parent.ValueKind == JsonValueKind.String && onPage.Contains(parent.GetString()!));
}
