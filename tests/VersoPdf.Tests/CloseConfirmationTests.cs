using VersoPdf.App;
using Xunit;

namespace VersoPdf.Tests;

// U-F5-05..U-F5-09: the window's close confirmation (F5). The window stays usable while the confirmation saves: an operation
// requested meanwhile on any tab (an export, a Save As), one already answered "Don't save" included, is carried out before the
// close is agreed; the confirmation's own saves are not new requests; it ends; it never touches a tab that left the window.
public sealed class CloseConfirmationTests
{
    sealed class Tab(string name)
    {
        public string Name { get; } = name;
        public int Requested { get; set; }
        public bool Dirty { get; set; }
        public bool Removed { get; set; }
        public List<Task> Operations { get; } = [];
        public bool SaveFails { get; set; }

        public override string ToString() => Name;
    }

    // The window as the confirmation sees it. Every call on a tab that left the window is recorded as a violation.
    sealed class Window : ICloseWindow<Tab>
    {
        public List<Tab> Open { get; } = [];
        public Queue<SaveChoice> Answers { get; } = new();
        public List<string> Asked { get; } = [];
        public List<string> Violations { get; } = [];
        public int Waits { get; private set; }
        // Run while the confirmation's save of the given tab is in flight: what the user does meanwhile.
        public Action<Tab>? DuringSave { get; set; }

        void Touch(Tab tab, string what)
        {
            if (tab.Removed) Violations.Add($"{what} on removed tab {tab}");
        }

        public IReadOnlyList<Tab> Tabs => [.. Open];

        public int OperationsRequested(Tab tab)
        {
            Touch(tab, "OperationsRequested");
            return tab.Requested;
        }

        public async Task WaitForOperationsAsync(IReadOnlyList<Tab> tabs)
        {
            Waits++;
            foreach (var t in tabs) Touch(t, "WaitForOperationsAsync");
            await Task.WhenAll(tabs.SelectMany(t => t.Operations));
        }

        public Task<bool> CheckModifiedAsync(Tab tab)
        {
            Touch(tab, "CheckModifiedAsync");
            return Task.FromResult(tab.Dirty);
        }

        public bool Dirty(Tab tab)
        {
            Touch(tab, "Dirty");
            return tab.Dirty;
        }

        public SaveChoice AskSaveChanges(Tab tab)
        {
            Touch(tab, "AskSaveChanges");
            Asked.Add(tab.Name);
            return Answers.Count > 0 ? Answers.Dequeue() : SaveChoice.Cancel;
        }

        // Like the real save: registered as an operation of the tab from its request.
        public async Task<bool> SaveAsync(Tab tab)
        {
            Touch(tab, "SaveAsync");
            tab.Requested++;
            DuringSave?.Invoke(tab);
            await Task.Delay(30);
            if (tab.SaveFails) return false;
            tab.Dirty = false;
            return true;
        }

        public Tab Add(string name, bool dirty = false)
        {
            var tab = new Tab(name) { Dirty = dirty };
            Open.Add(tab);
            return tab;
        }
    }

    // An operation the user requests on a tab (export, Save As): registered at once, done after a while.
    static Func<bool> Request(Tab tab, int ms, bool makesClean = false)
    {
        var done = false;
        tab.Requested++;
        tab.Operations.Add(Run());
        return () => done;

        async Task Run()
        {
            await Task.Delay(ms);
            if (makesClean) tab.Dirty = false;
            done = true;
        }
    }

    static Task<bool> ConfirmAsync(Window window) =>
        CloseConfirmation.ConfirmAsync(window).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

    [Trait("Req", "F5")]
    [Fact] // U-F5-05: an export requested on another tab while the confirmation's save runs is finished before the close is agreed
    public async Task U_F5_05_an_operation_requested_on_another_tab_during_the_confirmation_save_is_finished_before_the_close()
    {
        var window = new Window();
        var a = window.Add("a", dirty: true);
        var b = window.Add("b");
        Func<bool>? exported = null;
        window.DuringSave = t =>
        {
            if (t == a) exported ??= Request(b, ms: 300);
        };
        window.Answers.Enqueue(SaveChoice.Save);

        var close = await ConfirmAsync(window);

        Assert.True(close);
        Assert.NotNull(exported);
        Assert.True(exported(), "the close was agreed while the export requested during the confirmation was still running");
        Assert.Equal(["a"], window.Asked);
        Assert.Empty(window.Violations);
    }

    [Trait("Req", "F5")]
    [Fact] // U-F5-06: an export requested on a tab answered "Don't save" is finished before the close, and the tab is asked again if still modified
    public async Task U_F5_06_an_operation_requested_on_a_tab_answered_dont_save_is_finished_and_the_tab_asked_again()
    {
        var window = new Window();
        var a = window.Add("a", dirty: true);
        var b = window.Add("b", dirty: true);
        Func<bool>? exported = null;
        // The user answers "Don't save" for a, then asks for an export of a while b's confirmation save runs.
        window.DuringSave = t =>
        {
            if (t == b) exported ??= Request(a, ms: 300);
        };
        window.Answers.Enqueue(SaveChoice.DontSave);
        window.Answers.Enqueue(SaveChoice.Save);
        window.Answers.Enqueue(SaveChoice.DontSave);

        var close = await ConfirmAsync(window);

        Assert.True(close);
        Assert.NotNull(exported);
        Assert.True(exported(), "the close was agreed while the export of a tab answered \"Don't save\" was still running");
        Assert.Equal(["a", "b", "a"], window.Asked); // the export does not save a: still modified, it is asked again
        Assert.Empty(window.Violations);
    }

