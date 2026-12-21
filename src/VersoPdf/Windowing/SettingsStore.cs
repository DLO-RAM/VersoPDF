using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VersoPdf.Bridge;
using VersoPdf.Resilience;

namespace VersoPdf.Windowing;

// F11 preferences; null = not set (pdf.js default). DefaultZoom: a preset ("page-fit"...) or a percentage ("150").
public sealed record UiPreferences
{
    public int? ScrollMode { get; init; }
    public int? SpreadMode { get; init; }
    public int? SidebarView { get; init; }
    public string? DefaultZoom { get; init; }
    public int? FreeTextSize { get; init; }
    public string? FreeTextColor { get; init; }
    public string? InkColor { get; init; }
    public int? InkThickness { get; init; }
    public string? HighlightColor { get; init; }

    // The one list of preference names (values are validated by BridgeValidator.PrefValue, for the bridge and settings.json alike).
    static readonly (string Name, Func<UiPreferences, object?> Get, Func<UiPreferences, object, UiPreferences> Set)[] s_fields =
    [
        ("scrollMode", p => p.ScrollMode, (p, v) => p with { ScrollMode = (int)v }),
        ("spreadMode", p => p.SpreadMode, (p, v) => p with { SpreadMode = (int)v }),
        ("sidebarView", p => p.SidebarView, (p, v) => p with { SidebarView = (int)v }),
        ("defaultZoom", p => p.DefaultZoom is { } z && int.TryParse(z, out var percent) ? percent : p.DefaultZoom,
            (p, v) => p with { DefaultZoom = Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) }),
        ("freeTextSize", p => p.FreeTextSize, (p, v) => p with { FreeTextSize = (int)v }),
        ("freeTextColor", p => p.FreeTextColor, (p, v) => p with { FreeTextColor = (string)v }),
        ("inkColor", p => p.InkColor, (p, v) => p with { InkColor = (string)v }),
        ("inkThickness", p => p.InkThickness, (p, v) => p with { InkThickness = (int)v }),
        ("highlightColor", p => p.HighlightColor, (p, v) => p with { HighlightColor = (string)v }),
    ];

    public static IEnumerable<string> Names => s_fields.Select(f => f.Name);

    public UiPreferences With(string name, object value) => s_fields.FirstOrDefault(f => f.Name == name) is { Set: { } set } ? set(this, value) : this;

    public IEnumerable<(string Name, object Value)> Values() =>
        s_fields.Select(f => (f.Name, Value: f.Get(this))).Where(f => f.Value is not null).Select(f => (f.Name, f.Value!));
}

public sealed record LastPageEntry(string Fingerprint, int Page);

// Product.LocalDataDir settings file: per-PC settings. Unusable content means "nothing saved"; never throws on read.
// background (the application's store): parsed once, kept in memory, written off the caller's thread by a single
// serialized writer. Without it (tests, tools), every call reads or writes the file itself.
public sealed class SettingsStore(string path, bool background = false)
{
    readonly Lock _lock = new();
    JsonObject? _cache;
    bool _cacheLoaded;
    string? _pendingText;
    bool _writing;
    Task _writer = Task.CompletedTask;

    public const int MaxLastPages = 200;
    const int MaxSize = 100_000;
    const int MaxDpi = 2000;
    const long MaxFileBytes = 1 << 20;

    public static string DefaultPath =>
        System.IO.Path.Combine(Product.LocalDataDir, "settings.json");

    public string Path { get; } = path;

