using VersoPdf.App;
using Xunit;

namespace VersoPdf.Tests;

// U-F5-10, U-F5-11: the window's close confirmation (F5) waits for the operations of the tabs busy when it starts to wait, and
// an operation requested meanwhile on a tab that was idle (export, Save As, flatten) is finished before the close is agreed,
// in the first round and in the following ones.
public sealed class CloseConfirmationIdleTabTests
{
    sealed class Tab(string name)
    {
        public string Name { get; } = name;
        public int Requested { get; set; }
        public bool Dirty { get; set; }
        public List<Task> Operations { get; } = [];

        public bool Busy => Operations.Any(t => !t.IsCompleted);

        public override string ToString() => Name;
    }

    // The window as the real one answers the wait: only the tabs busy when the wait starts are waited for.
    sealed class Window : ICloseWindow<Tab>
    {
        public List<Tab> Open { get; } = [];
        public Queue<SaveChoice> Answers { get; } = new();
        public int Waits { get; private set; }
        // Run when a wait that has something to wait for starts, with its number: what the user does meanwhile.
        public Action<int>? DuringWait { get; set; }
        // Run when the confirmation's save of a tab starts.
        public Action<Tab>? DuringSave { get; set; }

        public IReadOnlyList<Tab> Tabs => [.. Open];

        public int OperationsRequested(Tab tab) => tab.Requested;

        public async Task WaitForOperationsAsync(IReadOnlyList<Tab> tabs)
        {
            var busy = tabs.Where(t => t.Busy).SelectMany(t => t.Operations).ToArray();
            if (busy.Length == 0) return;
            Waits++;
            DuringWait?.Invoke(Waits);
            await Task.WhenAll(busy);
        }

        public Task<bool> CheckModifiedAsync(Tab tab) => Task.FromResult(tab.Dirty);

        public bool Dirty(Tab tab) => tab.Dirty;

        public SaveChoice AskSaveChanges(Tab tab) => Answers.Count > 0 ? Answers.Dequeue() : SaveChoice.Cancel;

        public async Task<bool> SaveAsync(Tab tab)
        {
            tab.Requested++;
            DuringSave?.Invoke(tab);
            await Task.Delay(30);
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

    // An operation the user requests on a tab: registered at once, done after a while.
    static Func<bool> Request(Tab tab, int ms)
    {
        var done = false;
        tab.Requested++;
        tab.Operations.Add(Run());
        return () => done;

        async Task Run()
        {
            await Task.Delay(ms);
            done = true;
        }
    }

    static Task<bool> ConfirmAsync(Window window) =>
        CloseConfirmation.ConfirmAsync(window).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

    [Trait("Req", "F5")]
    [Fact] // U-F5-10
    public async Task U_F5_10_an_operation_requested_on_an_idle_tab_while_the_confirmation_waits_for_another_tab_is_finished_before_the_close()
    {
        var window = new Window();
        var a = window.Add("a");
        var b = window.Add("b");
        Request(a, ms: 150);
        Func<bool>? exported = null;
        window.DuringWait = _ => exported ??= Request(b, ms: 500);

        var close = await ConfirmAsync(window);

        Assert.True(close);
        Assert.NotNull(exported);
        Assert.True(exported(), "the close was agreed while the operation requested on the idle tab during the wait was still running");
    }

    [Trait("Req", "F5")]
    [Fact] // U-F5-11
    public async Task U_F5_11_an_operation_requested_on_an_idle_tab_while_a_later_round_waits_for_another_tab_is_finished_before_the_close()
    {
        var window = new Window();
        var a = window.Add("a", dirty: true);
        var b = window.Add("b");
        window.Answers.Enqueue(SaveChoice.Save);
        Func<bool>? exported = null;
        // Round 1 saves a; an export requested on a meanwhile makes a second round, which waits for a only.
        window.DuringSave = t =>
        {
            if (t == a) Request(a, ms: 150);
        };
        window.DuringWait = n =>
        {
            if (n == 1) exported ??= Request(b, ms: 500);
        };

        var close = await ConfirmAsync(window);

        Assert.True(close);
        Assert.True(window.Waits >= 1, "the second round never waited");
        Assert.NotNull(exported);
        Assert.True(exported(), "the close was agreed while the operation requested on the idle tab during the wait was still running");
    }
}
