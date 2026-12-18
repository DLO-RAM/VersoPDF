using System.Text.Json;
using Xunit;

namespace VersoPdf.E2E;

// F2, F3: Ctrl+Page Down / Page Up change tabs; Ctrl+Home / Ctrl+End go to the first and last page.
// Test-mode contract: command shortcut {keys: "Control, PageDown"} gives the window a shortcut as the WebView2 does (CDP key events never
// reach the window); an error when the window does not take it.
public class KeyboardNavigationTests
{
    static int Active(JsonElement state) => state.GetProperty("activeTab").GetInt32();

    [Trait("Req", "F2")]
    [Fact(Timeout = 180_000)] // E-F2-06: in the order of the tabs, round the ends, as Ctrl+Tab does
    public async Task E_F2_06_ctrl_page_down_and_page_up_change_tabs()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf"), files.Pdf("b.pdf"), files.Pdf("c.pdf")]);
        await app.WaitForTabAsync("Ready", 3);
        await app.CommandAsync("activateTab", new { index = 0 });
        foreach (var (keys, expected) in new[] { ("PageDown", 1), ("PageDown", 2), ("PageDown", 0), ("PageUp", 2), ("PageUp", 1) })
        {
            await app.CommandAsync("shortcut", new { keys = "Control, " + keys });
            await app.WaitForStateAsync(s => Active(s) == expected, $"{keys}: tab {expected}");
        }
    }

    static Task<int> PageAsync(PagesEnv env) => env.Page.EvaluateAsync<int>("PDFViewerApplication.page");

    static Task<double> TopAsync(PagesEnv env) => env.Page.EvaluateAsync<double>("document.getElementById('viewerContainer').scrollTop");

    static async Task PressAsync(PagesEnv env, string keys, int page)
    {
        await env.Page.Keyboard.PressAsync(keys);
        await env.Page.WaitForFunctionAsync("n => PDFViewerApplication.page === n", page, new() { Timeout = 10_000 });
    }

    [Trait("Req", "F3")]
    [Fact(Timeout = 180_000)] // E-F3-01: from anywhere; already on the first page, back to its top
    public async Task E_F3_01_ctrl_end_and_ctrl_home_go_to_the_last_and_first_page()
    {
        await using var env = await PagesEnv.OpenAsync();
        await env.Page.Locator("#viewerContainer").FocusAsync();
        await PressAsync(env, "Control+End", 5);
        await PressAsync(env, "Control+Home", 1);
        var top = await TopAsync(env);
        await env.Page.EvaluateAsync("document.getElementById('viewerContainer').scrollTop += 120");
        await env.Page.Keyboard.PressAsync("Control+Home");
        await env.Page.WaitForFunctionAsync("top => Math.abs(document.getElementById('viewerContainer').scrollTop - top) < 2", top, new() { Timeout = 10_000 });
    }

    [Trait("Req", "F3")]
    [Fact(Timeout = 180_000)] // E-F3-02: the last page shown, not the last one of the file (a page deleted and not saved yet)
    public async Task E_F3_02_ctrl_end_follows_the_pages_shown()
    {
        await using var env = await PagesEnv.OpenAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        // Pressed by script: just after the document is opened the panel still moves, and a click by position can miss.
        await env.Page.EvaluateAsync("() => document.querySelector('#thumbnailsView .thumbnail[page-number=\"2\"] > input').click()");
        await env.Page.EvaluateAsync("() => document.getElementById('viewsManagerStatusActionDelete').click()");
        await env.Panel.WaitMappingAsync([1, 3, 4, 5]);
        await env.Page.Locator("#viewerContainer").FocusAsync();
        await PressAsync(env, "Control+End", 4);
    }

    [Trait("Req", "F3")]
    [Theory(Timeout = 180_000)] // E-F3-04: page by page, and with the focus in the pages panel (no element to scroll to the end)
    [InlineData("#viewerContainer", 3)]
    [InlineData("#viewerContainer", 0)]
    [InlineData("#thumbnailsView .thumbnail[page-number='1'] .thumbnailImageContainer", 0)]
    public async Task E_F3_04_ctrl_end_and_ctrl_home_work_in_every_view(string focused, int scrollMode)
    {
        await using var env = await PagesEnv.OpenAsync();
        await env.Page.EvaluateAsync($"PDFViewerApplication.pdfViewer.scrollMode = {scrollMode}");
        await env.Page.Locator(focused).First.FocusAsync();
        await PressAsync(env, "Control+End", 5);
        await PressAsync(env, "Control+Home", 1);
    }

    [Trait("Req", "F3")]
    [Fact(Timeout = 180_000)] // E-F3-03: in a field, the keys move the caret as everywhere
    public async Task E_F3_03_ctrl_home_and_end_stay_in_a_text_field()
    {
        await using var env = await PagesEnv.OpenAsync();
        await env.Page.EvaluateAsync("PDFViewerApplication.page = 3");
        await env.Page.Keyboard.PressAsync("Control+F");
        var field = env.Page.Locator("#findInput");
        await field.FillAsync("marker");
        await env.Page.Keyboard.PressAsync("Control+Home");
        Assert.Equal(0, await field.EvaluateAsync<int>("e => e.selectionStart"));
        await env.Page.Keyboard.PressAsync("Control+End");
        Assert.Equal(6, await field.EvaluateAsync<int>("e => e.selectionStart"));
        Assert.Equal(3, await PageAsync(env));
    }

    // Ctrl+End given to the view by script, so that the next step runs at a chosen moment (a key sent through CDP arrives in a task of its own).
    const string CtrlEnd = "document.getElementById('viewerContainer').dispatchEvent(new KeyboardEvent('keydown', { key: 'End', ctrlKey: true, bubbles: true, cancelable: true }))";

    // The page once the timers already set and two frames have run, so that a page change pdf.js undoes shows. At most 3 s without a frame.
    static Task<int> SettledPageAsync(PagesEnv env) => env.Page.EvaluateAsync<int>("""
        () => new Promise(resolve => {
          const page = () => resolve(PDFViewerApplication.page);
          setTimeout(() => requestAnimationFrame(() => requestAnimationFrame(page)));
          setTimeout(page, 3000);
        })
        """);

    [Trait("Req", "F3")]
    [Fact(Timeout = 180_000)] // E-F3-05: pressed just after a change of pages, before pdf.js shows a page of its own choice (a timer): that move does not undo it
    public async Task E_F3_05_ctrl_end_just_after_a_deletion_stays_on_the_last_page()
    {
        await using var env = await PagesEnv.OpenAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        await env.Page.EvaluateAsync("() => document.querySelector('#thumbnailsView .thumbnail[page-number=\"2\"] > input').click()");
        await env.Page.EvaluateAsync($$"""
            () => {
              document.getElementById('viewsManagerStatusActionDelete').click();
              {{CtrlEnd}};
            }
            """);
        await env.Panel.WaitMappingAsync([1, 3, 4, 5]);
        Assert.Equal(4, await SettledPageAsync(env));
    }

    [Trait("Req", "F3")]
    [Fact(Timeout = 180_000)] // E-F3-06: a resize just after the jump, before the next frame, keeps the page (pdf.js zooms back to the place it last saw)
    public async Task E_F3_06_a_resize_just_after_ctrl_end_keeps_the_last_page()
    {
        await using var env = await PagesEnv.OpenAsync();
        await env.Page.EvaluateAsync($$"""
            () => {
              {{CtrlEnd}};
              setTimeout(() => {
                document.getElementById('viewerContainer').style.right = '50%';
                window.dispatchEvent(new Event('resize'));
              });
            }
            """);
        Assert.Equal(5, await SettledPageAsync(env));
    }
}
