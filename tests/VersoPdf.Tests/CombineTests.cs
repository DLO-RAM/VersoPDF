using System.Windows.Forms;
using VersoPdf.App;
using VersoPdf.Bridge;
using VersoPdf.Documents;
using VersoPdf.Localization;
using Xunit;

namespace VersoPdf.Tests;

// F25: the list of files, its dialog, the message and the qpdf arguments.
public class CombineTests
{
    [Trait("Req", "F25")]
    [Fact] // U-F25-01: files chosen together come by name, "2" before "10"; what is already there keeps its place
    public void U_F25_01_files_added_together_are_sorted_and_go_after_the_others()
    {
        var list = new CombineList();
        list.Add([@"C:\z\first.pdf"]);
        Assert.False(list.CanCombine);
        list.Add([@"C:\a\part 10.pdf", @"C:\b\Part 2.pdf", @"C:\c\annex.pdf"]);
        Assert.Equal([@"C:\z\first.pdf", @"C:\c\annex.pdf", @"C:\b\Part 2.pdf", @"C:\a\part 10.pdf"], list.Items);
        Assert.True(list.CanCombine);
        list.Add([@"C:\z\first.pdf"]); // twice on purpose
        Assert.Equal(5, list.Items.Count);
        list.Add([.. Enumerable.Range(0, 200).Select(i => $@"C:\{i}.pdf")]);
        Assert.Equal(CombineList.MaxFiles, list.Items.Count);
    }

    [Trait("Req", "F25")]
    [Fact] // U-F25-02
    public void U_F25_02_moving_and_removing_stay_within_the_list()
    {
        var list = new CombineList();
        foreach (var p in new[] { "a", "b", "c" }) list.Add([p]);
        Assert.Equal(1, list.Move(0, 1));
        Assert.Equal(["b", "a", "c"], list.Items);
        Assert.Equal(0, list.Move(0, -1));
        Assert.Equal(2, list.Move(2, 1));
        Assert.Equal(-1, list.Move(-1, 1));
        list.Remove(-1);
        list.Remove(3);
        list.Remove(1);
        Assert.Equal(["b", "c"], list.Items);
    }

    [Trait("Req", "F25")]
    [Fact] // U-F25-03: names of the private folder only
    public void U_F25_03_the_arguments_take_whole_files_after_the_first()
    {
        Assert.Equal(["in.pdf", "--pages", ".", "1-z", "file1.pdf", "1-z", "file2.pdf", "1-z", "--", "out.pdf"], PageOrder.CombineArgs(3));
        Assert.Equal("in.pdf", PageOrder.CombineFile(0));
        Assert.ThrowsAny<ArgumentException>(() => PageOrder.CombineArgs(1));
    }

    [Trait("Req", "S1")]
    [Trait("Req", "F25")]
    [Fact] // U-F25-04: the page asks, it names nothing
    public void U_F25_04_combineRequest_carries_nothing_and_comes_after_loaded()
    {
        const string source = "https://versopdf-1.invalid/pdfjs/web/viewer.html?file=/doc/1";
        var v = new BridgeValidator("https://versopdf-1.invalid");
        Assert.True(v.Validate($"{{\"v\":1,\"type\":\"ready\",\"pdfjsVersion\":\"{BridgeValidator.PdfjsVersion}\"}}", source).Accepted);
        Assert.False(v.Validate("{\"v\":1,\"type\":\"combineRequest\"}", source).Accepted);
        Assert.True(v.Validate("{\"v\":1,\"type\":\"loaded\",\"numPages\":3,\"fingerprint\":\"0123456789abcdef0123456789abcdef\"}", source).Accepted);
        Assert.IsType<CombineRequestMessage>(v.Validate("{\"v\":1,\"type\":\"combineRequest\"}", source).Message);
        Assert.False(v.Validate("{\"v\":1,\"type\":\"combineRequest\",\"path\":\"C:\\\\a.pdf\"}", source).Accepted);
    }

    static IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(x => All(x).Prepend(x));

    static void Click(Form form, string text) =>
        typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(All(form).OfType<Button>().Single(b => b.Text == text), [EventArgs.Empty]);

    [Trait("Req", "F25")]
    [Fact] // U-F25-05: the buttons act on the selected file, and Combine needs two files
    public void U_F25_05_the_dialog_adds_moves_and_removes()
    {
        var seen = GraphiteRendererTests.Sta(() =>
        {
            var log = new List<string>();
            using var form = new CombineForm([@"C:\d\b.pdf"], _ => [@"C:\d\c.pdf", @"C:\d\a.pdf"]);
            _ = form.Handle;
            bool On(string text) => All(form).OfType<Button>().Single(b => b.Text == text).Enabled;
            void Note(string step) => log.Add($"{step}: {string.Join(",", form.Files.Select(Path.GetFileNameWithoutExtension))} combine={On(Strings.ButtonCombine)} up={On(Strings.ButtonMoveUp)} down={On(Strings.ButtonMoveDown)}");
            Note("open");
            Click(form, Strings.ButtonAddFiles);
            Note("add");
            Click(form, Strings.ButtonMoveUp);
            Click(form, Strings.ButtonMoveUp);
            Note("up twice");
            Click(form, Strings.ButtonRemove);
            Click(form, Strings.ButtonRemove);
            Note("removed");
            return log;
        });
        Assert.Equal(["open: b combine=False up=False down=False", "add: b,a,c combine=True up=True down=False", "up twice: c,b,a combine=True up=False down=True", "removed: a combine=False up=False down=False"], seen);
    }

    [Trait("Req", "F25")]
    [Fact] // U-F25-06: an order already chosen comes back as it was (the dialog opens again after a refusal)
    public void U_F25_06_the_dialog_keeps_the_order_it_is_given()
    {
        string[] order = [@"C:\9.pdf", @"C:\1.pdf", @"C:\5.pdf"];
        Assert.Equal(order, GraphiteRendererTests.Sta(() =>
        {
            using var form = new CombineForm(order, _ => []);
            return form.Files.ToArray();
        }));
    }
}
