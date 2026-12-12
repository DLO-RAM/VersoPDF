using System.Text.Json;
using System.Text.Json.Nodes;
using VersoPdf.App;
using VersoPdf.Windowing;
using Xunit;

namespace VersoPdf.Tests;

// F20 (U-F20-01..04). API contract (assumed names are marked "assumed"):
//   namespace VersoPdf.Windowing
//     sealed record SessionState(IReadOnlyList<string> Files, int Active)                                               (assumed)
//     enum SessionOrigin { Session, Startup }                                                                           (assumed)
//     sealed record SessionOpen(string Path, SessionOrigin Origin)                                                      (assumed)
//     sealed record SessionPlan(IReadOnlyList<SessionOpen> Opens, string? ActivePath)                                   (assumed)
//        Opens: the ordered opening list. ActivePath: the tab to activate at the end when no startup file does it, else null.
//     static class Session : const int MaxFiles = 50 ; SessionState Validate(JsonElement session) (invalid content = empty session)
//                            ; SessionPlan Plan(SessionState? session, IReadOnlyList<string> startupFiles, bool restore)
//     SettingsStore : SessionState LoadSession() ; void SaveSession(SessionState session) ; bool LoadRestoreSession() (absent = true)
//                     ; void SaveRestoreSession(bool restore)  (false also removes the "session" key)
//   namespace VersoPdf.App  sealed class ClosedTabs : const int Max = 20 ; void Push(string path) ; string? Pop() ; int Count
public class SessionValidateTests
{
    static SessionState Validate(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return Session.Validate(doc.RootElement);
    }

    [Trait("Req", "F20")]
    [Theory] // U-F20-01: content that is not a session object is an empty session
    [InlineData("5")]
    [InlineData("\"C:\\\\a.pdf\"")]
    [InlineData("[\"C:\\\\a.pdf\"]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"files\":5}")]
    [InlineData("{\"files\":{}}")]
    public void U_F20_01_unusable_content_gives_an_empty_session(string json) => Assert.Empty(Validate(json).Files);

    [Trait("Req", "F20")]
    [Fact] // U-F20-01: each entry is checked on its own, with the rules of RecentFiles.Validate
    public void U_F20_01_invalid_entries_are_dropped_and_valid_ones_kept_in_order()
    {
        var files = new JsonArray
        {
            5, new JsonObject(), true, "relative\\a.pdf", "\\\\?\\C:\\x.pdf", "\\\\.\\pipe\\x", "C:\\bad\u0001name.pdf", "",
            "C:\\" + new string('a', 32_768),                     // longer than 32 767 characters
            "C:\\a.pdf", "c:\\A.PDF", "C:\\b.pdf", "\\\\server\\share\\c.pdf",
        };
        var state = Validate(new JsonObject { ["files"] = files, ["active"] = 0 }.ToJsonString());
        Assert.Equal(["C:\\a.pdf", "C:\\b.pdf", "\\\\server\\share\\c.pdf"], state.Files.ToArray());   // duplicate without case dropped
    }

    [Trait("Req", "F20")]
    [Fact] // U-F20-01: 50 files at most, the first valid ones
    public void U_F20_01_at_most_50_files_the_first_valid_ones()
    {
        Assert.Equal(50, Session.MaxFiles);
        var files = new JsonArray([.. Enumerable.Range(1, 60).Select(i => (JsonNode)JsonValue.Create($"C:\\f{i}.pdf")!)]);
        var state = Validate(new JsonObject { ["files"] = files, ["active"] = 49 }.ToJsonString());
        Assert.Equal(50, state.Files.Count);
        Assert.Equal("C:\\f1.pdf", state.Files[0]);
        Assert.Equal("C:\\f50.pdf", state.Files[49]);
        Assert.Equal(49, state.Active);
    }

    [Trait("Req", "F20")]
    [Theory] // U-F20-01: active is an integer in [0, n), else 0
    [InlineData("2", 2)]
    [InlineData("0", 0)]
    [InlineData("3", 0)]
    [InlineData("-1", 0)]
    [InlineData("1.5", 0)]
    [InlineData("\"1\"", 0)]
    [InlineData("null", 0)]
    [InlineData("true", 0)]
    public void U_F20_01_active_out_of_bounds_or_not_an_integer_is_zero(string active, int expected)
    {
        var state = Validate("{\"files\":[\"C:\\\\a.pdf\",\"C:\\\\b.pdf\",\"C:\\\\c.pdf\"],\"active\":" + active + "}");
        Assert.Equal(3, state.Files.Count);
        Assert.Equal(expected, state.Active);
    }

