using System.Diagnostics;
using System.Text.Json;
using Microsoft.Playwright;
using Xunit;

namespace VersoPdf.E2E;

// Single instance + tabs. Requirements F1, F2 (same file twice, last tab closed).
// State contract used here: tabs[] in tab-strip order, activeTab (-1 when none), windowCount, prompts[{kind,text}].
public class TabsTests
{
    static string[] Paths(JsonElement state) => state.GetProperty("tabs").EnumerateArray().Select(t => t.GetProperty("path").GetString()!).ToArray();
    static int Active(JsonElement state) => state.GetProperty("activeTab").GetInt32();

    static int Alive(AppHost app) => app.Processes.Count(p =>
    {
        try
        {
            return !p.HasExited;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    });

    static async Task ClientExitsCleanly(Process client, int seconds = 10)
    {
        Assert.True(client.WaitForExit(seconds * 1000), "second launch did not exit in time");
        Assert.Equal(0, client.ExitCode);
        await Task.CompletedTask;
    }

    [Trait("Req", "F1")]
    [Fact(Timeout = 120_000)] // E-F1-02
    public async Task E_F1_02_second_launch_opens_a_new_tab_in_the_same_window_and_exits_zero()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf");
        var b = files.Pdf("b.pdf");
        await using var app = await AppHost.LaunchAsync([a]);
        await app.WaitForTabAsync("Ready");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var client = app.StartClient(b);
        await ClientExitsCleanly(client, 5);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
        var state = await app.WaitForTabAsync("Ready", 2);
        Assert.Equal(2, state.GetProperty("tabs").GetArrayLength());
        Assert.Equal(new[] { a, b }, Paths(state), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(1, state.GetProperty("windowCount").GetInt32());
        Assert.Equal(1, Active(state)); // the new tab is shown
        Assert.Equal(1, Alive(app));    // one VersoPDF process only
    }

    [Trait("Req", "F1")]
    [Fact(Timeout = 120_000)] // E-F1-03: Explorer multi-select = near-simultaneous launches; no lost file, one window
    public async Task E_F1_03_five_simultaneous_launches_give_one_window_and_five_tabs()
    {
        using var files = new TempFiles();
        var all = Enumerable.Range(0, 5).Select(i => files.Pdf($"burst{i}.pdf")).ToArray();
        await using var app = await AppHost.LaunchRaceAsync(all);
        var state = await app.WaitForTabAsync("Ready", 5);
        Assert.Equal(5, state.GetProperty("tabs").GetArrayLength());
        Assert.Equal(all.Order(StringComparer.OrdinalIgnoreCase), Paths(state).Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(1, state.GetProperty("windowCount").GetInt32());
        Assert.Equal(5, state.GetProperty("tabs").EnumerateArray().Select(t => t.GetProperty("origin").GetString()).Distinct().Count()); // distinct origins
        Assert.Equal(1, Alive(app));
        Assert.All(app.Processes.Where(p => p.Id != app.Process.Id), p => Assert.Equal(0, p.ExitCode));
    }

    [Trait("Req", "F1")]
    [Fact(Timeout = 120_000)] // E-F1-04
    public async Task E_F1_04_unicode_and_space_path_by_second_launch_is_opened()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf");
        var odd = files.Pdf("é 東京 dossier\\fichier avec espaces.pdf");
        await using var app = await AppHost.LaunchAsync([a]);
        await app.WaitForTabAsync("Ready");
        await ClientExitsCleanly(app.StartClient(odd));
        var state = await app.WaitForTabAsync("Ready", 2);
        Assert.Contains(odd, Paths(state), StringComparer.OrdinalIgnoreCase);
    }

    [Trait("Req", "F1")]
    [Fact(Timeout = 120_000)] // E-F1-05 (F2): same file again -> existing tab activated, no duplicate; case-insensitive
    public async Task E_F1_05_same_file_again_activates_the_existing_tab()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf");
        var b = files.Pdf("b.pdf");
        await using var app = await AppHost.LaunchAsync([a]);
        await app.WaitForTabAsync("Ready");
        await ClientExitsCleanly(app.StartClient(b));
        await app.WaitForTabAsync("Ready", 2);
        Assert.Equal(1, Active(await app.GetStateAsync()));

        await ClientExitsCleanly(app.StartClient(a));
        var s1 = await app.WaitForStateAsync(s => Active(s) == 0, "tab a activated");
        Assert.Equal(2, s1.GetProperty("tabs").GetArrayLength());

        await ClientExitsCleanly(app.StartClient(b.ToUpperInvariant()));
        var s2 = await app.WaitForStateAsync(s => Active(s) == 1, "tab b activated (path case differs)");
        Assert.Equal(2, s2.GetProperty("tabs").GetArrayLength());
    }