    public SavedPlacement? LoadPlacement()
    {
        if (ReadRoot() is not { } root || root["window"] is not JsonObject w) return null;
        if (!Int(w, "x", out var x) || !Int(w, "y", out var y) || !Int(w, "width", out var width) || !Int(w, "height", out var height)
            || !Int(w, "dpi", out var dpi) || w["maximized"] is not JsonValue max || max.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
            return null;
        if (width is <= 0 or > MaxSize || height is <= 0 or > MaxSize || dpi is <= 0 or > MaxDpi || Math.Abs((long)x) > 1_000_000 || Math.Abs((long)y) > 1_000_000) return null;
        var monitor = w["monitor"] is JsonValue m && m.GetValueKind() == JsonValueKind.String ? m.GetValue<string>() : null;
        return new SavedPlacement(new PixelRect(x, y, width, height), dpi, max.GetValue<bool>(), monitor);
    }

    public void SavePlacement(SavedPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        var b = placement.Bounds;
        Update("window", new JsonObject
        {
            ["x"] = b.X, ["y"] = b.Y, ["width"] = b.Width, ["height"] = b.Height,
            ["dpi"] = placement.Dpi, ["maximized"] = placement.Maximized, ["monitor"] = placement.Monitor,
        });
    }

    // Each invalid value is dropped on its own (same rules as the bridge message).
    public UiPreferences LoadPreferences()
    {
        var prefs = new UiPreferences();
        if (ReadRoot()?["preferences"] is not JsonObject p) return prefs;
        foreach (var name in UiPreferences.Names)
            if (p[name] is JsonValue v && BridgeValidator.PrefValue(name, JsonSerializer.SerializeToElement(v)) is { } value) prefs = prefs.With(name, value);
        return prefs;
    }

    public void SavePreferences(UiPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var o = new JsonObject();
        foreach (var (name, value) in preferences.Values()) o[name] = value is int i ? JsonValue.Create(i) : JsonValue.Create((string)value);
        Update("preferences", o);
    }

    // Most recently used first, one entry per fingerprint, bounded.
    public IReadOnlyList<LastPageEntry> LoadLastPages()
    {
        var list = new List<LastPageEntry>();
        if (ReadRoot()?["lastPages"] is not JsonArray a) return list;
        foreach (var item in a)
        {
            if (list.Count == MaxLastPages) break;
            if (item is JsonObject o && o["fingerprint"] is JsonValue f && f.GetValueKind() == JsonValueKind.String && f.GetValue<string>() is var fp
                && BridgeValidator.IsFingerprint(fp) && Int(o, "page", out var page) && page is >= 1 and <= BridgeValidator.MaxPages
                && !list.Exists(e => e.Fingerprint == fp))
                list.Add(new LastPageEntry(fp, page));
        }
        return list;
    }

    public bool SetLastPage(string fingerprint, int page) => SetLastPages([new LastPageEntry(fingerprint, page)]) == 1;

    // One write for several documents (closing the window); newest first. Returns how many entries were valid.
    public int SetLastPages(IReadOnlyList<LastPageEntry> newest)
    {
        ArgumentNullException.ThrowIfNull(newest);
        var valid = newest.Where(e => e.Fingerprint is not null && BridgeValidator.IsFingerprint(e.Fingerprint) && e.Page is >= 1 and <= BridgeValidator.MaxPages)
            .DistinctBy(e => e.Fingerprint).ToList();
        if (valid.Count == 0) return 0;
        var list = valid.Concat(LoadLastPages().Where(e => !valid.Exists(v => v.Fingerprint == e.Fingerprint))).Take(MaxLastPages);
        Update("lastPages", new JsonArray([.. list.Select(e => (JsonNode)new JsonObject { ["fingerprint"] = e.Fingerprint, ["page"] = e.Page })]));
        return valid.Count;
    }

    // F15: validated as any content of the file (RecentFiles.Validate); unusable = empty.
    public IReadOnlyList<string> LoadRecentFiles() =>
        ReadRoot()?["recentFiles"] is JsonArray a ? RecentFiles.Validate(a.Select(item => JsonSerializer.SerializeToElement(item))) : [];

    public void SaveRecentFiles(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        Update("recentFiles", new JsonArray([.. paths.Select(p => (JsonNode)JsonValue.Create(p))]));
    }

    // F19: the default signature's file name; an invalid value reads as none (SignatureMenu.IsValidSavedName).
    public string? LoadDefaultSignature() =>
        ReadRoot()?["defaultSignature"] is JsonValue v && v.GetValueKind() == JsonValueKind.String && v.GetValue<string>() is var name
            && Signatures.SignatureMenu.IsValidSavedName(name) ? name : null;

    // null removes the key.
    public void SaveDefaultSignature(string? fileName)
    {
        if (fileName is not null && !Signatures.SignatureMenu.IsValidSavedName(fileName)) throw new ArgumentException("not a signature file name", nameof(fileName));
        Update("defaultSignature", fileName is null ? null : JsonValue.Create(fileName));
    }

    // F20: the session (Session.Validate); absent or unusable = empty.
    public SessionState LoadSession() =>
        ReadRoot()?["session"] is JsonObject o ? Session.Validate(JsonSerializer.SerializeToElement(o)) : SessionState.Empty;

    public void SaveSession(SessionState session)
    {
        ArgumentNullException.ThrowIfNull(session);
        Update("session", new JsonObject
        {
            ["files"] = new JsonArray([.. session.Files.Select(p => (JsonNode)JsonValue.Create(p))]),
            ["active"] = session.Active,
        });
    }

    // F20: absent (or not a boolean) = true.
    public bool LoadRestoreSession() =>
        ReadRoot()?["restoreSession"] is not JsonValue v || v.GetValueKind() != JsonValueKind.False;

    // F29
    public VersoPdf.Ribbon.RibbonSize LoadRibbonSize() =>
        ReadRoot()?["ribbonSize"] is JsonValue v && v.GetValueKind() == JsonValueKind.String && Enum.TryParse<VersoPdf.Ribbon.RibbonSize>(v.GetValue<string>(), out var size)
            && Enum.IsDefined(size) ? size : VersoPdf.Ribbon.RibbonSize.Auto;

    public void SaveRibbonSize(VersoPdf.Ribbon.RibbonSize size) => Update("ribbonSize", JsonValue.Create(size.ToString()));

    // Turning it off also removes the session: the list of open files does not stay on disk.
    public void SaveRestoreSession(bool restore)
    {
        Update("restoreSession", JsonValue.Create(restore));
        if (!restore) Update("session", null);
    }

    // Replaces one top-level key (null removes it), keeping the others; unique temporary file, flushed to disk, then moved over the old one.
    // A file that cannot be read right now (locked, I/O error) is not overwritten: the write is abandoned (IOException).
    // Background store: the change is made in memory at once and written by the single writer, off the caller's thread.
    void Update(string key, JsonNode? value)
    {
        string text;
        lock (_lock)
        {
            var root = ReadRoot(out var readError) ?? (readError ? throw new IOException("settings.json could not be read; not overwritten") : []);
            if (value is null)
            {
                if (!root.Remove(key)) return;
            }
            else
                root[key] = value;
            text = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            if (background)
            {
                _cache = root;
                _pendingText = text;
                if (_writing) return;
                _writing = true;
                _writer = Task.Run(WriteLoop);
                return;
            }
        }
        WriteText(text);
    }

    // The single writer of a background store: one write at a time, the latest content wins; errors are logged (never thrown).
    void WriteLoop()
    {
        while (true)
        {
            string? text;
            lock (_lock)
            {
                text = _pendingText;
                _pendingText = null;
                if (text is null)
                {
                    _writing = false;
                    return;
                }
            }
            WriteWithRetry(text);
        }
    }

    // A brief lock (antivirus, indexer, sync client) is retried with a growing delay, like the safe write of a PDF (S6);
    // a newer content queued meanwhile replaces the one being retried (the latest wins). Only then is the failure logged.
    static readonly TimeSpan[] s_retryDelays = [TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(500),
        TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)];

