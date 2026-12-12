using Xunit;

namespace VersoPdf.E2E;

// Self-check of the harness that protects the user's real data (Production.SettingsSnapshot), on temporary folders: the app's
// migration and writes are simulated by hand; no app is launched.
public sealed class ProductionSnapshotTests : IDisposable
{
    readonly string _temp = Path.Combine(Path.GetTempPath(), "versopdf-e2e-snapshot-" + Guid.NewGuid().ToString("N"));
    string Roaming => Path.Combine(_temp, "roaming");
    string Local => Path.Combine(_temp, "local");
    string LegacySettings => Path.Combine(Local, "PdfReader", "settings.json");
    string Settings => Path.Combine(Local, "VersoPDF", "settings.json");
    string LegacySignatures => Path.Combine(Roaming, "PdfReader", "signatures");
    string Signatures => Path.Combine(Roaming, "VersoPDF", "signatures");
    string RunLog => Path.Combine(Local, "VersoPDF", "logs", "versopdf-20261122.log");

    public ProductionSnapshotTests() => Directory.CreateDirectory(_temp);

    public void Dispose() => Directory.Delete(_temp, true);

    Production.SettingsSnapshot Snapshot() => new(Roaming, Local);

    static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    void WriteLegacy()
    {
        Write(LegacySettings, "{\"window\":1}");
        Write(Path.Combine(LegacySignatures, "sig.png"), "signature");
    }

