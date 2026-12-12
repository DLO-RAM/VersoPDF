using VersoPdf.Resilience;
using VersoPdf.Web;
using Xunit;

namespace VersoPdf.Tests;

// Navigation (pure part) and crash policy. Requirements: S2, and "a crash only takes down one tab".
public class NavigationPolicyTests
{
    const string Initial = "https://versopdf-1.invalid/pdfjs/web/viewer.html?file=/doc/3";
    static NavigationPolicy Policy() => new(Initial);

    [Trait("Req", "S2")]
    [Theory] // U-NAV-01 (a fragment change inside the viewer is allowed, S2)
    [InlineData(Initial)]
    [InlineData(Initial + "#page=2")]
    public void U_NAV_01_the_tabs_own_url_is_allowed(string url)
    {
        Assert.Equal(NavigationVerdict.Allow, Policy().Decide(url, isUserInitiated: false));
        Assert.Equal(NavigationVerdict.Allow, Policy().Decide(url, isUserInitiated: true));
    }

    [Trait("Req", "S2")]
    [Theory] // U-NAV-02: never allowed, never offered to the browser, whoever started them
    [InlineData("https://versopdf-2.invalid/pdfjs/web/viewer.html?file=/doc/3")]
    [InlineData("https://versopdf-1.invalid/pdfjs/web/viewer.html?file=https://evil/x.pdf")]
    [InlineData("https://versopdf-1.invalid/pdfjs/web/viewer.html?file=/doc/4")]
    [InlineData("https://versopdf-1.invalid/pdfjs/web/viewer.html")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("data:text/html,<script>1</script>")]
    [InlineData("blob:https://versopdf-1.invalid/00000000-0000-0000-0000-000000000000")]
    [InlineData("javascript:alert(1)")]
    [InlineData("about:blank")]
    [InlineData("edge://settings")]
    [InlineData("http://versopdf-1.invalid/pdfjs/web/viewer.html?file=/doc/3")]
    [InlineData("")]
    [InlineData("not a url")]
    public void U_NAV_02_everything_else_is_blocked(string url)
    {
        Assert.Equal(NavigationVerdict.Block, Policy().Decide(url, isUserInitiated: false));
        Assert.Equal(NavigationVerdict.Block, Policy().Decide(url, isUserInitiated: true));
    }

    [Trait("Req", "S2")]
    [Theory] // U-NAV-03
    [InlineData("https://example.com/a?b#c", "https://example.com/a?b#c")]
    [InlineData("http://example.com/", "http://example.com/")]
    [InlineData("mailto:a@b.c", "mailto:a@b.c")]
    [InlineData("https://b\u00fccher.example/", "https://xn--bcher-kva.example/")] // IDN shown as punycode
    public void U_NAV_03_valid_external_urls_are_accepted_and_normalized(string url, string expected)
    {
        Assert.True(NavigationPolicy.TryValidateExternal(url, out var abs));
        Assert.Equal(expected, abs);
        Assert.Equal(NavigationVerdict.OfferExternalOpen, Policy().Decide(url, isUserInitiated: true));
    }

    [Trait("Req", "S2")]
    [Theory] // U-NAV-03
    [InlineData("ftp://example.com/x")]
    [InlineData("ms-settings:defaultapps")]
    [InlineData("search-ms:query=x")]
    [InlineData("file:///C:/x.pdf")]
    [InlineData(@"\\srv\x")]
    [InlineData("https://user:pw@host/")]
    [InlineData("https://user@host/")]
    [InlineData("https://exa\u0001mple.com/")]
    [InlineData("https://example.com/a\nb")]
    [InlineData("relative/path")]
    [InlineData("")]
    public void U_NAV_03_other_external_urls_are_refused(string url)
    {
        Assert.False(NavigationPolicy.TryValidateExternal(url, out _));
        Assert.Equal(NavigationVerdict.Block, Policy().Decide(url, isUserInitiated: true));
    }

    [Trait("Req", "S2")]
    [Fact] // U-NAV-03 length limit: 2048 accepted, 2049 refused
    public void U_NAV_03_url_length_is_capped_at_2048()
    {
        var ok = "https://example.com/" + new string('a', 2048 - "https://example.com/".Length);
        Assert.Equal(2048, ok.Length);
        Assert.True(NavigationPolicy.TryValidateExternal(ok, out _));
        Assert.False(NavigationPolicy.TryValidateExternal(ok + "a", out _));
    }

    [Trait("Req", "S2")]
    [Theory] // U-NAV-04: not started by the user -> nothing is offered, nothing opens
    [InlineData("https://example.com/")]
    [InlineData("mailto:a@b.c")]
    public void U_NAV_04_external_navigation_not_initiated_by_the_user_is_blocked(string url)
    {
        Assert.Equal(NavigationVerdict.Block, Policy().Decide(url, isUserInitiated: false));
    }
}

// Crash policy, a pure table. Inputs carry their own clock so tests need no sleeping.
public class CrashPolicyTests
{
    static readonly DateTimeOffset Now = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    static CrashHistory History(int[]? renderCrashSecondsAgo = null, int unresponsive = 1, int[]? recreationSecondsAgo = null, bool dirty = false) =>
        new(Now, (renderCrashSecondsAgo ?? []).Select(s => Now.AddSeconds(-s)).ToArray(), unresponsive, (recreationSecondsAgo ?? []).Select(s => Now.AddSeconds(-s)).ToArray(), dirty);

