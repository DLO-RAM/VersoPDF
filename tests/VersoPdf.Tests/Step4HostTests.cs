using System.Text.Json;
using VersoPdf.Resilience;
using VersoPdf.Web;
using VersoPdf.Windowing;
using Xunit;

namespace VersoPdf.Tests;

// F11 settings: preferences and last-page list in settings.json.
// File shape (contract): {"preferences":{"scrollMode":int,"spreadMode":int,"sidebarView":int,"defaultZoom":string|int,"freeTextSize":int,
// "freeTextColor":"#rrggbb","inkColor":"#rrggbb","inkThickness":int,"highlightColor":"#rrggbb"},"lastPages":[{"fingerprint":"<32 hex>","page":int},...]}
// lastPages is ordered most recently used first, bounded to SettingsStore.MaxLastPages.
public sealed class PreferencesStoreTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();
    string Path => _dir.File("settings.json");
    static string Fp(int i) => i.ToString("x32", System.Globalization.CultureInfo.InvariantCulture);

    [Trait("Req", "F11")]
    [Fact]
    public void Missing_file_gives_no_preferences_and_no_last_pages()
    {
        var s = new SettingsStore(Path);
        Assert.Equal(new UiPreferences(), s.LoadPreferences());
        Assert.Empty(s.LoadLastPages());
    }

    [Trait("Req", "F11")]
    [Fact]
    public void Preferences_round_trip_and_use_the_documented_json_names()
    {
        var prefs = new UiPreferences
        {
            ScrollMode = 1, SpreadMode = 2, SidebarView = 3, DefaultZoom = "page-fit", FreeTextSize = 24, FreeTextColor = "#ff0000",
            InkColor = "#00ff00", InkThickness = 7, HighlightColor = "#53ffbc",
        };
        new SettingsStore(Path).SavePreferences(prefs);
        Assert.Equal(prefs, new SettingsStore(Path).LoadPreferences());
        using var doc = JsonDocument.Parse(File.ReadAllText(Path));
        var p = doc.RootElement.GetProperty("preferences");
        Assert.Equal(1, p.GetProperty("scrollMode").GetInt32());
        Assert.Equal(2, p.GetProperty("spreadMode").GetInt32());
        Assert.Equal(3, p.GetProperty("sidebarView").GetInt32());
        Assert.Equal("page-fit", p.GetProperty("defaultZoom").GetString());
        Assert.Equal(24, p.GetProperty("freeTextSize").GetInt32());
        Assert.Equal("#ff0000", p.GetProperty("freeTextColor").GetString());
        Assert.Equal("#00ff00", p.GetProperty("inkColor").GetString());
        Assert.Equal(7, p.GetProperty("inkThickness").GetInt32());
        Assert.Equal("#53ffbc", p.GetProperty("highlightColor").GetString());
        Assert.Empty(Directory.GetFiles(_dir.Path, "*.tmp"));
    }

    [Trait("Req", "F11")]
    [Fact]
    public void Numeric_zoom_round_trips()
    {
        new SettingsStore(Path).SavePreferences(new UiPreferences { DefaultZoom = "150" });
        Assert.Equal("150", new SettingsStore(Path).LoadPreferences().DefaultZoom);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path));
        Assert.Equal(150, doc.RootElement.GetProperty("preferences").GetProperty("defaultZoom").GetInt32());
    }

    [Trait("Req", "F11")]
    [Fact] // each bad value is dropped on its own; good ones survive; unknown keys ignored
    public void Invalid_values_in_the_file_are_dropped_individually()
    {
        File.WriteAllText(Path, """
        {"preferences":{"scrollMode":1,"spreadMode":9,"sidebarView":"two","defaultZoom":"huge","freeTextSize":4,
        "freeTextColor":"red","inkColor":"#00ff00","inkThickness":21,"highlightColor":"#53FFBCxx","evil":"x","path":"C:\\x"}}
        """);
        var p = new SettingsStore(Path).LoadPreferences();
        Assert.Equal(new UiPreferences { ScrollMode = 1, InkColor = "#00ff00" }, p);
    }

    [Trait("Req", "F11")]
    [Theory]
    [InlineData("{broken")]
    [InlineData("[]")]
    [InlineData("{\"preferences\":5}")]
    [InlineData("{\"preferences\":[1,2]}")]
    [InlineData("")]
    public void Unusable_file_gives_no_preferences(string content)
    {
        File.WriteAllText(Path, content);
        Assert.Equal(new UiPreferences(), new SettingsStore(Path).LoadPreferences());
    }

    [Trait("Req", "F11")]
    [Fact] // per-PC settings share one file: writers must not clobber each other's keys
    public void Saving_preferences_keeps_window_placement_language_and_last_pages_and_vice_versa()
    {
        var s = new SettingsStore(Path);
        File.WriteAllText(Path, "{\"language\":\"fr\"}");
        s.SavePlacement(new SavedPlacement(new PixelRect(1, 2, 300, 400), 96, false, null));
        s.SetLastPage(Fp(1), 4);
        s.SavePreferences(new UiPreferences { ScrollMode = 2 });
        s.SavePlacement(new SavedPlacement(new PixelRect(5, 6, 700, 800), 96, true, null));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path));
        Assert.Equal("fr", doc.RootElement.GetProperty("language").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("preferences").GetProperty("scrollMode").GetInt32());
        Assert.Equal(700, doc.RootElement.GetProperty("window").GetProperty("width").GetInt32());
        Assert.Equal(4, s.LoadLastPages().Single().Page);
    }

    [Trait("Req", "F11")]
    [Fact]
    public void Last_page_is_remembered_per_fingerprint_most_recent_first_without_duplicates()
    {
        var s = new SettingsStore(Path);
        Assert.True(s.SetLastPage(Fp(1), 3));
        Assert.True(s.SetLastPage(Fp(2), 5));
        Assert.True(s.SetLastPage(Fp(1), 9));      // updates and moves to the front
        var pages = s.LoadLastPages();
        Assert.Equal([new LastPageEntry(Fp(1), 9), new LastPageEntry(Fp(2), 5)], pages);
        Assert.Equal(9, new SettingsStore(Path).LoadLastPages()[0].Page);
    }

    [Trait("Req", "F11")]
    [Fact]
    public void Last_page_list_is_bounded_and_keeps_the_most_recent_entries()
    {
        Assert.InRange(SettingsStore.MaxLastPages, 50, 1000);
        var s = new SettingsStore(Path);
        var n = SettingsStore.MaxLastPages + 50;
        for (var i = 1; i <= n; i++) s.SetLastPage(Fp(i), 2);
        var pages = s.LoadLastPages();
        Assert.Equal(SettingsStore.MaxLastPages, pages.Count);
        Assert.Equal(Fp(n), pages[0].Fingerprint);
        Assert.DoesNotContain(pages, e => e.Fingerprint == Fp(1));
        Assert.Contains(pages, e => e.Fingerprint == Fp(n - SettingsStore.MaxLastPages + 1));
    }

    [Trait("Req", "F11")]
    [Theory] // refused without throwing and without writing an entry
    [InlineData("not-a-fingerprint", 3)]
    [InlineData("0123456789ABCDEF0123456789ABCDEF", 3)]
    [InlineData("0123456789abcdef0123456789abcde", 3)]
    [InlineData("0123456789abcdef0123456789abcdef", 0)]
    [InlineData("0123456789abcdef0123456789abcdef", -2)]
    [InlineData("0123456789abcdef0123456789abcdef", 100001)]
    public void Invalid_last_page_entries_are_refused(string fingerprint, int page)
    {
        var s = new SettingsStore(Path);
        Assert.False(s.SetLastPage(fingerprint, page));
        Assert.Empty(s.LoadLastPages());
    }

    [Trait("Req", "F11")]
    [Fact] // a hostile or corrupt file cannot make the list unbounded or inject odd entries
    public void Loading_a_huge_or_corrupt_last_page_list_is_bounded_and_filtered()
    {
        var entries = new List<string> { "{\"fingerprint\":\"bad\",\"page\":2}", "{\"fingerprint\":\"" + Fp(1) + "\",\"page\":0}", "{\"fingerprint\":\"" + Fp(2) + "\",\"page\":7}",
            "{\"fingerprint\":\"" + Fp(2) + "\",\"page\":8}", "7", "{\"page\":3}" };
        for (var i = 10; i < 10_000; i++) entries.Add("{\"fingerprint\":\"" + Fp(i) + "\",\"page\":2}");
        File.WriteAllText(Path, "{\"lastPages\":[" + string.Join(",", entries) + "]}");
        var pages = new SettingsStore(Path).LoadLastPages();
        Assert.Equal(SettingsStore.MaxLastPages, pages.Count);
        Assert.Equal(new LastPageEntry(Fp(2), 7), pages[0]);                 // first valid one wins, duplicate dropped
        Assert.Equal(pages.Count, pages.Select(p => p.Fingerprint).Distinct().Count());
        Assert.All(pages, p => Assert.InRange(p.Page, 1, 100_000));
    }
}