    void WriteWithRetry(string text)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                WriteText(text);
                return;
            }
            catch (Exception e) when (IsTransient(e) && attempt < s_retryDelays.Length)
            {
                Thread.Sleep(s_retryDelays[attempt]);
                lock (_lock)
                {
                    if (_pendingText is { } newer)
                    {
                        text = newer;
                        _pendingText = null;
                    }
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException) // any other failure too: the writer must never stay wedged
            {
                Log.Error("settings write", e);
                return;
            }
        }
    }

    // Sharing or lock violation, or access denied while another process holds the file being replaced.
    static bool IsTransient(Exception e) =>
        e is UnauthorizedAccessException || e is IOException && (e.HResult & 0xFFFF) is 32 or 33 or 1175;

    // Waits for the background writes still to do (the window closing, the process exiting). True when none is left.
    public bool Flush(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            Task writer;
            lock (_lock)
            {
                if (!_writing) return true;
                writer = _writer;
            }
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero || !writer.Wait(left)) return false;
        }
    }

    void WriteText(string text)
    {
        var full = System.IO.Path.GetFullPath(Path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        var temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(Encoding.UTF8.GetBytes(text));
                fs.Flush(flushToDisk: true);
            }
            File.Move(temp, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    // The settings object, or null when absent, too large, unreadable, not an object, or with duplicate keys anywhere.
    JsonObject? ReadRoot() => ReadRoot(out _);

    // readError: the file exists but could not be read (as opposed to absent or unusable content, which a save repairs).
    // Background store: read and parsed once, then kept in memory (it is the only writer of the file).
    JsonObject? ReadRoot(out bool readError)
    {
        readError = false;
        lock (_lock)
        {
            if (background && _cacheLoaded) return _cache;
            var root = ReadFile(out readError);
            if (background && !readError)
            {
                _cache = root;
                _cacheLoaded = true;
            }
            return root;
        }
    }

    JsonObject? ReadFile(out bool readError)
    {
        readError = false;
        try
        {
            var info = new FileInfo(Path);
            if (!info.Exists || info.Length > MaxFileBytes) return null;
            if (JsonNode.Parse(File.ReadAllText(Path)) is not JsonObject root) return null;
            Materialize(root); // JsonObject builds its dictionary lazily: duplicate keys must fail here, not in a caller
            return root;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            readError = e is IOException or UnauthorizedAccessException;
            Log.Write("settings unreadable: " + e.GetType().Name);
            return null;
        }
    }

    static void Materialize(JsonNode? node)
    {
        if (node is JsonObject o)
            foreach (var (_, child) in o) Materialize(child);
        else if (node is JsonArray a) foreach (var child in a) Materialize(child);
    }

    static bool Int(JsonObject o, string name, out int value)
    {
        value = 0;
        return o[name] is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue(out value);
    }
}