    [Trait("Req", "F20")]
    [Fact] // U-F20-01: active missing
    public void U_F20_01_a_missing_active_is_zero() =>
        Assert.Equal(0, Validate("{\"files\":[\"C:\\\\a.pdf\"]}").Active);
}

public class SessionPlanTests
{
    static readonly SessionState Abc = new(["C:\\a.pdf", "C:\\b.pdf", "C:\\c.pdf"], 1);

    static (string Path, SessionOrigin Origin)[] Opens(SessionPlan plan) => [.. plan.Opens.Select(o => (o.Path, o.Origin))];

    [Trait("Req", "F20")]
    [Fact] // U-F20-02: no startup file: the session in order, then the active tab
    public void U_F20_02_the_session_opens_in_order_without_activation_and_the_active_tab_is_activated_at_the_end()
    {
        var plan = Session.Plan(Abc, [], restore: true);
        Assert.Equal([("C:\\a.pdf", SessionOrigin.Session), ("C:\\b.pdf", SessionOrigin.Session), ("C:\\c.pdf", SessionOrigin.Session)], Opens(plan));
        Assert.Equal("C:\\b.pdf", plan.ActivePath);
    }

    [Trait("Req", "F20")]
    [Fact] // U-F20-02: the startup file is opened after the session and becomes the active tab
    public void U_F20_02_a_startup_file_opens_after_the_session()
    {
        var plan = Session.Plan(Abc, ["C:\\d.pdf"], restore: true);
        Assert.Equal([("C:\\a.pdf", SessionOrigin.Session), ("C:\\b.pdf", SessionOrigin.Session), ("C:\\c.pdf", SessionOrigin.Session), ("C:\\d.pdf", SessionOrigin.Startup)], Opens(plan));
        Assert.Null(plan.ActivePath);                                         // the startup file activates itself
    }

    [Trait("Req", "F20")]
    [Fact] // U-F20-02: same file in the session and on the command line: it is opened again as a startup file (the host activates the restored tab)
    public void U_F20_02_a_startup_file_already_in_the_session_is_still_listed_as_a_startup_open()
    {
        var plan = Session.Plan(Abc, ["C:\\b.pdf"], restore: true);
        Assert.Equal([("C:\\a.pdf", SessionOrigin.Session), ("C:\\b.pdf", SessionOrigin.Session), ("C:\\c.pdf", SessionOrigin.Session), ("C:\\b.pdf", SessionOrigin.Startup)], Opens(plan));
    }

    [Trait("Req", "F20")]
    [Fact] // U-F20-02: several startup files keep their order; the last one ends up active
    public void U_F20_02_several_startup_files_keep_their_order()
    {
        var plan = Session.Plan(Abc, ["C:\\d.pdf", "C:\\e.pdf"], restore: true);
        Assert.Equal([("C:\\d.pdf", SessionOrigin.Startup), ("C:\\e.pdf", SessionOrigin.Startup)], Opens(plan)[3..]);
        Assert.Equal(5, plan.Opens.Count);
    }

    [Trait("Req", "F20")]
    [Fact] // U-F20-02: option off
    public void U_F20_02_with_the_option_off_only_the_startup_files_open()
    {
        var plan = Session.Plan(Abc, ["C:\\d.pdf"], restore: false);
        Assert.Equal([("C:\\d.pdf", SessionOrigin.Startup)], Opens(plan));
        Assert.Null(plan.ActivePath);
        Assert.Empty(Session.Plan(Abc, [], restore: false).Opens);
    }

    [Trait("Req", "F20")]
    [Fact] // U-F20-02: empty session
    public void U_F20_02_an_empty_or_absent_session_gives_only_the_startup_files()
    {
        Assert.Equal([("C:\\d.pdf", SessionOrigin.Startup)], Opens(Session.Plan(new SessionState([], 0), ["C:\\d.pdf"], restore: true)));
        Assert.Equal([("C:\\d.pdf", SessionOrigin.Startup)], Opens(Session.Plan(null, ["C:\\d.pdf"], restore: true)));
        Assert.Empty(Session.Plan(null, [], restore: true).Opens);
    }
}

public class ClosedTabsTests
{
    [Trait("Req", "F20")]
    [Fact] // U-F20-03: 20 at most, the oldest leaves
    public void U_F20_03_twenty_one_pushes_keep_twenty_and_drop_the_oldest()
    {
        Assert.Equal(20, ClosedTabs.Max);
        var tabs = new ClosedTabs();
        for (var i = 1; i <= 21; i++) tabs.Push($"C:\\f{i}.pdf");
        Assert.Equal(20, tabs.Count);
        var popped = new List<string?>();
        while (tabs.Count > 0) popped.Add(tabs.Pop());
        Assert.Equal(Enumerable.Range(2, 20).Reverse().Select(i => $"C:\\f{i}.pdf"), popped);        // LIFO, f1 is gone
    }

