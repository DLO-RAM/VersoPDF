namespace VersoPdf.App;

// F5, F20: the window between its yes to Windows' shutdown query (WM_QUERYENDSESSION) and WM_ENDSESSION. Agreed, it still
// saves what the user asks for, but changes nothing the next startup depends on and shows no box: the session written at the
// query stays, and an engine recovery is held back. A cancelled shutdown (WM_ENDSESSION(FALSE)) runs it then. A query may also
// be a probe with no WM_ENDSESSION after it (installers, Restart Manager): an agreement that lasts Limit without one lapses,
// and the window ends it as a cancelled shutdown. UI thread only.
internal sealed class ShutdownAgreement(TimeProvider clock)
{
    // Longer than Windows takes from its last query to WM_ENDSESSION when the user does not keep its "apps are preventing
    // shutdown" screen open; short enough that a probe leaves the window without session writes or recovery only briefly.
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

    bool _recoveryHeld;
    bool _ending;
    long _since;

    public ShutdownAgreement() : this(TimeProvider.System) { }

    public bool Agreed { get; private set; }

    // An engine recovery was held back and has not run yet.
    public bool RecoveryHeld => _recoveryHeld;

    // A new query, or a close for another reason, while agreed: the earlier query was never followed by WM_ENDSESSION. The
    // agreement drops, so the window writes the session it has now, then agrees again (Accept) or closes; a recovery held
    // back stays held.
    public void QueryAgain() => Agreed = false;

    // Agreed for Limit or more without WM_ENDSESSION; the window then ends the agreement with EndSession(ending: false).
    public bool Lapsed => Agreed && !_ending && clock.GetElapsedTime(_since) >= Limit;

    // The window answered yes to the query. A query refused (pending operation, unsaved change) does not come here. Limit
    // counts from the last query.
    public void Accept()
    {
        Agreed = true;
        _since = clock.GetTimestamp();
    }

    // Whether an engine recovery may start now; while agreed, it is held back for a cancel.
    public bool MayRecover()
    {
        if (!Agreed) return true;
        _recoveryHeld = true;
        return false;
    }

    // WM_ENDSESSION. Ending: the window is about to close and nothing restarts (the agreement no longer lapses). Cancelled:
    // back to normal; true when a recovery was held back meanwhile and must run now.
    public bool EndSession(bool ending)
    {
        if (ending)
        {
            _ending = true;
            return false;
        }
        Agreed = false;
        var recover = _recoveryHeld;
        _recoveryHeld = false;
        return recover;
    }
}
