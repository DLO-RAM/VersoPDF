namespace VersoPdf.App;

// What the window's close confirmation needs from the window (F5). Tabs: those of the window now, read again after every await.
internal interface ICloseWindow<T> where T : class
{
    IReadOnlyList<T> Tabs { get; }
    int OperationsRequested(T tab);
    Task WaitForOperationsAsync(IReadOnlyList<T> tabs);
    Task<bool> CheckModifiedAsync(T tab);
    bool Dirty(T tab);
    SaveChoice AskSaveChanges(T tab);
    // Registered as an operation of the tab from its request (one more OperationsRequested), like every save.
    Task<bool> SaveAsync(T tab);
}

// F5: the window's close confirmation. The window stays usable while it saves, so each round waits for the operations of the
// tabs, checks them and asks about each modified one; an operation requested meanwhile on any tab (export, Save As, insertion),
// one answered "Don't save" included, starts another round, so the close never drops it. A tab with such a request is asked
// about only once its operation is done (next round), and a tab answered before a new request of its own is asked again.
// The confirmation's own saves are not new requests: the rounds end once the user stops asking for operations. A round
// counts the requests before its wait and compares at its end, so no request made between the two, wait included, is missed.
// Each wait is bounded by the window (one minute); only a new request of the user starts another round.
internal static class CloseConfirmation
{
    // True: the window may close. False: Cancel, or a confirmation save that failed.
    public static async Task<bool> ConfirmAsync<T>(ICloseWindow<T> window) where T : class
    {
        ArgumentNullException.ThrowIfNull(window);
        // The tabs answered, with their request count when answered.
        var answered = new Dictionary<T, int>();
        while (true)
        {
            // Counted before the wait: a request made during it, on any tab (one idle when the wait started included), is not
            // waited for by this wait, but leaves its tab changed, so it is waited for, checked and asked about next round.
            var waited = window.Tabs;
            var requested = waited.ToDictionary(t => t, window.OperationsRequested);
            await window.WaitForOperationsAsync(waited).ConfigureAwait(true);
            var checks = window.Tabs.ToArray();
            foreach (var tab in answered.Keys.ToList())
            {
                if (!requested.TryGetValue(tab, out var now) || now != answered[tab]) answered.Remove(tab);
            }
            var modified = await Task.WhenAll(checks.Select(window.CheckModifiedAsync)).ConfigureAwait(true);
            var unanswered = checks.Where((t, i) => modified[i]).ToHashSet(); // modified, or the page did not answer
            bool Unchanged(T t) => window.OperationsRequested(t) == requested.GetValueOrDefault(t);
            // Re-read after every await: tabs may have been closed, opened or saved meanwhile.
            while (window.Tabs.FirstOrDefault(t => (window.Dirty(t) || unanswered.Contains(t)) && !answered.ContainsKey(t) && Unchanged(t)) is { } tab)
            {
                var choice = window.AskSaveChanges(tab);
                if (choice == SaveChoice.Cancel) return false;
                if (choice == SaveChoice.Save)
                {
                    requested[tab] = requested.GetValueOrDefault(tab) + 1; // the confirmation's own save is not a new request
                    if (!await window.SaveAsync(tab).ConfigureAwait(true)) return false;
                }
                answered[tab] = requested.GetValueOrDefault(tab);
            }
            if (window.Tabs.All(Unchanged)) return true;
        }
    }
}
