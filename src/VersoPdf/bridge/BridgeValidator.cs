using System.Globalization;
using System.Text;
using System.Text.Json;

namespace VersoPdf.Bridge;

public abstract record BridgeMessage;
public sealed record ReadyMessage(string PdfjsVersion) : BridgeMessage;
public sealed record LoadedMessage(int NumPages, string Fingerprint) : BridgeMessage;
public sealed record LoadFailedMessage(string Reason) : BridgeMessage;
public sealed record ModifiedMessage(int Seq) : BridgeMessage;
public sealed record SaveReadyMessage(int RequestId, int Size) : BridgeMessage;
public sealed record SaveWrittenMessage(int RequestId) : BridgeMessage;
public sealed record SaveFailedMessage(int RequestId, string Reason) : BridgeMessage;
// Value: int for numeric preferences, string for colours and zoom presets (F11).
public sealed record PrefMessage(string Name, object Value) : BridgeMessage;
public sealed record LastPageMessage(int Page) : BridgeMessage;
// Answer to the host's checkModified {seq}: every change was reported before it (messages are ordered).
public sealed record CheckedMessage(int Seq) : BridgeMessage;
// Answer to the host's insertSignature {requestId} (F7).
public sealed record SignatureInsertedMessage(int RequestId, bool Ok) : BridgeMessage;
// Files dropped on the page (F12): no data at all; the files are the CoreWebView2File objects attached by WebView2 (DroppedFiles).
public sealed record FilesDroppedMessage : BridgeMessage;
// F21: the page organiser.
public sealed record PagesStateMessage(bool Altered, int Count) : BridgeMessage;
// Level: full | select | none; Reason: none | checking | annotated | unsaved (allowed pairs only).
public sealed record PagesToolsMessage(string Level, string Reason) : BridgeMessage;
public sealed record PagesBlockedMessage(string Reason) : BridgeMessage;
public sealed record PagesGuardMessage(string Reason) : BridgeMessage;
public sealed record AnnotateBlockedMessage : BridgeMessage;
public sealed record InsertRequestMessage(int After) : BridgeMessage;
public sealed record ExportRequestMessage(int Count) : BridgeMessage;
// Turns: quarter turns clockwise of the Count selected pages, 1 (right) or 3 (left).
public sealed record RotateRequestMessage(int Count, int Turns) : BridgeMessage;
public sealed record PageOrderReadyMessage(int RequestId, int Count) : BridgeMessage;
public sealed record PageOrderWrittenMessage(int RequestId) : BridgeMessage;
public sealed record PageOrderFailedMessage(int RequestId, string Reason) : BridgeMessage;
// Answer to the host's pagesPolicy {seq, ...}: the page applies it (F21).
public sealed record PagesPolicyAppliedMessage(int Seq) : BridgeMessage;

public sealed record BridgeResult(bool Accepted, BridgeMessage? Message, string? Error)
{
    public static BridgeResult Accept(BridgeMessage m) => new(true, m, null);
    public static BridgeResult Reject(string error) => new(false, null, error);
}

// Validates page -> host messages of one tab against the closed list of message types. Never throws for any input string.
public sealed class BridgeValidator(string origin)
{
    public const int MaxMessageBytes = 4096;
    public const string PdfjsVersion = "6.5.438";
    public const int MaxPages = 100_000;
    public const int MinSaveSize = 8, MaxSaveSize = 1 << 30;
    static readonly string[] s_loadFailedReasons = ["invalid", "password", "unexpected"];
    static readonly string[] s_saveFailedReasons = ["noDocument", "pdfjsError", "tooLarge"];
    static readonly (string Level, string Reason)[] s_pagesTools = [("full", "none"), ("select", "annotated"), ("none", "checking"), ("none", "unsaved"), ("none", "password")];
    static readonly string[] s_pagesBlockedReasons = ["checking", "annotated", "unsaved", "password"];
    static readonly string[] s_pagesGuardReasons = ["signed"];
    static readonly string[] s_pageOrderFailedReasons = ["notAltered", "annotations", "noSelection", "pdfjsError"];
    public static readonly string[] ZoomPresets = ["auto", "page-actual", "page-fit", "page-width"];
    static readonly JsonDocumentOptions s_options = new() { MaxDepth = 4 };

