using System.Drawing;
using System.Windows.Forms;
using VersoPdf.Bridge;
using VersoPdf.Ribbon;
using VersoPdf.Theme;
using VersoPdf.Windowing;
using Xunit;

namespace VersoPdf.Tests;

// F29: the ribbon without a document: its commands, its icons, its layout at every width, its search, and the messages it is fed with.
public class RibbonTests
{
    // Everything can be used; the tool in use has options.
    sealed class Host : IRibbonHost
    {
        public RibbonOptions? Options { get; init; }
        public List<string> Ran { get; } = [];
        public Func<string, RibbonItemState> State { get; init; } = _ => new RibbonItemState(true);

        public RibbonItemState StateOf(string id) => State(id);
        public void Run(string id) => Ran.Add(id);
        public void SetColor(Color color) => Ran.Add("color");
        public void SetSlider(string id, int value) => Ran.Add(id + value);
        public (string Title, string Text) InfoOf(string id) => ("12 ticked pages", "These tools act on");
    }

    static readonly RibbonOptions s_pen = new("draw", "Pen", [Color.Black, Color.Red, Color.Blue, Color.Green, Color.Orange], AnyColor: true, Color.Red,
        [new RibbonSlider("inkThickness", "Thickness", 1, 20, 4), new RibbonSlider("inkOpacity", "Opacity", 5, 100, 100)], null);

    [Trait("Req", "F29")]
    [Fact] // U-F29-01: a command no one can find does not exist
    public void U_F29_01_every_command_is_in_a_tab_the_file_menu_or_the_bottom_bar()
    {
        var inTabs = RibbonCommands.Tabs.SelectMany(t => t.Groups).SelectMany(g => g.Cells).SelectMany(RibbonCommands.IdsOf).ToHashSet();
        string[] elsewhere = [.. RibbonFileMenu.Commands, .. RibbonStatus.Commands, .. RibbonTabs.QuickCommands, "showAll"]; // with the options of the highlight
        Assert.Empty(RibbonCommands.All.Select(c => c.Id).Except(inTabs).Except(elsewhere));
        Assert.Empty(inTabs.Concat(elsewhere).Except(RibbonCommands.All.Select(c => c.Id)));
        Assert.Equal(RibbonCommands.All.Count, RibbonCommands.All.Select(c => c.Id).Distinct().Count());
    }

    [Trait("Req", "F29")]
    [Fact] // U-F29-02: each icon is drawn, whole: nothing reaches the edge of its square
    public void U_F29_02_every_icon_is_drawn_inside_its_square()
    {
        Assert.Empty(RibbonCommands.All.Select(c => c.Icon).Except(RibbonIcons.Names));
        const int side = 96;
        foreach (var name in RibbonIcons.Names)
        {
            using var bitmap = new Bitmap(side, side);
            using (var g = Graphics.FromImage(bitmap)) RibbonIcons.Draw(g, name, new RectangleF(0, 0, side, side), Color.White, Color.Orange, 1.5f);
            var (ink, edge) = (0, 0);
            for (var y = 0; y < side; y++)
                for (var x = 0; x < side; x++)
                {
                    if (bitmap.GetPixel(x, y).A < 40) continue;
                    ink++;
                    if (x == 0 || y == 0 || x == side - 1 || y == side - 1) edge++;
                }
            Assert.True(ink > 150, $"{name}: {ink} pixels");
            Assert.True(edge == 0, $"{name} is cut");
        }
    }

    [Trait("Req", "F29")]
    [Theory] // U-F29-03: in the words people use, those of other programs included; the name itself comes first
    [InlineData("merge", "combine")]
    [InlineData("black out", "redact")]
    [InlineData("BLACK", "redact")]
    [InlineData("ocr", "ocr")]
    [InlineData("stamp", "image")]
    [InlineData("typew", "text")]
    [InlineData("encrypt", "password")]
    [InlineData("split", "extract")]
    [InlineData("bookm", "outline")]
    [InlineData("pri", "print")]
    [InlineData("turn l", "turnLeft")]
    [InlineData("com", "comment")]
    public void U_F29_03_the_search_finds_a_tool_by_what_it_does(string typed, string first) =>
        Assert.Equal(first, RibbonCommands.Find(typed).First().Id);

