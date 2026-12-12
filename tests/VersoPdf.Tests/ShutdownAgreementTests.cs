using VersoPdf.App;
using Xunit;

namespace VersoPdf.Tests;

// U-F20-05..U-F20-07: the window between its yes to Windows' shutdown query (WM_QUERYENDSESSION) and WM_ENDSESSION (F20, F5).
// Once agreed, the session written at the query is the one the next startup reopens: an engine recovery (which could show
// a box or change the tabs) is held back; a cancelled shutdown (WM_ENDSESSION(FALSE)) runs it then; an ending one never does.
public sealed class ShutdownAgreementTests
{
    [Trait("Req", "F20")]
    [Fact] // U-F20-05: without an agreed shutdown (none asked, or the query refused by a pending operation) nothing is held back
    public void U_F20_05_without_an_agreed_shutdown_recovery_runs_and_a_cancel_changes_nothing()
    {
        var shutdown = new ShutdownAgreement();

        Assert.False(shutdown.Agreed);
        Assert.True(shutdown.MayRecover());
        Assert.False(shutdown.EndSession(ending: false)); // a refused query is followed by WM_ENDSESSION(FALSE)
        Assert.False(shutdown.Agreed);
        Assert.True(shutdown.MayRecover());
    }

    [Trait("Req", "F20")]
    [Fact] // U-F20-06: once the query is accepted, recovery is held back, and stays so when the session ends
    public void U_F20_06_an_accepted_query_holds_recovery_back_until_the_end_of_the_session()
    {
        var shutdown = new ShutdownAgreement();
        shutdown.Accept();

        Assert.True(shutdown.Agreed);
        Assert.False(shutdown.MayRecover());
        Assert.False(shutdown.MayRecover());
        Assert.False(shutdown.EndSession(ending: true));   // the window closes: nothing restarts
        Assert.True(shutdown.Agreed);
        Assert.False(shutdown.MayRecover());
    }

    [Trait("Req", "F20")]
    [Fact] // U-F20-07: a cancelled shutdown returns to normal and runs a recovery held back meanwhile, once
    public void U_F20_07_a_cancelled_shutdown_runs_the_recovery_held_back_once()
    {
        var shutdown = new ShutdownAgreement();
        shutdown.Accept();
        Assert.False(shutdown.MayRecover());              // the engine stopped meanwhile

        Assert.True(shutdown.EndSession(ending: false));
        Assert.False(shutdown.Agreed);
        Assert.True(shutdown.MayRecover());
        Assert.False(shutdown.EndSession(ending: false));  // already run: not again

        var quiet = new ShutdownAgreement();
        quiet.Accept();
        Assert.False(quiet.EndSession(ending: false));     // nothing held back: nothing to run
        Assert.False(quiet.Agreed);
    }
}