    // Preferences: integer ranges, or colours (#rrggbb), or zoom (preset or 10..1000 %).
    static readonly Dictionary<string, (int Min, int Max)> s_intPrefs = new(StringComparer.Ordinal)
    {
        ["scrollMode"] = (0, 3), ["spreadMode"] = (0, 2), ["sidebarView"] = (0, 4), ["freeTextSize"] = (5, 100), ["inkThickness"] = (1, 20),
    };
    static readonly string[] s_colorPrefs = ["freeTextColor", "inkColor", "highlightColor"];

    enum Phase { None, Requested, Ready }

    readonly string _viewer = origin + "/pdfjs/web/viewer.html";
    bool _ready;
    bool _loaded;
    int _lastSeq;
    int _requestId;
    Phase _phase;
    // Current page count: loaded, then each pagesState (F21: insertRequest, exportRequest and rotateRequest are bounded by it).
    int _count;

    public int ParseCount { get; private set; }
    public bool VersionMismatch { get; private set; }

    // The host has just sent saveRequest {requestId}: only that request may now be answered, in order, once.
    public void BeginRequest(int requestId)
    {
        _requestId = requestId;
        _phase = Phase.Requested;
    }

    // The host gave up on the request (timeout): late answers are refused.
    public void EndRequest()
    {
        _requestId = 0;
        _phase = Phase.None;
    }