    [Trait("Req", "F29")]
    [Fact] // U-F29-03
    public void U_F29_03_the_search_knows_only_real_commands_and_words_from_their_start()
    {
        Assert.Empty(RibbonCommands.Find("  "));
        Assert.Empty(RibbonCommands.Find("zzz"));
        Assert.DoesNotContain(RibbonCommands.Find("rot"), c => c.Id == "password"); // "protect" does not start with it
        var ids = RibbonCommands.All.Select(c => c.Id).ToHashSet();
        Assert.All(VersoPdf.Localization.Strings.RibbonSearchWords.Split(';'), e => Assert.Contains(e.Split(':')[1].Trim(), ids));
        Assert.All(RibbonCommands.All, c => Assert.False(string.IsNullOrWhiteSpace(RibbonCommands.PlaceOf(c.Id))));
    }

    [Trait("Req", "F29")]
    [Theory] // U-F29-04: at any width, full or on one line, each command is in view or in the menu at the end, and none covers another
    [InlineData(false)]
    [InlineData(true)]
    public void U_F29_04_every_command_is_within_reach_at_any_width(bool compact)
    {
        var problems = GraphiteRendererTests.Sta(() =>
        {
            var found = new List<string>();
            foreach (var options in new[] { null, s_pen })
            {
                using var window = new Panel { Size = new Size(1600, 200) };
                using var body = new RibbonBody(new Host { Options = options }) { Dock = DockStyle.None, Height = 120, Compact = compact };
                window.Controls.Add(body);
                window.CreateControl();
                foreach (var tab in RibbonCommands.Tabs)
                {
                    body.ShowTab(tab.Id);
                    for (var width = 240; width <= 1600; width += 40)
                    {
                        body.Width = width;
                        body.PerformLayout();
                        var items = body.ItemsNow().ToList();
                        var shown = items.Where(i => i.Shown).Select(i => i.Item).ToList();
                        var commands = tab.Groups.SelectMany(g => g.Cells).SelectMany(RibbonCommands.IdsOf);
                        var where = $"{tab.Id} {(options is null ? "" : "pen ")}{width}";
                        found.AddRange(commands.Where(id => !shown.Any(i => i.Name == id) && !body.InMoreMenu.Contains(id)).Select(id => $"{where}: {id} is nowhere"));
                        if (body.InMoreMenu.Any() && !shown.Any(i => i.Name == "more")) found.Add($"{where}: no menu for the rest");
                        for (var a = 0; a < shown.Count; a++)
                            for (var b = a + 1; b < shown.Count; b++)
                                if (shown[a].Bounds.IntersectsWith(shown[b].Bounds)) found.Add($"{where}: {shown[a].Name} and {shown[b].Name} overlap");
                    }
                }
            }
            return found;
        });
        Assert.Empty(problems);
    }

    [Trait("Req", "F29")]
    [Fact] // U-F29-04: at the width the ribbon calls enough, the full ribbon loses no label
    public void U_F29_04_the_full_ribbon_is_shown_only_where_it_fits()
    {
        var missing = GraphiteRendererTests.Sta(() =>
        {
            using var window = new Panel { Size = new Size(1600, 200) };
            using var body = new RibbonBody(new Host()) { Dock = DockStyle.None, Height = 120 };
            window.Controls.Add(body);
            window.CreateControl();
            body.Width = body.FullWidth();
            var found = new List<string>();
            foreach (var tab in RibbonCommands.Tabs)
            {
                body.ShowTab(tab.Id);
                body.PerformLayout();
                found.AddRange(body.ItemsNow().Select(i => i.Item).OfType<RibbonButton>().Where(b => b.Look is not (RibbonLook.Large or RibbonLook.Small)).Select(b => $"{tab.Id}: {b.Name}"));
            }
            return found;
        });
        Assert.Empty(missing);
    }