// S2 + U-NAV-05: the confirmation shows the real URL; nothing opens without an explicit yes.
public class ExternalLinkHandlerTests
{
    sealed class Launcher : IExternalLauncher
    {
        public List<string> Opened { get; } = [];
        public void Open(string absoluteUrl) => Opened.Add(absoluteUrl);
    }

    [Trait("Req", "S2")]
    [Fact] // U-NAV-05
    public void U_NAV_05_confirmation_text_contains_the_real_absolute_url_and_cancel_opens_nothing()
    {
        var launcher = new Launcher();
        var messages = new List<string>();
        var h = new ExternalLinkHandler(m =>
        {
            messages.Add(m);
            return false;
        }, launcher);
        h.Handle("https://example.com/a?b#c", isUserInitiated: true);
        Assert.Single(messages);
        Assert.Contains("https://example.com/a?b#c", messages[0]);
        Assert.Empty(launcher.Opened);
    }

    [Trait("Req", "S2")]
    [Fact]
    public void U_NAV_05_yes_opens_exactly_once_with_the_exact_url()
    {
        var launcher = new Launcher();
        new ExternalLinkHandler(_ => true, launcher).Handle("https://example.com/a?b#c", isUserInitiated: true);
        Assert.Equal(["https://example.com/a?b#c"], launcher.Opened);
    }