    public BridgeResult Validate(string? json, string? source)
    {
        if (json is null || Encoding.UTF8.GetByteCount(json) > MaxMessageBytes) return BridgeResult.Reject("size");
        if (!IsOwnViewer(source)) return BridgeResult.Reject("source");
        BridgeMessage? message;
        try
        {
            ParseCount++;
            using var doc = JsonDocument.Parse(json, s_options);
            message = Read(doc.RootElement);
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
        {
            return BridgeResult.Reject("json");
        }
        return message switch
        {
            null => BridgeResult.Reject("schema"),
            ReadyMessage when _ready => BridgeResult.Reject("duplicate ready"),
            ReadyMessage r when r.PdfjsVersion != PdfjsVersion => Mismatch(),
            ReadyMessage r => Mark(() => _ready = true, r),
            _ when !_ready => BridgeResult.Reject("before ready"),
            LoadedMessage when _loaded => BridgeResult.Reject("duplicate loaded"),
            LoadedMessage l => Mark(() =>
            {
                _loaded = true;
                _count = l.NumPages;
            }, l),
            LastPageMessage or CheckedMessage when !_loaded => BridgeResult.Reject("before loaded"),
            PagesStateMessage or PagesToolsMessage or PagesBlockedMessage or PagesGuardMessage or AnnotateBlockedMessage
                or InsertRequestMessage or ExportRequestMessage or RotateRequestMessage or PagesPolicyAppliedMessage when !_loaded => BridgeResult.Reject("before loaded"),
            PagesStateMessage s => Mark(() => _count = s.Count, s),
            InsertRequestMessage i when i.After > _count => BridgeResult.Reject("after"),
            ExportRequestMessage x when x.Count > _count => BridgeResult.Reject("count"),
            RotateRequestMessage t when t.Count > _count => BridgeResult.Reject("count"),
            PageOrderReadyMessage p when p.RequestId != _requestId || _phase != Phase.Requested => BridgeResult.Reject("request"),
            PageOrderReadyMessage p => Mark(() => _phase = Phase.Ready, p),
            PageOrderWrittenMessage w when w.RequestId != _requestId || _phase != Phase.Ready => BridgeResult.Reject("request"),
            PageOrderFailedMessage f when f.RequestId != _requestId || _phase == Phase.None => BridgeResult.Reject("request"),
            PageOrderWrittenMessage or PageOrderFailedMessage => Mark(() =>
            {
                _phase = Phase.None;
                _requestId = 0;
            }, message),
            ModifiedMessage m when m.Seq <= _lastSeq => BridgeResult.Reject("seq"),
            ModifiedMessage m => Mark(() => _lastSeq = m.Seq, m),
            SaveReadyMessage s when s.RequestId != _requestId || _phase != Phase.Requested => BridgeResult.Reject("request"),
            SaveReadyMessage s => Mark(() => _phase = Phase.Ready, s),
            SaveWrittenMessage w when w.RequestId != _requestId || _phase != Phase.Ready => BridgeResult.Reject("request"),
            SaveFailedMessage f when f.RequestId != _requestId || _phase == Phase.None => BridgeResult.Reject("request"),
            SignatureInsertedMessage s when s.RequestId != _requestId || _phase != Phase.Requested => BridgeResult.Reject("request"),
            SaveWrittenMessage or SaveFailedMessage or SignatureInsertedMessage => Mark(() =>
            {
                _phase = Phase.None;
                _requestId = 0;
            }, message),
            _ => BridgeResult.Accept(message),
        };
    }

    BridgeResult Mismatch()
    {
        VersionMismatch = true;
        return BridgeResult.Reject("pdf.js version");
    }

    static BridgeResult Mark(Action set, BridgeMessage m)
    {
        set();
        return BridgeResult.Accept(m);
    }

    // Query and fragment of the source are ignored; scheme, host and path must match exactly.
    bool IsOwnViewer(string? source) =>
        source is not null && source.StartsWith(_viewer, StringComparison.Ordinal)
        && (source.Length == _viewer.Length || source[_viewer.Length] is '?' or '#');

    static BridgeMessage? Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        var props = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var p in root.EnumerateObject())
            if (!props.TryAdd(p.Name, p.Value)) return null; // duplicate property
        if (!props.TryGetValue("v", out var v) || !TryInt(v, out var version) || version != 1) return null;
        if (!props.TryGetValue("type", out var t) || t.ValueKind != JsonValueKind.String) return null;
        int Int(string name) => TryInt(props[name], out var i) ? i : -1;
        return t.GetString() switch
        {
            "ready" when Keys(props, "pdfjsVersion") && Str(props["pdfjsVersion"]) is { } ver => new ReadyMessage(ver),
            "loaded" when Keys(props, "numPages", "fingerprint") && Int("numPages") is >= 1 and <= MaxPages
                && Str(props["fingerprint"]) is { } fp && IsFingerprint(fp) => new LoadedMessage(Int("numPages"), fp),
            "loadFailed" when Keys(props, "reason") && Str(props["reason"]) is { } r && s_loadFailedReasons.Contains(r, StringComparer.Ordinal)
                => new LoadFailedMessage(r),
            "modified" when Keys(props, "seq") && Int("seq") >= 1 => new ModifiedMessage(Int("seq")),
            "saveReady" when Keys(props, "requestId", "size") && Int("requestId") >= 1 && Int("size") is >= MinSaveSize and <= MaxSaveSize
                => new SaveReadyMessage(Int("requestId"), Int("size")),
            "saveWritten" when Keys(props, "requestId") && Int("requestId") >= 1 => new SaveWrittenMessage(Int("requestId")),
            "saveFailed" when Keys(props, "requestId", "reason") && Int("requestId") >= 1 && Str(props["reason"]) is { } why
                && s_saveFailedReasons.Contains(why, StringComparer.Ordinal) => new SaveFailedMessage(Int("requestId"), why),
            "pref" when Keys(props, "name", "value") && Str(props["name"]) is { } name && PrefValue(name, props["value"]) is { } value
                => new PrefMessage(name, value),
            "signatureInserted" when Keys(props, "requestId", "ok") && Int("requestId") >= 1 && props["ok"].ValueKind is JsonValueKind.True or JsonValueKind.False
                => new SignatureInsertedMessage(Int("requestId"), props["ok"].GetBoolean()),
            "checked" when Keys(props, "seq") && Int("seq") >= 1 => new CheckedMessage(Int("seq")),
            "filesDropped" when Keys(props) => new FilesDroppedMessage(),
            "lastPage" when Keys(props, "page") && Int("page") is >= 1 and <= MaxPages => new LastPageMessage(Int("page")),
            "pagesState" when Keys(props, "altered", "count") && Bool(props["altered"]) is { } altered && Int("count") is >= 1 and <= MaxPages
                => new PagesStateMessage(altered, Int("count")),
            "pagesTools" when Keys(props, "level", "reason") && Str(props["level"]) is { } level && Str(props["reason"]) is { } reason
                && s_pagesTools.Contains((level, reason)) => new PagesToolsMessage(level, reason),
            "pagesBlocked" when Keys(props, "reason") && Str(props["reason"]) is { } blocked && s_pagesBlockedReasons.Contains(blocked, StringComparer.Ordinal)
                => new PagesBlockedMessage(blocked),
            "pagesGuard" when Keys(props, "reason") && Str(props["reason"]) is { } guard && s_pagesGuardReasons.Contains(guard, StringComparer.Ordinal)
                => new PagesGuardMessage(guard),
            "annotateBlocked" when Keys(props) => new AnnotateBlockedMessage(),
            "insertRequest" when Keys(props, "after") && Int("after") is >= 1 and <= MaxPages => new InsertRequestMessage(Int("after")),
            "exportRequest" when Keys(props, "count") && Int("count") is >= 1 and <= MaxPages => new ExportRequestMessage(Int("count")),
            "rotateRequest" when Keys(props, "count", "turns") && Int("count") is >= 1 and <= MaxPages && Int("turns") is 1 or 3
                => new RotateRequestMessage(Int("count"), Int("turns")),
            "pageOrderReady" when Keys(props, "requestId", "count") && Int("requestId") >= 1 && Int("count") is >= 1 and <= MaxPages
                => new PageOrderReadyMessage(Int("requestId"), Int("count")),
            "pagesPolicyApplied" when Keys(props, "seq") && Int("seq") >= 1 => new PagesPolicyAppliedMessage(Int("seq")),
            "pageOrderWritten" when Keys(props, "requestId") && Int("requestId") >= 1 => new PageOrderWrittenMessage(Int("requestId")),
            "pageOrderFailed" when Keys(props, "requestId", "reason") && Int("requestId") >= 1 && Str(props["reason"]) is { } failure
                && s_pageOrderFailedReasons.Contains(failure, StringComparer.Ordinal) => new PageOrderFailedMessage(Int("requestId"), failure),
            _ => null,
        };
    }

    // The typed value of a preference, or null when the name is unknown or the value out of its closed range.
    public static object? PrefValue(string name, JsonElement value)
    {
        if (s_intPrefs.TryGetValue(name, out var range)) return TryInt(value, out var i) && i >= range.Min && i <= range.Max ? i : null;
        if (s_colorPrefs.Contains(name, StringComparer.Ordinal)) return Str(value) is { } c && IsColor(c) ? c : null;
        if (name != "defaultZoom") return null;
        if (TryInt(value, out var percent)) return percent is >= 10 and <= 1000 ? percent : null;
        return Str(value) is { } preset && ZoomPresets.Contains(preset, StringComparer.Ordinal) ? preset : null;
    }

    public static bool IsColor(string s) => s.Length == 7 && s[0] == '#' && s.Skip(1).All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f' or >= 'A' and <= 'F');

    // Exactly v, type and the given fields.
    static bool Keys(Dictionary<string, JsonElement> props, params string[] fields) =>
        props.Count == fields.Length + 2 && fields.All(props.ContainsKey);

    static string? Str(JsonElement e) => e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    static bool? Bool(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    // JSON integer literal only: no fraction, exponent or string.
    public static bool TryInt(JsonElement e, out int value)
    {
        value = 0;
        if (e.ValueKind != JsonValueKind.Number) return false;
        var raw = e.GetRawText();
        var digits = raw.StartsWith('-') ? raw[1..] : raw;
        if (digits.Length == 0 || !digits.All(char.IsAsciiDigit) || (digits.Length > 1 && digits[0] == '0')) return false;
        return int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    public static bool IsFingerprint(string s) => s.Length == 32 && s.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');
}