    [Trait("Req", "F29")]
    [Trait("Req", "F18")]
    [Theory] // U-F29-05: every part draws itself, in Graphite and in the colours of Windows (high contrast)
    [InlineData(true)]
    [InlineData(false)]
    public void U_F29_05_the_ribbon_draws_in_both_themes(bool graphite)
    {
        var saved = Graphite.Applied;
        Graphite.Applied = graphite;
        try
        {
            var background = GraphiteRendererTests.Sta(() =>
            {
                var host = new Host { Options = s_pen, State = id => new RibbonItemState(id != "save", id is "draw" or "single", id == "insert") };
                using var window = new Form { ClientSize = new Size(1200, 500), ShowInTaskbar = false };
                using var bar = new RibbonBar(host, RibbonSize.Full);
                using var status = new RibbonStatus(host) { Height = 32 };
                using var menu = new RibbonFileMenu(host, [("a.pdf", @"C:\Documents")], _ => { });
                using var colors = new RibbonColorMenu(s_pen, _ => { }, () => { });
                window.Controls.Add(status);
                window.Controls.Add(bar);
                _ = window.Handle;
                bar.CreateControl();
                status.RefreshItems(new RibbonStatusState(3, 12, 110, "Not saved yet"));
                foreach (var tab in RibbonCommands.Tabs)
                {
                    bar.ShowTab(tab.Id);
                    bar.RefreshItems(dirty: true, redact: tab.Id == RibbonCommands.RedactTab);
                    Draw(bar);
                }
                foreach (var part in new Control[] { status, menu, colors })
                {
                    _ = part.Handle;
                    part.PerformLayout();
                    Draw(part);
                }
                using var bitmap = new Bitmap(bar.Width, bar.Height);
                bar.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bar.Size));
                return bitmap.GetPixel(2, bar.Height - 3);
            });
            GraphiteRendererTests.AssertNear(graphite ? Graphite.Bar : SystemColors.Control, background, "beside the groups", 2);
        }
        finally
        {
            Graphite.Applied = saved;
        }
    }

    static void Draw(Control control)
    {
        using var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, control.Size));
    }

    [Trait("Req", "F29")]
    [Fact] // U-F29-06: text 4.5:1, icons and what is on 3:1 (WCAG AA)
    public void U_F29_06_the_texts_of_the_ribbon_can_be_read()
    {
        foreach (var (name, text, back, least) in new[]
        {
            ("label", Graphite.BarText, Graphite.PdfBar, 4.5), ("group name", Graphite.Muted, Graphite.PdfBar, 4.5), ("group name over options", Graphite.Muted, Graphite.RibbonOptions, 4.5),
            ("tool that is on", Graphite.Accent, Graphite.RibbonOn, 4.5), ("hovered", Graphite.TabActiveText, Graphite.Hover, 4.5), ("pressed", Graphite.TabActiveText, Graphite.RibbonPressed, 4.5),
            ("primary", Graphite.AccentText, Graphite.Accent, 4.5), ("edge of what is on", Graphite.Accent, Graphite.Bar, 3.0),
        })
            Assert.True(Ratio(text, back) >= least, $"{name}: {Ratio(text, back):0.00}");
    }

    static double Ratio(Color a, Color b)
    {
        static double Channel(byte v) => v / 255.0 is var s && s <= 0.03928 ? s / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
        static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        var (hi, lo) = (Math.Max(Luminance(a), Luminance(b)), Math.Min(Luminance(a), Luminance(b)));
        return (hi + 0.05) / (lo + 0.05);
    }

    [Trait("Req", "F29")]
    [Fact] // U-F29-17: the tool search shows "Sign" as readable as its other results (a style left from the old bar drew it in the accent's text colour)
    public void U_F29_17_the_sign_result_of_the_search_is_readable()
    {
        var best = InQuietWindow(new Host(), RibbonSize.Full, (_, bar) =>
        {
            bar.BeginSearch();
            Type(bar.Search.Box, "sign");
            var item = bar.Search.Found.Items.OfType<ToolStripMenuItem>().First(i => i.Name == "sign");
            using var picture = new Bitmap(400, 40);
            using (var g = Graphics.FromImage(picture))
            {
                g.Clear(Graphite.MenuSurface);
                var text = new ToolStripItemTextRenderEventArgs(g, item, item.Text, new Rectangle(0, 0, 400, 40), Color.Empty, item.Font, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                new GraphiteRenderer().DrawItemText(text);
            }
            var most = 0.0;
            for (var x = 0; x < picture.Width; x++)
            {
                for (var y = 0; y < picture.Height; y++)
                {
                    most = Math.Max(most, Ratio(picture.GetPixel(x, y), Graphite.MenuSurface));
                }
            }
            return most;
        });
        Assert.True(best >= 4.5, $"{best:0.00}");
    }

    [Trait("Req", "F29")]
    [Fact] // U-F29-07: the slider of the zoom: 100 % in the middle, back to the same zoom, never outside
    public void U_F29_07_the_zoom_slider()
    {
        Assert.Equal((0, 100, 200), (RibbonStatus.ToSlider(25), RibbonStatus.ToSlider(100), RibbonStatus.ToSlider(300)));
        Assert.Equal((25, 100, 300), (RibbonStatus.FromSlider(0), RibbonStatus.FromSlider(100), RibbonStatus.FromSlider(200)));
        for (var zoom = 25; zoom <= 300; zoom += 5) Assert.InRange(RibbonStatus.FromSlider(RibbonStatus.ToSlider(zoom)), zoom - 5, zoom + 5);
        for (var at = 1; at <= 200; at++) Assert.True(RibbonStatus.FromSlider(at) >= RibbonStatus.FromSlider(at - 1));
    }

    sealed class QuietWindow : Form
    {
        protected override bool ShowWithoutActivation => true;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool PostMessageW(nint window, uint message, nint w, nint l);

    [Trait("Req", "F29")]
    [Fact] // U-F29-10: from a tab to its groups, to a command, and back to the document, without the mouse. Off every screen, never activated
    public void U_F29_10_the_ribbon_works_from_the_keyboard()
    {
        var (steps, ran, left) = GraphiteRendererTests.Sta(() =>
        {
            var host = new Host();
            var seen = new List<string>();
            var back = 0;
            using var window = new QuietWindow { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-9000, -9000), Size = new Size(1400, 600) };
            using var bar = new RibbonBar(host, RibbonSize.Full);
            bar.FocusDocument += (_, _) => back++;
            window.Controls.Add(bar);
            window.Show();
            Application.DoEvents();
            var rows = bar.Controls.OfType<RibbonStrip>().ToList();
            string Selected() => string.Join(',', rows.SelectMany(r => r.Items.Cast<ToolStripItem>()).Where(i => i.Selected).Select(i => (i is RibbonTab ? "tab:" : "") + i.Name));
            bar.FocusTab("home");
            foreach (var key in new[] { Keys.Right, Keys.Down, Keys.Right, Keys.Up, Keys.Escape, Keys.Enter, Keys.Enter })
            {
                var row = rows.Find(r => r.Items.Cast<ToolStripItem>().Any(i => i.Selected)) ?? rows[0];
                PostMessageW(row.Handle, 0x0100, (nint)key, 1); // WM_KEYDOWN
                PostMessageW(row.Handle, 0x0101, (nint)key, unchecked((int)0xc0000001)); // WM_KEYUP
                for (var i = 0; i < 4; i++) Application.DoEvents();
                seen.Add($"{key} {bar.Tab} {Selected()}");
            }
            return (seen, host.Ran, back);
        });
        Assert.Equal(["Right comment tab:comment", "Down comment highlight", "Right comment comment", "Up comment tab:comment"], steps[..4]);
        Assert.Equal(1, left); // Esc; then Enter on the tab goes to its first command, which the next one runs
        Assert.Equal("Enter comment highlight", steps[5]);
        Assert.Equal(["highlight"], ran);
    }

    static T InQuietWindow<T>(Host host, RibbonSize size, Func<Form, RibbonBar, T> work) => GraphiteRendererTests.Sta(() =>
    {
        using var window = new QuietWindow { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-9000, -9000), Size = new Size(1400, 600) };
        using var bar = new RibbonBar(host, size);
        bar.Search.Found.Opacity = 0; // a list opens on a screen
        window.Controls.Add(bar);
        window.Show();
        Application.DoEvents();
        return work(window, bar);
    });

    static void Pump()
    {
        for (var i = 0; i < 5; i++) Application.DoEvents();
    }

    static void Type(Control box, string text)
    {
        foreach (var c in text)
        {
            PostMessageW(box.Handle, 0x0102, c, 1); // WM_CHAR
            Pump();
        }
    }

    static void Press(Control box, Keys key)
    {
        PostMessageW(box.Handle, 0x0100, (nint)key, 1);
        Pump();
    }

    [Trait("Req", "F29")]
    [Fact] // U-F29-11: each letter reaches the box while the list is open under it; down, then Enter runs the second tool found; the box is left empty
    public void U_F29_11_typing_finds_a_tool_and_enter_runs_it()
    {
        var host = new Host();
        var seen = InQuietWindow(host, RibbonSize.Full, (_, bar) =>
        {
            var search = bar.Search;
            var left = 0;
            search.Finished += (_, _) => left++;
            bar.BeginSearch();
            var steps = new List<string>();
            foreach (var c in "turn")
            {
                Type(search.Box, c.ToString());
                steps.Add($"{search.Box.Text}:{search.Found.Visible}:{search.Found.Items.Count > 0}");
            }
            Press(search.Box, Keys.Down);
            Press(search.Box, Keys.Down);
            steps.Add(string.Join(',', search.Found.Items.OfType<ToolStripMenuItem>().Where(i => i.Selected).Select(i => i.Name)));
            Press(search.Box, Keys.Enter);
            steps.Add($"{search.Box.Text}:{search.Found.Visible}:{left}");
            return steps;
        });
        Assert.Equal(["t:True:True", "tu:True:True", "tur:True:True", "turn:True:True", "turnRight", ":False:1"], seen);
        Assert.Equal(["turnRight"], host.Ran);
    }

    [Trait("Req", "F29")]
    [Fact] // U-F29-11
    public void U_F29_11_escape_and_a_word_no_tool_has_run_nothing()
    {
        var host = new Host();
        var seen = InQuietWindow(host, RibbonSize.Full, (_, bar) =>
        {
            bar.BeginSearch();
            Type(bar.Search.Box, "zzz");
            var none = bar.Search.Found.Items.Cast<ToolStripItem>().Single();
            Press(bar.Search.Box, Keys.Enter);
            Press(bar.Search.Box, Keys.Escape);
            return (none.Enabled, none.Text);
        });
        Assert.False(seen.Enabled);
        Assert.Equal(VersoPdf.Localization.Strings.RibbonFindNothing, seen.Text);
        Assert.Empty(host.Ran);
    }

    [Trait("Req", "F29")]
    [Theory] // U-F29-12: the number typed, kept within the document; anything else leaves the page where it is
    [InlineData("7", 7)]
    [InlineData("99", 12)]
    [InlineData("0", 1)]
    [InlineData("x", null)]
    public void U_F29_12_the_page_box_goes_to_the_page_typed(string typed, int? expected)
    {
        var chosen = GraphiteRendererTests.Sta(() =>
        {
            int? page = null;
            using var window = new QuietWindow { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-9000, -9000), Size = new Size(1000, 300) };
            using var status = new RibbonStatus(new Host());
            status.PageChosen += (_, p) => page = p;
            window.Controls.Add(status);
            window.Show();
            status.RefreshItems(new RibbonStatusState(3, 12, 100, ""));
            status.PageBox.Focus();
            Pump();
            status.PageBox.SelectAll();
            Type(status.PageBox, typed);
            Press(status.PageBox, Keys.Enter);
            return page;
        });
        Assert.Equal(expected, chosen);
    }

    [Trait("Req", "F29")]
    [Fact] // U-F29-13
    public void U_F29_13_a_click_in_the_file_menu_runs_the_command_or_opens_the_file()
    {
        var host = new Host();
        var opened = GraphiteRendererTests.Sta(() =>
        {
            var index = -1;
            using var menu = new RibbonFileMenu(host, [("a.pdf", @"C:\A"), ("b.pdf", @"C:\B")], i => index = i);
            menu.Items["print"]!.PerformClick();
            menu.Items["recent:1"]!.PerformClick();
            menu.Items["clearRecent"]!.PerformClick();
            return index;
        });
        Assert.Equal(["print", "clearRecent"], host.Ran);
        Assert.Equal(1, opened);
    }

    [Trait("Req", "F29")]
    [Fact] // U-F29-13: ten recent files and every command fit in a screen 480 logical pixels high, task bar included
    public void U_F29_13_the_file_menu_fits_in_a_low_screen()
    {
        var (height, room, inside) = GraphiteRendererTests.Sta(() =>
        {
            using var probe = new Panel();
            var most = probe.LogicalToDeviceUnits(432);
            using var menu = new RibbonFileMenu(new Host(), [.. Enumerable.Range(0, 10).Select(i => ($"{i}.pdf", @"C:\A"))], _ => { }, most);
            menu.PerformLayout();
            return (menu.Height, most, menu.Items.Cast<ToolStripItem>().All(i => i.Bounds.Bottom <= menu.Height && i.Bounds.Height > 0));
        });
        Assert.True(height <= room, $"{height} > {room}");
        Assert.True(inside);
    }

    [Trait("Req", "F29")]
    [Fact] // U-F29-14: tabs only: a click shows the groups over the documents, without moving them; a second one, or the document, hides them
    public void U_F29_14_with_tabs_only_the_groups_come_over_the_documents()
    {
        var seen = InQuietWindow(new Host(), RibbonSize.Tabs, (window, bar) =>
        {
            var steps = new List<string>();
            var height = bar.Height;
            string Now() => $"{bar.Tab} {bar.GroupsShown} {bar.Height == height} {bar.ItemsNow().Any(i => i.Shown && i.Item.Name == "redact")}";
            steps.Add(Now());
            var row = bar.Controls.OfType<RibbonTabs>().Single();
            void Click(string id) => row.Items[id]!.PerformClick();
            Click("protect");
            steps.Add(Now());
            Click("protect");
            steps.Add(Now());
            Click("protect");
            bar.EndPeek();
            steps.Add(Now());
            return steps;
        });
        Assert.Equal(["home False True False", "protect True True True", "protect False True True", "protect False True True"], seen);
    }

    const string Good = """{"v":1,"type":"viewState","page":3,"pages":12,"zoom":110,"fit":"page-width","tool":"comment","hand":false,"scroll":0,"spread":2,"side":1,"views":5,"ticked":2,"tickedPage":4,"undo":true,"redo":false,"selected":false,"paste":true}""";

    static BridgeResult Validate(string message, bool loaded = true)
    {
        const string origin = "https://a.invalid";
        const string source = origin + "/pdfjs/web/viewer.html?file=/doc/1";
        var validator = new BridgeValidator(origin);
        Assert.True(validator.Validate($$"""{"v":1,"type":"ready","pdfjsVersion":"{{BridgeValidator.PdfjsVersion}}"}""", source).Accepted);
        if (loaded) Assert.True(validator.Validate("""{"v":1,"type":"loaded","numPages":12,"fingerprint":"00112233445566778899aabbccddeeff"}""", source).Accepted);
        return validator.Validate(message, source);
    }

    [Trait("Req", "F29")]
    [Trait("Req", "S2")]
    [Fact] // U-F29-08: the page's message is a closed schema like the others
    public void U_F29_08_what_the_page_shows_is_validated()
    {
        Assert.Equal(new ViewStateMessage(3, 12, 110, "page-width", "comment", false, 0, 2, 1, 5, 2, 4, true, false, false, true), Validate(Good).Message);
        Assert.False(Validate(Good, loaded: false).Accepted);
    }

    [Trait("Req", "F29")]
    [Trait("Req", "S2")]
    [Theory] // U-F29-08
    [InlineData("\"page\":3", "\"page\":0")]
    [InlineData("\"pages\":12", "\"pages\":100001")]
    [InlineData("\"zoom\":110", "\"zoom\":1001")]
    [InlineData("\"zoom\":110", "\"zoom\":\"110\"")]
    [InlineData("\"fit\":\"page-width\"", "\"fit\":\"wide\"")]
    [InlineData("\"tool\":\"comment\"", "\"tool\":\"<b>\"")]
    [InlineData("\"hand\":false", "\"hand\":0")]
    [InlineData("\"scroll\":0", "\"scroll\":4")]
    [InlineData("\"spread\":2", "\"spread\":3")]
    [InlineData("\"side\":1", "\"side\":5")]
    [InlineData("\"views\":5", "\"views\":8")]
    [InlineData("\"ticked\":2", "\"ticked\":-1")]
    [InlineData("\"paste\":true", "\"paste\":true,\"text\":\"x\"")]
    [InlineData("\"redo\":false,", "")]
    public void U_F29_08_a_message_out_of_its_schema_is_refused(string part, string with) => Assert.False(Validate(Good.Replace(part, with, StringComparison.Ordinal)).Accepted);

    [Trait("Req", "F29")]
    [Fact] // U-F29-15: the ribbon is the only bar: nothing builds or chooses another one, in the delivered application or in test mode, whatever the settings say
    public void U_F29_15_the_ribbon_is_the_only_bar()
    {
        Assert.DoesNotContain(typeof(VersoPdf.Startup.ITestModeExtension).GetProperties(), p => p.Name == "Ribbon");
        Assert.DoesNotContain(typeof(VersoPdf.App.MainForm).GetMethods(), m => m.Name is "ToolbarState" or "WantsRibbon");
        Assert.Null(typeof(VersoPdf.App.MainForm).Assembly.GetType("VersoPdf.Theme.ToolbarIcons"));
        Assert.DoesNotContain(typeof(SettingsStore).GetMethods(), m => m.Name is "LoadRibbon" or "SaveRibbon");
        Assert.DoesNotContain(RibbonCommands.All, c => c.Id == "classic");
        Assert.Empty(RibbonCommands.Find("classic"));
        Assert.Empty(RibbonCommands.Find("old bar"));
    }

    [Trait("Req", "F29")]
    [Fact] // U-F29-16: F5 (F30) and web pages (F31) are found in the File menu and by the search
    public void U_F29_16_reading_again_and_web_pages_are_found()
    {
        Assert.Contains("reload", RibbonFileMenu.Commands);
        Assert.Equal("F5", RibbonCommands.Get("reload").Shortcut?.Invoke());
        Assert.Equal("reload", RibbonCommands.Find("refresh")[0].Id);
        Assert.Contains(RibbonCommands.Find("html"), c => c.Id == "open");
        Assert.Contains(RibbonCommands.Find("web page"), c => c.Id == "open");
    }

    [Trait("Req", "F29")]
    [Fact] // U-F29-09: the size chosen, and what a damaged file gives
    public void U_F29_09_the_size_is_kept()
    {
        var path = Path.Combine(Path.GetTempPath(), "versopdf-ribbon-" + Guid.NewGuid().ToString("N"), "settings.json");
        try
        {
            // The store of the application: it writes again when a scanner has the file open for a moment.
            var settings = new SettingsStore(path, background: true);
            Assert.Equal(RibbonSize.Auto, settings.LoadRibbonSize());
            settings.SaveRibbonSize(RibbonSize.Tabs);
            Assert.True(settings.Flush(TimeSpan.FromSeconds(10)));
            settings = new SettingsStore(path);
            Assert.Equal(RibbonSize.Tabs, settings.LoadRibbonSize());
            File.WriteAllText(path, """{"ribbonSize":"7"}""");
            settings = new SettingsStore(path);
            Assert.Equal(RibbonSize.Auto, settings.LoadRibbonSize());
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }
}