    [Trait("Req", "S2")]
    [Fact] // homograph defence: the IDN host is shown as punycode, and it is the punycode URL that gets opened
    public void U_NAV_05_idn_host_is_shown_and_opened_as_punycode()
    {
        var launcher = new Launcher();
        var messages = new List<string>();
        new ExternalLinkHandler(m =>
        {
            messages.Add(m);
            return true;
        }, launcher).Handle("https://b\u00fccher.example/x", isUserInitiated: true);
        Assert.Contains("https://xn--bcher-kva.example/x", messages.Single());
        Assert.DoesNotContain("b\u00fccher", messages.Single());
        Assert.Equal(["https://xn--bcher-kva.example/x"], launcher.Opened);
    }

    [Trait("Req", "S2")]
    [Theory] // invalid or not user-initiated: no dialog at all, nothing opened
    [InlineData("ftp://example.com/x", true)]
    [InlineData("file:///C:/Windows/win.ini", true)]
    [InlineData("javascript:alert(1)", true)]
    [InlineData("https://user:pw@example.com/", true)]
    [InlineData("https://example.com/\u0001", true)]
    [InlineData("https://example.com/", false)]
    [InlineData("mailto:a@b.c", false)]
    public void U_NAV_05_refused_links_never_prompt_or_open(string url, bool userInitiated)
    {
        var launcher = new Launcher();
        var asked = 0;
        new ExternalLinkHandler(_ =>
        {
            asked++;
            return true;
        }, launcher).Handle(url, userInitiated);
        Assert.Equal(0, asked);
        Assert.Empty(launcher.Opened);
    }

