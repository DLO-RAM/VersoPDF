using VersoPdf.Windowing;
using Xunit;

namespace VersoPdf.Tests;

// U-F20-12: the session keeps a tab failed only because the engine (the WebView2 browser process) stopped: its file is fine
// and reopens at the next startup, whatever the window does meanwhile (recovery running, given up, shutdown agreed or not).
// A tab failed for its own reason (missing file, crashed page, version mismatch, load error) is left out, as before.
public sealed class SessionEngineFailureTests
{
    [Trait("Req", "F20")]
    [Fact] // U-F20-12
    public void U_F20_12_a_tab_failed_with_the_engine_reopens_and_a_tab_failed_for_its_own_reason_does_not()
    {
        Assert.True(Session.Reopens(failed: false, failureReason: null));
        Assert.True(Session.Reopens(failed: true, failureReason: Session.EngineFailure));
        Assert.Equal("engine", Session.EngineFailure);
        Assert.False(Session.Reopens(failed: true, failureReason: "crashed"));
        Assert.False(Session.Reopens(failed: true, failureReason: "version"));
        Assert.False(Session.Reopens(failed: true, failureReason: "invalid"));
        Assert.False(Session.Reopens(failed: true, failureReason: null));

        var session = Session.Capture(
        [
            (@"C:\docs\a.pdf", Session.Reopens(failed: true, failureReason: Session.EngineFailure)),
            (@"C:\docs\b.pdf", Session.Reopens(failed: true, failureReason: "crashed")),
            (@"C:\docs\c.pdf", Session.Reopens(failed: false, failureReason: null)),
        ], activeTab: 0);
        Assert.Equal([@"C:\docs\a.pdf", @"C:\docs\c.pdf"], session.Files);
    }
}
