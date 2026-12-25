using Microsoft.Playwright;
using VersoPdf.Facts;
using Xunit;

namespace VersoPdf.E2E;

// F21, saved rotation: "Rotate pages right / left" in the "Manage" menu of the pages panel.
public class RotatePagesTests
{
    const string Right = "versoRotateRight";
    const string Left = "versoRotateLeft";

    // Just after the document is opened or its pages changed, the list still moves: the "not saved" bar shortens the view, pdf.js gives the focus to a thumbnail, which closes
    // an open menu, and a thumbnail takes the size of its page only when its picture is drawn. A forced click made then lands beside its
    // target. Ready: every thumbnail in view has its picture, and neither the layout nor the focus has changed for 300 ms.
    internal static async Task WaitListReadyAsync(PagesEnv env) =>
        await env.Page.WaitForFunctionAsync(@"() => {
            const thumbnails = [...document.querySelectorAll('#thumbnailsView .thumbnail')];
            const inView = thumbnails.filter(t => {
                const box = t.getBoundingClientRect();
                return box.bottom > 0 && box.top < innerHeight;
            });
            const drawn = inView.length > 0 && !inView.some(t => t.querySelector('.missingThumbnailImage'));
            const layout = JSON.stringify([innerHeight, drawn, thumbnails.map(t => t.getBoundingClientRect().y)]);
            const last = window.versoTestLayout;
            if (last?.layout !== layout || last.focus !== document.activeElement) {
                window.versoTestLayout = { layout, focus: document.activeElement, since: performance.now() };
                return false;
            }
            return drawn && performance.now() - last.since > 300;
        }", null, new() { Timeout = 20_000 });

    // Turns the checked pages and waits for the working copy that shows them.
    static async Task TurnAsync(PagesEnv env, string item, params int[] positions)
    {
        foreach (var position in positions)
        {
            await env.Page.Locator($"#thumbnailsView .thumbnail[page-number='{position}']").ScrollIntoViewIfNeededAsync();
            await WaitListReadyAsync(env);
            await env.Panel.CheckAsync(position);
        }
        var ticked = await env.Page.EvaluateAsync<int[]>("() => [...document.querySelectorAll('#thumbnailsView .thumbnail:has(> input:checked)')].map(t => Number(t.getAttribute('page-number')))");
        Assert.Equal(positions.Order(), ticked);
        var reloads = await env.ReloadsAsync();
        await env.Panel.ClickManageItemAsync(item);
        await env.Panel.WaitReloadedAsync(env.App, 0, reloads);
        Assert.True(S9.Tab(await env.App.GetStateAsync()).GetProperty("workingCopy").GetBoolean());
    }

    static async Task SaveAsync(PagesEnv env)
    {
        await env.App.CommandAsync("save");
        await Edit.WaitSavedAsync(env.App);
        await env.App.WaitForStateAsync(x => !S9.Tab(x).GetProperty("workingCopy").GetBoolean() && S9.Tab(x).GetProperty("state").GetString() == "Ready", "working copy saved");
    }

    static async Task<int> ShownRotationAsync(PagesEnv env, int page) =>
        await env.Page.EvaluateAsync<int>("async n => (await PDFViewerApplication.pdfDocument.getPage(n)).rotate", page);