    [Trait("Req", "F2")]
    [Theory] // U-CR-01: render process exit, first crash of the tab in 60 s -> reload
    [InlineData(ProcessFailureKind.RenderProcessExited)]
    [InlineData(ProcessFailureKind.FrameRenderProcessExited)]
    public void U_CR_01_first_render_crash_reloads_the_tab(ProcessFailureKind kind)
    {
        Assert.Equal(CrashAction.ReloadTab, CrashPolicy.Decide(kind, ProcessFailureReason.Unexpected, History()).Action);
        Assert.Equal(CrashAction.ReloadTab, CrashPolicy.Decide(kind, ProcessFailureReason.Unexpected, History([61])).Action); // previous one is old
    }

    [Trait("Req", "F2")]
    [Theory]
    [InlineData(ProcessFailureKind.RenderProcessExited)]
    [InlineData(ProcessFailureKind.FrameRenderProcessExited)]
    public void U_CR_01_second_render_crash_within_60_seconds_shows_the_error_panel(ProcessFailureKind kind)
    {
        Assert.Equal(CrashAction.ShowErrorPanel, CrashPolicy.Decide(kind, ProcessFailureReason.Unexpected, History([30])).Action);
        Assert.Equal(CrashAction.ShowErrorPanel, CrashPolicy.Decide(kind, ProcessFailureReason.Unexpected, History([59])).Action);
    }

    [Trait("Req", "F2")]
    [Fact]
    public void U_CR_01_unsaved_changes_are_reported_lost_only_when_the_tab_was_dirty()
    {
        Assert.True(CrashPolicy.Decide(ProcessFailureKind.RenderProcessExited, ProcessFailureReason.Unexpected, History(dirty: true)).UnsavedChangesLost);
        Assert.False(CrashPolicy.Decide(ProcessFailureKind.RenderProcessExited, ProcessFailureReason.Unexpected, History(dirty: false)).UnsavedChangesLost);
    }

    [Trait("Req", "F2")]
    [Fact]
    public void U_CR_01_unresponsive_renderer_shows_a_banner_from_the_second_consecutive_event_and_never_closes_the_tab()
    {
        Assert.Equal(CrashAction.LogOnly, CrashPolicy.Decide(ProcessFailureKind.RenderProcessUnresponsive, ProcessFailureReason.Unexpected, History(unresponsive: 1)).Action);
        Assert.Equal(CrashAction.ShowUnresponsiveBanner, CrashPolicy.Decide(ProcessFailureKind.RenderProcessUnresponsive, ProcessFailureReason.Unexpected, History(unresponsive: 2)).Action);
        Assert.Equal(CrashAction.ShowUnresponsiveBanner, CrashPolicy.Decide(ProcessFailureKind.RenderProcessUnresponsive, ProcessFailureReason.Unexpected, History(unresponsive: 7)).Action);
    }

    [Trait("Req", "F2")]
    [Theory]
    [InlineData(ProcessFailureKind.GpuProcessExited)]
    [InlineData(ProcessFailureKind.UtilityProcessExited)]
    [InlineData(ProcessFailureKind.SandboxHelperProcessExited)]
    [InlineData(ProcessFailureKind.PpapiPluginProcessExited)]
    [InlineData(ProcessFailureKind.PpapiBrokerProcessExited)]
    [InlineData(ProcessFailureKind.UnknownProcessExited)]
    public void U_CR_01_auxiliary_process_exits_are_only_logged(ProcessFailureKind kind)
    {
        Assert.Equal(CrashAction.LogOnly, CrashPolicy.Decide(kind, ProcessFailureReason.Unexpected, History([5, 10], 5, [1, 2], true)).Action);
    }

    [Trait("Req", "F2")]
    [Fact] // U-CR-02
    public void U_CR_02_browser_process_exit_recreates_the_environment_at_most_twice_in_five_minutes()
    {
        var k = ProcessFailureKind.BrowserProcessExited;
        Assert.Equal(CrashAction.RecreateEnvironmentAndReloadAll, CrashPolicy.Decide(k, ProcessFailureReason.Unexpected, History()).Action);
        Assert.Equal(CrashAction.RecreateEnvironmentAndReloadAll, CrashPolicy.Decide(k, ProcessFailureReason.Unexpected, History(recreationSecondsAgo: [100])).Action);
        Assert.Equal(CrashAction.GiveUp, CrashPolicy.Decide(k, ProcessFailureReason.Unexpected, History(recreationSecondsAgo: [100, 200])).Action);
        Assert.Equal(CrashAction.RecreateEnvironmentAndReloadAll, CrashPolicy.Decide(k, ProcessFailureReason.Unexpected, History(recreationSecondsAgo: [100, 301])).Action);
    }

    [Trait("Req", "F2")]
    [Theory]
    [InlineData(ProcessFailureReason.OutOfMemory, CrashMessage.OutOfMemory)]
    [InlineData(ProcessFailureReason.LaunchFailed, CrashMessage.LaunchFailed)]
    [InlineData(ProcessFailureReason.Unexpected, CrashMessage.Generic)]
    public void U_CR_01_reason_selects_the_user_message(ProcessFailureReason reason, CrashMessage expected)
    {
        Assert.Equal(expected, CrashPolicy.Decide(ProcessFailureKind.RenderProcessExited, reason, History()).Message);
    }
}
