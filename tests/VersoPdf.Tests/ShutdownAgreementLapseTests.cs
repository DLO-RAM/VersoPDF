using VersoPdf.App;
using Xunit;

namespace VersoPdf.Tests;

// U-F20-08..U-F20-10: a shutdown query is not always followed by WM_ENDSESSION (installers, close-app utilities and Restart
// Manager may send it as a probe). An agreement that lasts ShutdownAgreement.Limit without WM_ENDSESSION lapses, and the
// window then ends it as a cancelled shutdown (F20): the session catches up and a recovery held back runs.
public sealed class ShutdownAgreementLapseTests
{
    sealed class Clock : TimeProvider
    {
        long _ticks = 1_000_000;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }

    [Trait("Req", "F20")]
    [Fact] // U-F20-08
    public void U_F20_08_an_agreement_without_wm_endsession_lapses_after_the_limit_and_then_ends_as_a_cancelled_shutdown()
    {
        var clock = new Clock();
        var shutdown = new ShutdownAgreement(clock);
        Assert.False(shutdown.Lapsed);                         // nothing agreed: nothing to lapse
        shutdown.Accept();
        Assert.False(shutdown.MayRecover());                   // the engine stopped meanwhile: held back

        clock.Advance(ShutdownAgreement.Limit - TimeSpan.FromSeconds(1));
        Assert.True(shutdown.Agreed);
        Assert.False(shutdown.Lapsed);                         // Windows may still be on its way to WM_ENDSESSION
        Assert.False(shutdown.MayRecover());

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(shutdown.Lapsed);
        Assert.True(shutdown.EndSession(ending: false));       // ended as a cancel: the recovery held back runs
        Assert.False(shutdown.Agreed);
        Assert.False(shutdown.Lapsed);
        Assert.True(shutdown.MayRecover());
    }

    [Trait("Req", "F20")]
    [Fact] // U-F20-09
    public void U_F20_09_the_limit_is_long_enough_for_windows_to_end_a_real_shutdown()
    {
        // At least one minute: Windows asks every application before it ends the session, and waits for slow ones.
        Assert.True(ShutdownAgreement.Limit >= TimeSpan.FromMinutes(1), "limit " + ShutdownAgreement.Limit);
        // At most a few minutes: after a probe, the window must not stay without session writes, engine recovery or error boxes.
        Assert.True(ShutdownAgreement.Limit <= TimeSpan.FromMinutes(5), "limit " + ShutdownAgreement.Limit);
    }

    [Trait("Req", "F20")]
    [Fact] // U-F20-10
    public void U_F20_10_an_ending_session_never_lapses_and_a_new_query_restarts_the_limit()
    {
        var clock = new Clock();
        var ending = new ShutdownAgreement(clock);
        ending.Accept();
        Assert.False(ending.EndSession(ending: true));         // WM_ENDSESSION(TRUE): the window closes
        clock.Advance(ShutdownAgreement.Limit * 10);
        Assert.False(ending.Lapsed);                           // nothing restarts while the window closes
        Assert.True(ending.Agreed);
        Assert.False(ending.MayRecover());

        var probed = new ShutdownAgreement(clock);
        probed.Accept();
        clock.Advance(ShutdownAgreement.Limit - TimeSpan.FromSeconds(10));
        probed.Accept();                                       // a new query, agreed again
        clock.Advance(TimeSpan.FromSeconds(20));
        Assert.False(probed.Lapsed);                           // counted from the last query
        clock.Advance(ShutdownAgreement.Limit);
        Assert.True(probed.Lapsed);
    }

    [Trait("Req", "F20")]
    [Fact] // U-F20-11
    public void U_F20_11_a_new_query_while_agreed_lets_the_window_write_its_session_and_keeps_a_recovery_held_back()
    {
        var clock = new Clock();
        var shutdown = new ShutdownAgreement(clock);
        shutdown.QueryAgain();
        Assert.False(shutdown.Agreed);                         // nothing agreed: nothing changes
        Assert.False(shutdown.RecoveryHeld);

        shutdown.Accept();
        Assert.False(shutdown.MayRecover());                   // the engine stopped during the first agreement
        Assert.True(shutdown.RecoveryHeld);
        shutdown.QueryAgain();                                 // a second query: the earlier one never ended
        Assert.False(shutdown.Agreed);                         // the window writes the session it has now
        Assert.True(shutdown.RecoveryHeld);                    // still held: the tabs failed with the engine stay in it
        shutdown.Accept();                                     // then agrees again

        Assert.True(shutdown.Agreed);
        Assert.False(shutdown.MayRecover());
        Assert.True(shutdown.EndSession(ending: false));       // a cancel runs the recovery held back, once
        Assert.False(shutdown.RecoveryHeld);
        Assert.True(shutdown.MayRecover());
    }
}