    // What the delivered exe does at startup when the migration is pending, then while it runs.
    void SimulateMigratingRun()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Settings)!);
        File.Move(LegacySettings, Settings);
        Directory.CreateDirectory(Path.GetDirectoryName(Signatures)!);
        Directory.Move(LegacySignatures, Signatures);
        File.WriteAllText(Settings, "{\"window\":1,\"recentFiles\":[\"C:\\\\x.pdf\"]}");
        Write(RunLog, "log");
    }

    [Fact(Timeout = 30_000)]
    public void Pending_migration_is_reversed_by_renaming_back()
    {
        WriteLegacy();
        var snapshot = Snapshot();
        SimulateMigratingRun();
        snapshot.AssertUnchanged(); // the reference is the legacy content; recentFiles is ignored
        snapshot.Dispose();
        Assert.Equal("{\"window\":1}", File.ReadAllText(LegacySettings));
        Assert.Equal("signature", File.ReadAllText(Path.Combine(LegacySignatures, "sig.png")));
        Assert.False(File.Exists(Settings));
        Assert.False(Directory.Exists(Path.Combine(Roaming, "VersoPDF"))); // created by the run, empty after the move back
        Assert.True(File.Exists(RunLog)); // logs and WebView2 data of the run stay
    }

    [Fact(Timeout = 30_000)]
    public void Already_migrated_data_is_kept_and_only_the_runs_writes_are_undone()
    {
        Write(Settings, "{\"window\":2}");
        Write(Path.Combine(Signatures, "sig.png"), "new");
        Write(LegacySettings, "{\"old\":1}");
        Write(Path.Combine(LegacySignatures, "sig.png"), "old");
        var snapshot = Snapshot();
        File.WriteAllText(Settings, "{\"window\":2,\"recentFiles\":[]}");
        snapshot.AssertUnchanged();
        snapshot.Dispose();
        Assert.Equal("{\"window\":2}", File.ReadAllText(Settings));
        Assert.Equal("new", File.ReadAllText(Path.Combine(Signatures, "sig.png")));
        Assert.Equal("{\"old\":1}", File.ReadAllText(LegacySettings));
        Assert.Equal("old", File.ReadAllText(Path.Combine(LegacySignatures, "sig.png")));
    }

    [Fact(Timeout = 30_000)]
    public void Without_any_data_only_the_settings_file_created_by_the_run_is_deleted()
    {
        var snapshot = Snapshot();
        Write(Settings, "{\"recentFiles\":[]}");
        Write(RunLog, "log");
        snapshot.AssertUnchanged();
        snapshot.Dispose();
        Assert.False(File.Exists(Settings));
        Assert.True(File.Exists(RunLog));
        Assert.False(Directory.Exists(Path.Combine(Roaming, "VersoPDF")));
    }

    [Fact(Timeout = 30_000)]
    public void A_failed_migration_leaves_the_legacy_data_and_the_settings_created_by_the_run_are_deleted()
    {
        WriteLegacy();
        var snapshot = Snapshot();
        Directory.CreateDirectory(Path.Combine(Roaming, "VersoPDF")); // the migration created it, then the move failed
        Write(Settings, "{\"recentFiles\":[]}");
        snapshot.Dispose();
        Assert.Equal("{\"window\":1}", File.ReadAllText(LegacySettings));
        Assert.Equal("signature", File.ReadAllText(Path.Combine(LegacySignatures, "sig.png")));
        Assert.False(File.Exists(Settings));
        Assert.False(Directory.Exists(Path.Combine(Roaming, "VersoPDF")));
    }

    // F20: the delivered exe would reopen the user's real session; the harness turns the option off first and puts everything back.
    [Fact(Timeout = 30_000)]
    public void Session_restore_is_switched_off_in_existing_settings_and_the_exact_bytes_come_back()
    {
        const string original = "{ \"window\" : 2,\n  \"session\": {\"files\":[\"C:\\\\a.pdf\"],\"active\":0} }";
        Write(Settings, original);
        var before = File.ReadAllBytes(Settings);
        var snapshot = Snapshot();
        snapshot.DisableSessionRestore();
        var written = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Settings))!.AsObject();
        Assert.False(written["restoreSession"]!.GetValue<bool>());
        Assert.Equal(2, written["window"]!.GetValue<int>());                    // the other keys are kept
        File.WriteAllText(Settings, "{\"window\":2,\"restoreSession\":false,\"session\":{\"files\":[\"C:\\\\b.pdf\"],\"active\":0},\"recentFiles\":[]}");
        snapshot.AssertUnchanged();                                              // session, restoreSession and recentFiles are ignored
        snapshot.Dispose();
        Assert.Equal(before, File.ReadAllBytes(Settings));
    }

    [Fact(Timeout = 30_000)]
    public void Session_restore_is_switched_off_without_any_settings_and_the_file_is_deleted_afterwards()
    {
        var snapshot = Snapshot();
        snapshot.DisableSessionRestore();
        Assert.False(System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Settings))!["restoreSession"]!.GetValue<bool>());
        snapshot.AssertUnchanged();
        snapshot.Dispose();
        Assert.False(File.Exists(Settings));
    }

    [Fact(Timeout = 30_000)]
    public void Session_restore_is_switched_off_on_top_of_the_legacy_content_when_a_migration_is_pending()
    {
        WriteLegacy();
        var snapshot = Snapshot();
        snapshot.DisableSessionRestore();
        var written = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Settings))!.AsObject();
        Assert.Equal(1, written["window"]!.GetValue<int>());
        Assert.False(written["restoreSession"]!.GetValue<bool>());
        snapshot.AssertUnchanged();
        snapshot.Dispose();
        Assert.False(File.Exists(Settings));                                     // created by the harness: deleted
        Assert.Equal("{\"window\":1}", File.ReadAllText(LegacySettings));        // the user's legacy data is untouched
        Assert.Equal("signature", File.ReadAllText(Path.Combine(LegacySignatures, "sig.png")));
    }

    [Fact(Timeout = 30_000)]
    public void Only_session_restoreSession_and_recentFiles_are_ignored_by_AssertUnchanged()
    {
        Write(Settings, "{\"window\":2}");
        var snapshot = Snapshot();
        File.WriteAllText(Settings, "{\"window\":2,\"session\":{\"files\":[],\"active\":0},\"restoreSession\":false,\"recentFiles\":[]}");
        snapshot.AssertUnchanged();
        File.WriteAllText(Settings, "{\"window\":3,\"session\":{\"files\":[],\"active\":0}}");
        Assert.ThrowsAny<Exception>(snapshot.AssertUnchanged);                   // any other change is still caught
        File.WriteAllText(Settings, "{\"window\":2}");
        snapshot.Dispose();
    }

    [Fact(Timeout = 30_000)]
    public void An_unexpected_state_fails_loudly_and_deletes_nothing()
    {
        WriteLegacy();
        var snapshot = Snapshot();
        Write(Path.Combine(Signatures, "sig.png"), "copy"); // a copy instead of a move: the harness cannot tell what is safe to delete
        var e = Assert.ThrowsAny<Exception>(snapshot.Dispose);
        Assert.Contains(Signatures, e.Message, StringComparison.Ordinal);
        Assert.Equal("copy", File.ReadAllText(Path.Combine(Signatures, "sig.png")));
        Assert.Equal("signature", File.ReadAllText(Path.Combine(LegacySignatures, "sig.png")));
        Assert.Equal("{\"window\":1}", File.ReadAllText(LegacySettings));
    }
}