    [Trait("Req", "S2")]
    [Fact] // U-NAV-06: homograph defence for mail links too: the recipient's IDN host is shown and launched as punycode
    public void U_NAV_06_mailto_idn_host_is_shown_and_opened_as_punycode()
    {
        var launcher = new Launcher();
        var messages = new List<string>();
        new ExternalLinkHandler(m =>
        {
            messages.Add(m);
            return true;
        }, launcher).Handle("mailto:user@pаypal.com", isUserInitiated: true);
        Assert.Contains("mailto:user@xn--pypal-4ve.com", messages.Single(), StringComparison.Ordinal);
        Assert.DoesNotContain("pаypal", messages.Single(), StringComparison.Ordinal);
        Assert.Equal(["mailto:user@xn--pypal-4ve.com"], launcher.Opened);
    }

    [Trait("Req", "S2")]
    [Fact] // U-NAV-06: the kept fields of a mail link survive, the host is still punycode
    public void U_NAV_06_mailto_idn_host_with_a_subject_keeps_the_subject_and_uses_punycode()
    {
        Assert.True(NavigationPolicy.TryValidateExternal("mailto:user@pаypal.com?subject=hi", out var abs));
        Assert.Equal("mailto:user@xn--pypal-4ve.com?subject=hi", abs);
    }
}

// Every async-void style handler goes through Ui.Run, which catches, logs and reports.
public class UiRunTests
{
    [Trait("Req", "F2")]
    [Fact] // U-CR-03
    public async Task U_CR_03_exception_in_a_task_is_caught_and_reported_and_never_escapes()
    {
        var reported = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var unobserved = 0;
        void OnUnobserved(object? s, UnobservedTaskExceptionEventArgs e) => Interlocked.Increment(ref unobserved);
        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            Ui.Report = e => reported.TrySetResult(e);
            Ui.Run(async () =>
            {
                await Task.Yield();
                throw new InvalidOperationException("boom");
            });
            var ex = await reported.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal("boom", ex.Message);
            Ui.Run(() => throw new InvalidOperationException("sync boom")); // synchronous throw inside the delegate too
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Assert.Equal(0, unobserved);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
            Ui.Report = null;
        }
    }

    [Trait("Req", "F2")]
    [Fact]
    public async Task U_CR_03_a_failing_reporter_does_not_escape_either()
    {
        Ui.Report = _ => throw new InvalidOperationException("reporter broke");
        try
        {
            Ui.Run(async () =>
            {
                await Task.Yield();
                throw new InvalidOperationException("boom");
            });
            await Task.Delay(300, TestContext.Current.CancellationToken);
        }
        finally
        {
            Ui.Report = null;
        }
    }
}

