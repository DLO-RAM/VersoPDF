using System.Text.Json;

namespace VersoPdf.Windowing;

// F20: the tabs of the last session, in tab order; Active indexes Files (0 when empty).
public sealed record SessionState(IReadOnlyList<string> Files, int Active)
{
    public static SessionState Empty { get; } = new([], 0);
}

public enum SessionOrigin
{
    Session,
    Startup,
}

public sealed record SessionOpen(string Path, SessionOrigin Origin);

// Opens in order. ActivePath: the session tab to activate at the end when no startup file is opened (each startup file is
// activated when it opens, the last one stays active); null otherwise.
public sealed record SessionPlan(IReadOnlyList<SessionOpen> Opens, string? ActivePath);

// F20: reading, capturing and planning the session. Pure.
public static class Session
{
    public const int MaxFiles = 50;

    // The "session" value of settings.json: same path rules as the recent files (RecentFiles.Validate), the first 50 valid
    // files; active out of range or not an integer = 0. Unusable content = an empty session.
    public static SessionState Validate(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return SessionState.Empty;
        if (!value.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) return SessionState.Empty;
        var valid = RecentFiles.Validate(files.EnumerateArray(), MaxFiles);
        var active = 0;
        if (value.TryGetProperty("active", out var a) && Bridge.BridgeValidator.TryInt(a, out var index) && index >= 0 && index < valid.Count) active = index;
        return new SessionState(valid, active);
    }

    // The failure reason of a tab whose engine (the WebView2 browser process) stopped: its file is not at fault.
    public const string EngineFailure = "engine";

    // Whether a tab is written to the session: a failed tab is left out (missing file, crashed page, version mismatch, load
    // error), except one failed only with the engine, which reopens at the next startup in every case (recovery running or
    // given up, shutdown agreed or not).
    public static bool Reopens(bool failed, string? failureReason) => !failed || failureReason == EngineFailure;

    // What is written: the tabs in order (included ones only, e.g. not failed), the first 50. Active: the active tab, or the
    // included tab before it when it is excluded; brought back to the last kept one when beyond 50.
    public static SessionState Capture(IReadOnlyList<(string Path, bool Include)> tabs, int activeTab)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        var files = new List<string>();
        var active = 0;
        for (var i = 0; i < tabs.Count; i++)
        {
            if (!tabs[i].Include) continue;
            if (i <= activeTab) active = files.Count;
            files.Add(tabs[i].Path);
        }
        if (files.Count > MaxFiles) files.RemoveRange(MaxFiles, files.Count - MaxFiles);
        active = files.Count == 0 ? 0 : Math.Min(active, files.Count - 1);
        return new SessionState(files, active);
    }

    // Session files first, in order (no activation, not added to the recent files), then the startup files (each activated):
    // the last startup file ends active; without one, the session's active file.
    public static SessionPlan Plan(SessionState? session, IReadOnlyList<string> startupFiles, bool restore)
    {
        ArgumentNullException.ThrowIfNull(startupFiles);
        var opens = new List<SessionOpen>();
        string? activePath = null;
        if (restore && session is { Files.Count: > 0 })
        {
            opens.AddRange(session.Files.Select(f => new SessionOpen(f, SessionOrigin.Session)));
            if (startupFiles.Count == 0) activePath = session.Files[Math.Clamp(session.Active, 0, session.Files.Count - 1)];
        }
        opens.AddRange(startupFiles.Select(f => new SessionOpen(f, SessionOrigin.Startup)));
        return new SessionPlan(opens, activePath);
    }
}