    [Trait("Req", "F20")]
    [Fact] // U-F20-03: a path already in the stack moves to the top
    public void U_F20_03_a_duplicate_is_moved_to_the_top_not_repeated()
    {
        var tabs = new ClosedTabs();
        tabs.Push("C:\\a.pdf");
        tabs.Push("C:\\b.pdf");
        tabs.Push("C:\\a.pdf");
        Assert.Equal(2, tabs.Count);
        Assert.Equal("C:\\a.pdf", tabs.Pop());
        Assert.Equal("C:\\b.pdf", tabs.Pop());
    }

    [Trait("Req", "F20")]
    [Fact] // U-F20-03
    public void U_F20_03_pop_on_an_empty_stack_is_null_and_the_order_is_last_in_first_out()
    {
        var tabs = new ClosedTabs();
        Assert.Null(tabs.Pop());
        tabs.Push("C:\\a.pdf");
        tabs.Push("C:\\b.pdf");
        Assert.Equal("C:\\b.pdf", tabs.Pop());
        Assert.Equal("C:\\a.pdf", tabs.Pop());
        Assert.Null(tabs.Pop());
    }
}

public sealed class SessionSettingsTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    string Path => _dir.File("settings.json");

    SettingsStore Store(string? json = null)
    {
        if (json != null) File.WriteAllText(Path, json);
        return new SettingsStore(Path);
    }

    JsonObject Root() => JsonNode.Parse(File.ReadAllText(Path))!.AsObject();

    const string Others = "\"window\":{\"x\":1,\"y\":2,\"width\":800,\"height\":600,\"dpi\":96,\"maximized\":false},"
        + "\"preferences\":{\"scrollMode\":1},\"lastPages\":[{\"fingerprint\":\"0123456789abcdef0123456789abcdef\",\"page\":3}],"
        + "\"recentFiles\":[\"C:\\\\r.pdf\"],\"defaultSignature\":\"a.png\"";

    [Trait("Req", "F20")]
    [Fact] // U-F20-04
    public void U_F20_04_session_and_restoreSession_round_trip()
    {
        var store = Store("{" + Others + "}");
        Assert.Empty(store.LoadSession().Files);
        Assert.True(store.LoadRestoreSession());                              // absent = on
        store.SaveSession(new SessionState(["C:\\a.pdf", "C:\\b.pdf"], 1));
        var back = new SettingsStore(Path).LoadSession();
        Assert.Equal(["C:\\a.pdf", "C:\\b.pdf"], back.Files.ToArray());
        Assert.Equal(1, back.Active);
        store.SaveRestoreSession(false);
        Assert.False(new SettingsStore(Path).LoadRestoreSession());
        store.SaveRestoreSession(true);
        Assert.True(new SettingsStore(Path).LoadRestoreSession());
    }

    [Trait("Req", "F20")]
    [Fact] // U-F20-04: the list of open files must not stay on disk once the user turned the option off
    public void U_F20_04_turning_the_option_off_removes_the_session_key()
    {
        var store = Store("{" + Others + "}");
        store.SaveSession(new SessionState(["C:\\a.pdf"], 0));
        Assert.True(Root().ContainsKey("session"));
        store.SaveRestoreSession(false);
        Assert.False(Root().ContainsKey("session"));
        Assert.False(Root()["restoreSession"]!.GetValue<bool>());
        Assert.Empty(new SettingsStore(Path).LoadSession().Files);
    }

    [Trait("Req", "F20")]
    [Fact] // U-F20-04: the other keys survive every session write
    public void U_F20_04_other_keys_are_kept()
    {
        var store = Store("{" + Others + "}");
        var before = Root();
        store.SaveSession(new SessionState(["C:\\a.pdf"], 0));
        store.SaveRestoreSession(false);
        var after = Root();
        foreach (var key in new[] { "window", "preferences", "lastPages", "recentFiles", "defaultSignature" })
            Assert.Equal(before[key]!.ToJsonString(), after[key]!.ToJsonString());
    }

    [Trait("Req", "F20")]
    [Fact] // U-F20-04: a damaged session reads as "nothing saved"
    public void U_F20_04_damaged_session_content_reads_as_an_empty_session()
    {
        var store = Store("{\"session\":{\"files\":[5,\"x\"],\"active\":\"y\"}}");
        Assert.Empty(store.LoadSession().Files);
    }
}