// Settings files that parse but make no sense must never throw, and a save repairs them.
public sealed class SettingsStoreRobustnessTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Trait("Req", "F9")]
    [Theory]
    [InlineData("{\"window\":{\"x\":1},\"window\":{\"x\":2}}")]
    [InlineData("{\"window\":{\"x\":1,\"y\":2,\"width\":500,\"height\":400,\"dpi\":96,\"maximized\":false},\"window\":{\"x\":9,\"y\":2,\"width\":500,\"height\":400,\"dpi\":96,\"maximized\":false}}")]
    [InlineData("[1,2,3]")]
    [InlineData("\"text\"")]
    [InlineData("null")]
    [InlineData("5")]
    [InlineData("{\"window\":\"big\"}")]
    [InlineData("{\"window\":[1]}")]
    [InlineData("{\"preferences\":{\"scrollMode\":1,\"scrollMode\":2},\"lastPages\":\"x\"}")]
    public void Odd_but_parseable_files_never_throw_and_a_save_repairs_them(string content)
    {
        var path = _dir.File("settings.json");
        File.WriteAllText(path, content);
        var s = new SettingsStore(path);
        Assert.Null(s.LoadPlacement());
        _ = s.LoadPreferences();
        Assert.Empty(s.LoadLastPages());
        var p = new SavedPlacement(new PixelRect(10, 20, 800, 600), 96, false, null);
        s.SavePlacement(p);
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
        Assert.Equal(p, new SettingsStore(path).LoadPlacement());
    }

    // U-F11-01: the background writer of settings.json logs any write failure and never stays wedged (SettingsStore.WriteLoop contract).
    [Trait("Req", "F11")]
    [Fact]
    public void U_F11_01_a_settings_write_failing_with_an_unexpected_exception_never_wedges_the_background_writer()
    {
        var store = new SettingsStore(_dir.File("settings\0.json"), background: true);   // an ArgumentException at write time
        store.SaveRestoreSession(false);
        Assert.Null(Record.Exception(() => store.Flush(TimeSpan.FromSeconds(5))));
        store.SaveRestoreSession(true);
        Assert.True(store.Flush(TimeSpan.FromSeconds(5)), "the writer did not run again after the failure");
    }
}

// Window-to-file identity (same file, any path spelling). Zero volume or index means "unknown", never "equal".
public class FileIdentityTests
{
    [Trait("Req", "F2")]
    [Fact]
    public void Zero_volume_or_index_is_not_a_valid_identity_and_never_matches()
    {
        var real = new VersoPdf.Documents.FileIdentity(7, 42);
        Assert.True(real.IsValid);
        var zeroIndex = new VersoPdf.Documents.FileIdentity(7, 0);
        var zeroVolume = new VersoPdf.Documents.FileIdentity(0, 42);
        var zeroBoth = new VersoPdf.Documents.FileIdentity(0, 0);
        Assert.All(new[] { zeroIndex, zeroVolume, zeroBoth }, z => Assert.False(z.IsValid));
        Assert.False(VersoPdf.Documents.FileIdentity.AreSame(zeroBoth, zeroBoth));
        Assert.False(VersoPdf.Documents.FileIdentity.AreSame(zeroIndex, new VersoPdf.Documents.FileIdentity(7, 0)));
        Assert.False(VersoPdf.Documents.FileIdentity.AreSame(zeroVolume, zeroVolume));
        Assert.False(VersoPdf.Documents.FileIdentity.AreSame(null, null));
        Assert.False(VersoPdf.Documents.FileIdentity.AreSame(real, null));
        Assert.True(VersoPdf.Documents.FileIdentity.AreSame(real, new VersoPdf.Documents.FileIdentity(7, 42)));
        Assert.False(VersoPdf.Documents.FileIdentity.AreSame(real, new VersoPdf.Documents.FileIdentity(7, 43)));
    }
}

// Dismissing the link confirmation (Esc, close button, any result other than the explicit Open button) must never open the link.
// Seam: ExternalLinkHandler.IsOpen(DialogResult) is true only for DialogResult.Yes (the "Open" button); the real prompt maps its buttons through it.
public class LinkPromptMappingTests
{
    [Trait("Req", "S2")]
    [Fact]
    public void Only_the_explicit_open_choice_opens_everything_else_is_cancel()
    {
        Assert.True(ExternalLinkHandler.IsOpen(System.Windows.Forms.DialogResult.Yes));
        foreach (var r in Enum.GetValues<System.Windows.Forms.DialogResult>().Where(r => r != System.Windows.Forms.DialogResult.Yes))
            Assert.False(ExternalLinkHandler.IsOpen(r), r.ToString());
        Assert.False(ExternalLinkHandler.IsOpen((System.Windows.Forms.DialogResult)999));
    }
}