    [Trait("Req", "F21")]
    [Fact(Timeout = 180_000)] // E-F21-31: shown at once, written by the save only, added to the rotation a page has (page 2 is at 90)
    public async Task E_F21_31_the_checked_pages_are_turned_and_saved()
    {
        await using var env = await PagesEnv.OpenAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        var sha = Qpdf.Sha(env.DocPath);
        await TurnAsync(env, Right, 2, 4);
        var s = await env.App.GetStateAsync();
        Assert.True(S9.Tab(s).GetProperty("dirty").GetBoolean());
        Assert.Equal("pagesUnsaved", S9.Banner(s));
        Assert.Equal(180, await ShownRotationAsync(env, 2));
        Assert.Equal(90, await ShownRotationAsync(env, 4));
        Assert.Equal(sha, Qpdf.Sha(env.DocPath));

        await SaveAsync(env);
        var after = PdfFacts.Of(env.DocPath);
        Assert.Equal([0, 180, 0, 90, 0], after.Rotate);
        Assert.Equal(["MARKER-P1", "MARKER-P2", "MARKER-P3", "MARKER-P4", "MARKER-P5"], PagesAssert.Markers(after));
        Assert.Contains(after.Fields, f => f is { Name: "name", Value: "Alice" });
        Assert.Equal(0, after.CheckExitCode);
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 180_000)] // E-F21-32: with a page already deleted and not saved, both changes are kept; a second turn adds to the first
    public async Task E_F21_32_a_rotation_keeps_the_other_unsaved_page_changes()
    {
        await using var env = await PagesEnv.OpenAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        await WaitListReadyAsync(env);
        await env.Panel.DeletePageAsync(3);
        await env.Panel.WaitMappingAsync([1, 2, 4, 5]);
        await env.App.WaitForStateAsync(x => S9.Banner(x) == "pagesUnsaved", "the bar of the unsaved pages");
        await TurnAsync(env, Left, 3);
        Assert.Equal(4, S9.NumPages(await env.App.GetStateAsync()));
        await S9.WaitToolsAsync(env.App, "full", "none");
        await TurnAsync(env, Left, 3, 1);
        await SaveAsync(env);
        var after = PdfFacts.Of(env.DocPath);
        Assert.Equal(["MARKER-P1", "MARKER-P2", "MARKER-P4", "MARKER-P5"], PagesAssert.Markers(after));
        Assert.Equal([270, 90, 180, 0], after.Rotate);
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 180_000)] // E-F21-33: saved annotations do not prevent it (the order does not change) and stay where they are
    public async Task E_F21_33_a_document_with_saved_annotations_can_be_turned()
    {
        await using var env = await PagesEnv.OpenAsync("annotated.pdf");
        await S9.WaitToolsAsync(env.App, "select", "annotated");
        var before = PdfFacts.Of(env.DocPath);
        await TurnAsync(env, Right, 1);
        await SaveAsync(env);
        var after = PdfFacts.Of(env.DocPath);
        Assert.Equal(90, after.Rotate[0]);
        Assert.Equal(before.Annotations, after.Annotations);
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 180_000)] // E-F21-34: a signed document asks first; No changes nothing
    public async Task E_F21_34_a_signed_document_asks_before_it_is_turned()
    {
        await using var env = await PagesEnv.OpenAsync("signed-fake.pdf");
        await S9.WaitToolsAsync(env.App, "full", "none");
        await env.App.AnswerNextPromptAsync("No");
        await env.Panel.CheckAsync(1);
        await env.Panel.ClickManageItemAsync(Right);
        await env.App.WaitForStateAsync(x => S9.Prompts(x, "signedPages") == 1, "signedPages asked");
        await env.Page.WaitForTimeoutAsync(700);
        var s = await env.App.GetStateAsync();
        Assert.False(S9.Tab(s).GetProperty("workingCopy").GetBoolean());
        Assert.False(S9.Tab(s).GetProperty("dirty").GetBoolean());

        await env.App.AnswerNextPromptAsync("Yes");
        await env.Panel.ClickManageItemAsync(Right);
        await env.App.WaitForStateAsync(x => S9.Tab(x).GetProperty("signedPagesAcknowledged").GetBoolean() && S9.Tab(x).GetProperty("pagesPolicyApplied").GetBoolean(), "accepted");
        var reloads = await env.ReloadsAsync();
        await env.Panel.ClickManageItemAsync(Right);
        await env.Panel.WaitReloadedAsync(env.App, 0, reloads);
        Assert.Equal(90, await ShownRotationAsync(env, 1));
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 180_000)] // E-F21-35: undone as a whole; an unsaved form value is never lost to a rotation: it is refused
    public async Task E_F21_35_undo_gives_the_saved_version_and_unsaved_values_come_first()
    {
        await using var env = await PagesEnv.OpenAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        var sha = Qpdf.Sha(env.DocPath);
        await TurnAsync(env, Right, 1);
        var reloads = await env.ReloadsAsync();
        await env.App.CommandAsync("bannerAction", new { index = 0, action = "undoPages" });
        await env.Panel.WaitReloadedAsync(env.App, 0, reloads);
        var s = await env.App.GetStateAsync();
        Assert.False(S9.Tab(s).GetProperty("dirty").GetBoolean());
        Assert.Equal(0, await ShownRotationAsync(env, 1));
        Assert.Equal(sha, Qpdf.Sha(env.DocPath));

        await S9.WaitToolsAsync(env.App, "full", "none");
        await env.Panel.CheckAsync(1);
        await env.Panel.FocusFieldAndTypeAsync("Bob");
        await S9.WaitToolsAsync(env.App, "none", "unsaved");
        Assert.False(await env.Panel.TryClickManageItemAsync(Right));
        await env.Page.WaitForTimeoutAsync(700);
        Assert.Equal("Bob", await env.Panel.FieldValueAsync());
        Assert.False(S9.Tab(await env.App.GetStateAsync()).GetProperty("workingCopy").GetBoolean());
    }

    // The page shown once every page has its real size, and the distance in CSS px from the top of the view to the top of that page.
    static async Task<int[]> ShownPageAndOffsetAsync(IPage page) =>
        await page.EvaluateAsync<int[]>(@"async () => {
            const viewer = PDFViewerApplication.pdfViewer;
            await viewer.pagesPromise;
            await new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)));
            const n = PDFViewerApplication.page;
            const div = viewer.getPageView(n - 1).div;
            return [n, Math.round(viewer.container.scrollTop - div.offsetTop - div.clientTop)];
        }");

    [Trait("Req", "F21")]
    [Fact(Timeout = 180_000)] // E-F21-38: turning other pages than the one shown keeps the page shown
    public async Task E_F21_38_turning_other_pages_keeps_the_page_shown()
    {
        await using var env = await PagesEnv.OpenAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        await env.Page.Locator("#outerContainer.viewsManagerOpen:not(.viewsManagerMoving)").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await env.Page.EvaluateAsync("PDFViewerApplication.page = 4");
        await env.Page.WaitForFunctionAsync("() => PDFViewerApplication.page === 4");
        await TurnAsync(env, Right, 1);
        Assert.Equal(4, (await ShownPageAndOffsetAsync(env.Page))[0]);
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 180_000)] // E-F21-39: "Turn right" of the ribbon on the page shown, after a page of another size (page 2 is landscape): the view stays on top of that page
    public async Task E_F21_39_a_turn_from_the_ribbon_does_not_slide_the_view()
    {
        await using var env = await RibbonEnv.OpenAsync("pages-plain.pdf");
        await S9.WaitToolsAsync(env.App, "full", "none");
        await env.TabAsync("pages");
        await env.Page.Locator("#thumbnailsView").WaitForAsync(new() { State = WaitForSelectorState.Visible });
        await env.Page.Locator("#outerContainer.viewsManagerOpen:not(.viewsManagerMoving)").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await env.Page.EvaluateAsync("PDFViewerApplication.page = 4");
        await env.Page.WaitForFunctionAsync("() => PDFViewerApplication.page === 4");
        var before = await ShownPageAndOffsetAsync(env.Page);
        Assert.Equal(4, before[0]);
        Assert.InRange(before[1], -2, 2);
        var reloads = S9.Tab(await env.App.GetStateAsync()).GetProperty("reloads").GetInt32();
        await env.ClickAsync("turnRight");
        await env.App.WaitForStateAsync(s => S9.Tab(s).GetProperty("reloads").GetInt32() > reloads && S9.Tab(s).GetProperty("state").GetString() == "Ready", "turned");
        await AppHost.WaitFirstCanvasAsync(env.Page);
        await env.Page.Locator("#outerContainer:not(.viewsManagerMoving)").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        var shown = await ShownPageAndOffsetAsync(env.Page);
        Assert.Equal(4, shown[0]);
        Assert.InRange(shown[1], -2, 2);
        Assert.Equal(90, await env.Page.EvaluateAsync<int>("async () => (await PDFViewerApplication.pdfDocument.getPage(4)).rotate"));
    }

    // A long document with pages of two sizes: pages-plain.pdf (its page 2 is landscape) 40 times, 200 pages.
    static byte[] LongMixedDocument(string dir)
    {
        var target = Path.Combine(dir, "long.pdf");
        string[] pages = [.. Enumerable.Repeat(new[] { Paths.Fixture("pages-plain.pdf"), "1-z" }, 40).SelectMany(p => p)];
        PagesEnv.MakeVariant(["--empty", "--pages", .. pages, "--", target]);
        return File.ReadAllBytes(target);
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 240_000)] // E-F21-41: three turns in a row from the ribbon, each as soon as the page tools are back, in a long document of pages of two sizes: the same page stays shown
    public async Task E_F21_41_turns_in_a_row_keep_the_page_shown_in_a_long_document()
    {
        using var temp = new TempFiles();
        await using var env = await RibbonEnv.OpenAsync("pages-plain.pdf", document: LongMixedDocument(temp.Dir));
        await S9.WaitToolsAsync(env.App, "full", "none");
        await env.TabAsync("pages");
        await env.Page.Locator("#thumbnailsView").WaitForAsync(new() { State = WaitForSelectorState.Visible });
        await env.Page.Locator("#outerContainer.viewsManagerOpen:not(.viewsManagerMoving)").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await env.Page.EvaluateAsync("PDFViewerApplication.page = 100");
        await env.Page.WaitForFunctionAsync("() => PDFViewerApplication.page === 100");
        for (var turn = 0; turn < 3; turn++)
        {
            var reloads = S9.Tab(await env.App.GetStateAsync()).GetProperty("reloads").GetInt32();
            await env.ClickAsync("turnRight");
            await env.App.WaitForStateAsync(s => S9.Tab(s).GetProperty("reloads").GetInt32() > reloads && S9.Tab(s).GetProperty("state").GetString() == "Ready"
                && S9.Tab(s).GetProperty("pagesPolicyApplied").GetBoolean(), "turned");
            await S9.WaitToolsAsync(env.App, "full", "none"); // the earliest a page command is taken after a load (annotation check)
        }
        var shown = await ShownPageAndOffsetAsync(env.Page);
        Assert.Equal(100, shown[0]);
        Assert.InRange(shown[1], -2, 2);
        Assert.Equal(270, await env.Page.EvaluateAsync<int>("async () => (await PDFViewerApplication.pdfDocument.getPage(100)).rotate"));
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 240_000)] // E-F21-42: a second "Turn right" pressed as soon as the page is back, before pdf.js knows every page size, does not leave the view slid
    public async Task E_F21_42_a_press_while_the_page_loads_does_not_leave_the_view_slid()
    {
        using var temp = new TempFiles();
        await using var env = await RibbonEnv.OpenAsync("pages-plain.pdf", document: LongMixedDocument(temp.Dir));
        await S9.WaitToolsAsync(env.App, "full", "none");
        await env.TabAsync("pages");
        await env.Page.Locator("#outerContainer.viewsManagerOpen:not(.viewsManagerMoving)").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await env.Page.EvaluateAsync("PDFViewerApplication.page = 100");
        await env.Page.WaitForFunctionAsync("() => PDFViewerApplication.page === 100");
        var reloads = S9.Tab(await env.App.GetStateAsync()).GetProperty("reloads").GetInt32();
        await env.ClickAsync("turnRight");
        await env.App.WaitForStateAsync(s => S9.Tab(s).GetProperty("reloads").GetInt32() > reloads && S9.Tab(s).GetProperty("state").GetString() == "Ready"
            && S9.Tab(s).GetProperty("pagesPolicyApplied").GetBoolean(), "turned");
        await env.ClickAsync("turnRight");
        var shown = await ShownPageAndOffsetAsync(env.Page);
        Assert.Equal(100, shown[0]);
        Assert.InRange(shown[1], -2, 2);
    }

    [Trait("Req", "F21")]
    [Fact(Timeout = 180_000)] // E-F21-40: the "Manage" menu opened with no page ticked acts on the page shown, ticked while the menu is open (mouse and keys)
    public async Task E_F21_40_the_manage_menu_acts_on_the_page_shown_when_none_is_ticked()
    {
        await using var env = await PagesEnv.OpenAsync();
        await S9.WaitToolsAsync(env.App, "full", "none");
        await WaitListReadyAsync(env);
        await env.Page.EvaluateAsync("PDFViewerApplication.page = 3");
        await env.Page.WaitForFunctionAsync("() => PDFViewerApplication.page === 3");
        const string Ticked = "() => [...document.querySelectorAll('#thumbnailsView .thumbnail:has(> input:checked)')].map(t => Number(t.getAttribute('page-number')))";
        const string RightOn = "() => !document.getElementById('versoRotateRight').disabled";
        const string RightOff = "() => document.getElementById('versoRotateRight').disabled";
        Assert.Empty(await env.Page.EvaluateAsync<int[]>(Ticked));

        await env.Panel.ClickManageAsync();
        await env.Page.WaitForFunctionAsync(RightOn, null, new() { Timeout = 5_000 });
        Assert.Equal(new[] { 3 }, await env.Page.EvaluateAsync<int[]>(Ticked));
        await env.Page.Keyboard.PressAsync("Escape");
        await env.Page.WaitForFunctionAsync(RightOff);
        Assert.Empty(await env.Page.EvaluateAsync<int[]>(Ticked));

        await env.Page.Locator("#viewsManagerStatusActionButton").FocusAsync();
        await env.Page.Keyboard.PressAsync("Enter");
        await env.Page.WaitForFunctionAsync("() => document.activeElement?.id === 'viewsManagerStatusActionCopy'", null, new() { Timeout = 5_000 });
        Assert.Equal(new[] { 3 }, await env.Page.EvaluateAsync<int[]>(Ticked));
        await env.Page.Keyboard.PressAsync("Escape");
        await env.Page.WaitForFunctionAsync(RightOff);
        Assert.Empty(await env.Page.EvaluateAsync<int[]>(Ticked));

        var reloads = await env.ReloadsAsync();
        await env.Panel.ClickManageAsync();
        await env.Page.WaitForFunctionAsync(RightOn, null, new() { Timeout = 5_000 });
        await env.Page.Locator("#" + Right).ClickAsync(new() { Force = true, Timeout = 10_000 });
        await env.Panel.WaitReloadedAsync(env.App, 0, reloads);
        Assert.Equal(90, await ShownRotationAsync(env, 3));
        Assert.Equal(90, await ShownRotationAsync(env, 2));
        Assert.Equal(0, await ShownRotationAsync(env, 4));
        Assert.Equal(3, (await ShownPageAndOffsetAsync(env.Page))[0]);
    }

    [Trait("Req", "S6")]
    [Fact(Timeout = 180_000)] // E-PJ-19: usage no. 26, the "Manage" menu takes our items, enabled with a selection and reached by the keys
    public async Task E_PJ_19_the_manage_menu_holds_the_rotation_items()
    {
        await using var env = await PagesEnv.OpenAsync("three-pages.pdf");
        const string Items = "() => [...document.querySelectorAll('#viewsManagerStatusActionOptions > button')].map(b => b.id + (b.disabled ? ' off' : ''))";
        string[] ids = ["viewsManagerStatusActionCopy", "viewsManagerStatusActionCut", "viewsManagerStatusActionDelete", Right, Left, "viewsManagerStatusActionExport"];
        Assert.Equal(ids.Select(id => id + " off"), await env.Page.EvaluateAsync<string[]>(Items));
        await env.Panel.CheckAsync(2);
        await env.Page.WaitForFunctionAsync("() => !document.getElementById('versoRotateRight').disabled");
        Assert.Equal(ids, await env.Page.EvaluateAsync<string[]>(Items));
        Assert.Equal("Rotate pages right", await env.Page.Locator("#" + Right).TextContentAsync());

        await env.Page.Locator("#viewsManagerStatusActionButton").FocusAsync();
        await env.Page.Keyboard.PressAsync("Enter");
        var reached = new List<string>();
        for (var i = 0; i < ids.Length; i++)
        {
            reached.Add(await env.Page.EvaluateAsync<string>("() => document.activeElement.id"));
            await env.Page.Keyboard.PressAsync("ArrowDown");
        }
        Assert.Equal(ids, reached);
        Assert.Equal(ids[0], await env.Page.EvaluateAsync<string>("() => document.activeElement.id"));
        await env.Page.Keyboard.PressAsync("ArrowUp");
        Assert.Equal(ids[^1], await env.Page.EvaluateAsync<string>("() => document.activeElement.id"));
        await env.Page.Keyboard.PressAsync("Escape");
        Assert.False(await env.Page.Locator("#" + Right).IsVisibleAsync());

        await env.Panel.CheckAsync(2);
        await env.Page.WaitForFunctionAsync("() => document.getElementById('versoRotateRight').disabled");
    }
}