    [Trait("Req", "F5")]
    [Fact] // U-F5-06: a tab with a Save As requested during the confirmation is asked about only once it is done: saved, it is not asked
    public async Task U_F5_06_a_save_as_requested_during_the_confirmation_is_finished_and_the_saved_tab_not_asked()
    {
        var window = new Window();
        var a = window.Add("a", dirty: true);
        var b = window.Add("b", dirty: true);
        Func<bool>? savedAs = null;
        window.DuringSave = t =>
        {
            if (t == a) savedAs ??= Request(b, ms: 300, makesClean: true);
        };
        window.Answers.Enqueue(SaveChoice.Save);     // a
        window.Answers.Enqueue(SaveChoice.DontSave); // would drop b's Save As if b were asked while it runs

        var close = await ConfirmAsync(window);

        Assert.True(close);
        Assert.NotNull(savedAs);
        Assert.True(savedAs(), "the close was agreed while the Save As requested during the confirmation was still running");
        Assert.Equal(["a"], window.Asked);
        Assert.Empty(window.Violations);
    }

    [Trait("Req", "F5")]
    [Fact] // U-F5-07: the confirmation's own saves are not new requests: one round, each modified tab asked once
    public async Task U_F5_07_the_confirmation_own_saves_do_not_start_another_round()
    {
        var window = new Window();
        window.Add("a", dirty: true);
        window.Add("b", dirty: true);
        window.Add("c");
        window.Answers.Enqueue(SaveChoice.Save);
        window.Answers.Enqueue(SaveChoice.Save);

        var close = await ConfirmAsync(window);

        Assert.True(close);
        Assert.Equal(["a", "b"], window.Asked);
        Assert.Equal(1, window.Waits);
        Assert.Empty(window.Violations);
    }

    [Trait("Req", "F5")]
    [Fact] // U-F5-07: rounds repeat only while the user requests operations: one request, one more round, then the close
    public async Task U_F5_07_rounds_repeat_only_as_long_as_new_operations_are_requested()
    {
        var window = new Window();
        var a = window.Add("a", dirty: true);
        var b = window.Add("b");
        var requests = 0;
        window.DuringSave = t =>
        {
            if (t == a && requests++ == 0) Request(b, ms: 50);
        };
        window.Answers.Enqueue(SaveChoice.Save);

        var close = await ConfirmAsync(window);

        Assert.True(close);
        Assert.Equal(2, window.Waits);
        Assert.Equal(["a"], window.Asked);
    }

    [Trait("Req", "F5")]
    [Fact] // U-F5-08: Cancel, or a confirmation save that fails, keeps the window open and asks nothing more
    public async Task U_F5_08_cancel_or_a_failed_save_keeps_the_window_open()
    {
        var cancelled = new Window();
        cancelled.Add("a", dirty: true);
        cancelled.Add("b", dirty: true);
        cancelled.Answers.Enqueue(SaveChoice.Cancel);
        Assert.False(await ConfirmAsync(cancelled));
        Assert.Equal(["a"], cancelled.Asked);

        var failed = new Window();
        var a = failed.Add("a", dirty: true);
        failed.Add("b", dirty: true);
        a.SaveFails = true;
        failed.Answers.Enqueue(SaveChoice.Save);
        Assert.False(await ConfirmAsync(failed));
        Assert.Equal(["a"], failed.Asked);
    }

    [Trait("Req", "F5")]
    [Fact] // U-F5-09: a tab that leaves the window during the confirmation is never touched again, even with an operation requested
    public async Task U_F5_09_a_tab_removed_during_the_confirmation_is_never_touched_again()
    {
        var window = new Window();
        var a = window.Add("a", dirty: true);
        var b = window.Add("b", dirty: true);
        var c = window.Add("c");
        window.DuringSave = t =>
        {
            if (t != a || !window.Open.Contains(b)) return;
            Request(b, ms: 50);   // requested, then the tab is closed (its operation stops on its own)
            window.Open.Remove(b);
            b.Removed = true;
            Request(c, ms: 50);   // a new request elsewhere: one more round, without b
        };
        window.Answers.Enqueue(SaveChoice.Save);

        var close = await ConfirmAsync(window);

        Assert.True(close);
        Assert.Equal(["a"], window.Asked);
        Assert.Equal(2, window.Waits);
        Assert.Empty(window.Violations);
    }

    [Trait("Req", "F5")]
    [Fact] // U-F5-09: a tab opened during the confirmation is asked about when modified, and its operations are waited for
    public async Task U_F5_09_a_tab_opened_during_the_confirmation_is_asked_about_and_waited_for()
    {
        var window = new Window();
        var a = window.Add("a", dirty: true);
        Func<bool>? inserted = null;
        window.DuringSave = t =>
        {
            if (t != a || inserted is not null) return;
            var d = window.Add("d");
            inserted = Request(d, ms: 300);
            d.Dirty = true;
        };
        window.Answers.Enqueue(SaveChoice.Save);
        window.Answers.Enqueue(SaveChoice.DontSave);

        var close = await ConfirmAsync(window);

        Assert.True(close);
        Assert.NotNull(inserted);
        Assert.True(inserted(), "the close was agreed while an operation of a tab opened during the confirmation was still running");
        Assert.Equal(["a", "d"], window.Asked);
        Assert.Empty(window.Violations);
    }
}