    [Trait("Req", "F1")]
    [Fact(Timeout = 120_000)] // E-F1-06: a launch without files only activates the window
    public async Task E_F1_06_launch_without_files_adds_no_tab()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        await ClientExitsCleanly(app.StartClient());
        await Task.Delay(500, TestContext.Current.CancellationToken);
        var state = await app.GetStateAsync();
        Assert.Equal(1, state.GetProperty("tabs").GetArrayLength());
        Assert.Equal(1, state.GetProperty("windowCount").GetInt32());
        Assert.Equal(1, Alive(app));
    }

    [Trait("Req", "F2")]
    [Fact(Timeout = 120_000)] // E-F2-01 through the host commands that Ctrl+Tab, Ctrl+Shift+Tab, Ctrl+W and Ctrl+O trigger
    public async Task E_F2_01_tab_commands_cycle_close_and_open()
    {
        using var files = new TempFiles();
        var f = new[] { files.Pdf("a.pdf"), files.Pdf("b.pdf"), files.Pdf("c.pdf") };
        await using var app = await AppHost.LaunchAsync([f[0]]);
        await app.WaitForTabAsync("Ready");
        await ClientExitsCleanly(app.StartClient(f[1]));
        await ClientExitsCleanly(app.StartClient(f[2]));
        await app.WaitForTabAsync("Ready", 3);
        await app.WaitForStateAsync(s => Active(s) == 2, "c active");

        async Task Expect(string command, int active)
        {
            await app.CommandAsync(command);
            await app.WaitForStateAsync(s => Active(s) == active, $"{command} -> {active}");
        }
        await Expect("previousTab", 1);
        await Expect("previousTab", 0);
        await Expect("previousTab", 2); // wraps
        await Expect("nextTab", 0);     // wraps
        await Expect("nextTab", 1);

        await app.CommandAsync("closeTab"); // closes the active tab (b), not modified: no prompt
        var s = await app.WaitForStateAsync(x => x.GetProperty("tabs").GetArrayLength() == 2, "b closed");
        Assert.Equal(new[] { f[0], f[2] }, Paths(s), StringComparer.OrdinalIgnoreCase);
        Assert.InRange(Active(s), 0, 1);

        // Ctrl+O: the host dialog (scripted answer) opens the file in a new tab
        var d = files.Pdf("d.pdf");
        await app.AnswerNextPromptAsync(d);
        await app.CommandAsync("open");
        s = await app.WaitForTabAsync("Ready", 3);
        Assert.Equal(d, Paths(s)[^1], ignoreCase: true);
        Assert.Equal(2, Active(s));
        Assert.Contains(s.GetProperty("prompts").EnumerateArray(), p => p.GetProperty("kind").GetString() == "openFile");

        // cancelled dialog: nothing happens
        await app.AnswerNextPromptAsync("Cancel");
        await app.CommandAsync("open");
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.Equal(3, (await app.GetStateAsync()).GetProperty("tabs").GetArrayLength());
    }

    [Trait("Req", "F2")]
    [Fact(Timeout = 120_000)] // E-F2-02 + bridge.js internal no. 9: pdf.js's own file input must never open and must never replace the tab's document
    public async Task E_F2_02_pdfjs_file_input_never_opens()
    {
        using var files = new TempFiles();
        var a = files.Pdf("a.pdf");
        await using var app = await AppHost.LaunchAsync([a]);
        var before = (await app.WaitForTabAsync("Ready")).GetProperty("tabs")[0];
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        var choosers = new List<string>();
        page.FileChooser += (_, c) => choosers.Add(c.Page.Url); // listening also stops the native dialog from appearing
        await page.Keyboard.PressAsync("Control+O");            // renderer-level key, as pdf.js sees it
        await page.EvaluateAsync("document.getElementById('fileInput')?.click()");
        await page.WaitForTimeoutAsync(1500);
        Assert.Empty(choosers);
        var after = (await app.GetStateAsync()).GetProperty("tabs")[0];
        Assert.Equal(before.GetProperty("fingerprint").GetString(), after.GetProperty("fingerprint").GetString());
        Assert.Equal(before.GetProperty("path").GetString(), after.GetProperty("path").GetString());
    }

    [Trait("Req", "F2")]
    [Fact(Timeout = 120_000)] // E-F2-03: closing the last tab leaves an empty window that can be reused
    public async Task E_F2_03_closing_the_last_tab_keeps_the_window_open_and_empty()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        var firstOrigin = (await app.WaitForTabAsync("Ready")).GetProperty("tabs")[0].GetProperty("origin").GetString();
        await app.CommandAsync("closeTab");
        var s = await app.WaitForStateAsync(x => x.GetProperty("tabs").GetArrayLength() == 0, "no tab");
        Assert.Equal(1, s.GetProperty("windowCount").GetInt32());
        Assert.Equal(-1, Active(s));
        Assert.False(app.Process.HasExited);
        // the empty window is reused by the next launch (still one process, one window)
        await ClientExitsCleanly(app.StartClient(files.Pdf("again.pdf")));
        s = await app.WaitForTabAsync("Ready", 1);
        Assert.NotEqual(firstOrigin, s.GetProperty("tabs")[0].GetProperty("origin").GetString()); // origins are random and never reused
        Assert.Equal(1, s.GetProperty("windowCount").GetInt32());
        Assert.Equal(1, Alive(app));
    }

    [Trait("Req", "F2")]
    [Fact(Timeout = 120_000)] // E-F2-05: closing a tab in the background leaves the active document active (before or after it in the strip)
    public async Task E_F2_05_closing_an_inactive_tab_keeps_the_active_document()
    {
        using var files = new TempFiles();
        var f = new[] { files.Pdf("a.pdf"), files.Pdf("b.pdf"), files.Pdf("c.pdf"), files.Pdf("d.pdf") };
        await using var app = await AppHost.LaunchAsync([f[0]]);
        await app.WaitForTabAsync("Ready");
        for (var i = 1; i < f.Length; i++)
        {
            await ClientExitsCleanly(app.StartClient(f[i]));
            await app.WaitForTabAsync("Ready", i + 1);
        }
        await app.WaitForStateAsync(s => Active(s) == 3, "d active");

        await app.CommandAsync("closeTab", new { index = 0 }); // a, before the active tab
        var s = await app.WaitForStateAsync(x => x.GetProperty("tabs").GetArrayLength() == 3, "a closed");
        Assert.Equal(f[3], Paths(s)[Active(s)], ignoreCase: true);

        await app.CommandAsync("activateTab", new { index = 0 });
        await app.WaitForStateAsync(x => Active(x) == 0, "b active");
        await app.CommandAsync("closeTab", new { index = 2 }); // d, after the active tab
        s = await app.WaitForStateAsync(x => x.GetProperty("tabs").GetArrayLength() == 2, "d closed");
        Assert.Equal(f[1], Paths(s)[Active(s)], ignoreCase: true);
    }

    [Trait("Req", "F2")]
    [Fact(Timeout = 120_000, DisableParallelization = true)] // E-F2-01 with real keys: needs the foreground, so only with VERSOPDF_E2E_VISIBLE=1 (otherwise a manual check)
    public async Task E_F2_01_real_keyboard_shortcuts()
    {
        if (!AppHost.Visible) Assert.Skip("set VERSOPDF_E2E_VISIBLE=1: real keys need a foreground window");
        using var files = new TempFiles();
        var f = new[] { files.Pdf("a.pdf"), files.Pdf("b.pdf"), files.Pdf("c.pdf") };
        await using var app = await AppHost.LaunchAsync([f[0]]);
        await app.WaitForTabAsync("Ready");
        app.StartClient(f[1]);
        app.StartClient(f[2]);
        await app.WaitForTabAsync("Ready", 3);
        await app.WaitForStateAsync(s => Active(s) == 2, "c active");
        if (!NativeInput.Focus(app.Process)) Assert.Skip("cannot take the foreground");
        Assert.True(NativeInput.Key(app.Process, 0x09, ctrl: true));              // Ctrl+Tab
        await app.WaitForStateAsync(s => Active(s) == 0, "Ctrl+Tab wraps to first");
        Assert.True(NativeInput.Key(app.Process, 0x09, ctrl: true, shift: true)); // Ctrl+Shift+Tab
        await app.WaitForStateAsync(s => Active(s) == 2, "Ctrl+Shift+Tab back");
        var d = files.Pdf("d.pdf");
        await app.AnswerNextPromptAsync(d);
        Assert.True(NativeInput.Key(app.Process, 0x4F, ctrl: true));              // Ctrl+O
        await app.WaitForTabAsync("Ready", 4);
        Assert.True(NativeInput.Key(app.Process, 0x57, ctrl: true));              // Ctrl+W
        await app.WaitForStateAsync(s => s.GetProperty("tabs").GetArrayLength() == 3, "Ctrl+W closed one");
        var page = await app.GetPageAsync();
        var choosers = 0;
        page.FileChooser += (_, _) => choosers++;
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.Equal(0, choosers);
    }
}
