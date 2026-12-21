using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Playwright;
using Xunit;

namespace VersoPdf.E2E;

// F31: an HTML file opened (dialog, drop, Explorer) is shown at once as the PDF it makes, not saved: Save asks where (its folder and
// name by default). No script, no network; only the files at the top of its own folder and in the folders there named "…_files"
// (pictures, styles, fonts).
public class HtmlTests
{
    // A 4×4 red PNG.
    static readonly byte[] s_png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAQAAAAECAIAAAAmkwkpAAAAEklEQVR4nGP4z8DAwMDAwMAAAPkBAf8Gg5kAAAAASUVORK5CYII=");

    static async Task<AppHost> LaunchAsync()
    {
        var app = await AppHost.LaunchAsync([]);
        await app.WaitForStateAsync(x => x.GetProperty("windowCount").GetInt32() == 1, "window");
        return app;
    }

    // Through the Open dialog; the preview tab once ready.
    static async Task<IPage> PreviewAsync(AppHost app, string html)
    {
        await app.AnswerNextPromptAsync(html);
        await app.CommandAsync("open");
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        return page;
    }

    static Task<string> TextAsync(IPage page) => page.EvaluateAsync<string>(
        "async () => { const d = PDFViewerApplication.pdfDocument, t = []; for (let n = 1; n <= d.numPages; n++) t.push((await (await d.getPage(n)).getTextContent()).items.map(i => i.str).join(' ')); return t.join(' '); }");

    // The 4×4 picture of the tests in the PDF (a picture not loaded prints as the browser's own 14×16 icon).
    static int RedDots(string pdf) => Qpdf.Dictionaries(pdf).Count(d => Qpdf.Str(d, "/Subtype") == "/Image" && d.TryGetProperty("/Width", out var w) && w.GetInt32() == 4 && d.TryGetProperty("/Height", out var h) && h.GetInt32() == 4);

    [Trait("Req", "F31")]
    [Fact(Timeout = 180_000)] // E-F31-01: the page with its styles and pictures from its own folder is shown as a PDF, written nowhere of the user's; Save asks where, then the tab is that file
    public async Task E_F31_01_an_html_file_is_shown_as_a_pdf_and_saved_where_the_user_says()
    {
        using var files = new TempFiles();
        Directory.CreateDirectory(Path.Combine(files.Dir, "page_files"));
        File.WriteAllBytes(Path.Combine(files.Dir, "page_files", "dot.png"), s_png);
        File.WriteAllText(Path.Combine(files.Dir, "page_files", "page.css"), "h1 { color: rgb(200, 0, 0); } .box { width: 120px; height: 40px; background: url(dot.png); }");
        var html = Path.Combine(files.Dir, "Quarterly letter.html");
        File.WriteAllText(html, """
            <!DOCTYPE html><html><head><meta charset="utf-8"><link rel="stylesheet" href="page_files/page.css"><title>Letter</title></head>
            <body><h1>Quarterly letter</h1><p>Zürich, 31 décembre</p><img src="page_files/dot.png" width="40" height="40"><div class="box"></div></body></html>
            """, Encoding.UTF8);
        var target = Path.Combine(files.Dir, "out", "letter.pdf");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await using var app = await LaunchAsync();
        var page = await PreviewAsync(app, html);

        var s = await app.GetStateAsync();
        var shown = S9.Tab(s).GetProperty("path").GetString()!;
        Assert.Equal("Quarterly letter.pdf", Path.GetFileName(shown));
        Assert.DoesNotContain(files.Dir, shown, StringComparison.OrdinalIgnoreCase); // in VersoPDF's own folder until saved
        Assert.Equal(html, S9.Tab(s).GetProperty("previewOf").GetString(), ignoreCase: true);
        Assert.Equal(0, S9.Prompts(s, "saveFile"));
        var text = await TextAsync(page);
        Assert.Contains("Quarterly letter", text, StringComparison.Ordinal);
        Assert.Contains("Zürich, 31 décembre", text, StringComparison.Ordinal);
        Assert.True(RedDots(shown) >= 1, "the picture of its folder is in the PDF");
        Assert.False(S9.Tab(s).GetProperty("dirty").GetBoolean()); // nothing is lost by closing it: the page is still there
        Assert.Empty(s.GetProperty("recentFiles").EnumerateArray());
        Assert.Equal(["html"], Directory.GetFiles(files.Dir).Select(f => Path.GetExtension(f).TrimStart('.')));

        await app.AnswerNextPromptAsync(target);
        await app.CommandAsync("save"); // Ctrl+S: Save as, since nothing of the user's holds it
        s = await app.WaitForStateAsync(x => string.Equals(S9.Tab(x).GetProperty("path").GetString(), target, StringComparison.OrdinalIgnoreCase), "saved");
        var asked = S9.LastPrompt(s, "saveFile");
        Assert.Equal("Quarterly letter.pdf", asked.GetProperty("text").GetString()); // its name, in its folder
        Assert.Equal(files.Dir.TrimEnd('\\'), asked.GetProperty("folder").GetString()!.TrimEnd('\\'), ignoreCase: true);
        Assert.True(RedDots(target) >= 1);
        Assert.Equal(JsonValueKind.Null, S9.Tab(s).GetProperty("previewOf").ValueKind);
        Assert.Contains(target, s.GetProperty("recentFiles").EnumerateArray().Select(p => p.GetString()), StringComparer.OrdinalIgnoreCase);

        await app.AnswerNextPromptAsync(html);
        await app.CommandAsync("open"); // the same page again: a new preview, the saved file stays as it is
        await app.WaitForTabAsync("Ready", 2);
        Assert.True(RedDots(target) >= 1);
    }

    [Trait("Req", "F31")]
    [Fact(Timeout = 180_000)] // E-F31-07: started with a web page, as Explorer's "Open with" does (with a PDF beside it): its preview, no error
    public async Task E_F31_07_a_web_page_given_at_start_is_shown_as_a_preview()
    {
        using var files = new TempFiles();
        var html = Path.Combine(files.Dir, "page.html");
        File.WriteAllText(html, "<p>Given at start</p>", Encoding.UTF8);
        var pdf = files.Pdf("a.pdf");
        await using var app = await AppHost.LaunchAsync([html, pdf]);
        var s = await app.WaitForTabAsync("Ready", 2);
        Assert.Equal(0, S9.Prompts(s, "error"));
        Assert.Equal(html, S9.Tab(s, 0).GetProperty("previewOf").GetString(), ignoreCase: true);
        Assert.Equal(pdf, S9.Tab(s, 1).GetProperty("path").GetString(), ignoreCase: true);
        await app.CommandAsync("activateTab", new { index = 0 });
        var page = await app.GetPageByOriginAsync(S9.Tab(await app.GetStateAsync(), 0).GetProperty("origin").GetString()!);
        await AppHost.WaitFirstCanvasAsync(page);
        Assert.Contains("Given at start", await TextAsync(page), StringComparison.Ordinal);
    }

    [Trait("Req", "F31")]
    [Fact(Timeout = 180_000)] // E-F31-08: a preview closed and reopened (Ctrl+Shift+T) is its web page's preview again, never its temporary PDF: Save still asks where
    public async Task E_F31_08_a_reopened_preview_is_still_a_preview()
    {
        using var files = new TempFiles();
        var html = Path.Combine(files.Dir, "page.html");
        File.WriteAllText(html, "<p>Closed and reopened</p>", Encoding.UTF8);
        await using var app = await LaunchAsync();
        await PreviewAsync(app, html);
        await app.CommandAsync("closeTab");
        await app.WaitForStateAsync(x => S9.TabCount(x) == 0, "closed");
        await app.CommandAsync("reopenClosedTab");
        var s = await app.WaitForTabAsync("Ready");
        Assert.Equal(html, S9.Tab(s).GetProperty("previewOf").GetString(), ignoreCase: true);
        await app.AnswerNextPromptAsync("Cancel");
        await app.CommandAsync("save");
        s = await app.WaitForStateAsync(x => S9.Prompts(x, "saveFile") == 1, "asked where");
        Assert.Equal(files.Dir.TrimEnd('\\'), S9.LastPrompt(s, "saveFile").GetProperty("folder").GetString()!.TrimEnd('\\'), ignoreCase: true);
        Assert.Empty(s.GetProperty("recentFiles").EnumerateArray());
    }

    [Trait("Req", "F31")]
    [Fact(Timeout = 180_000)] // E-F31-09: the pages of a preview are exported from the dialog of its web page's folder, never VersoPDF's temporary one
    public async Task E_F31_09_pages_of_a_preview_are_exported_from_its_page_folder()
    {
        using var files = new TempFiles();
        var html = Path.Combine(files.Dir, "page.html");
        File.WriteAllText(html, "<p>One</p><p style=\"break-before: page\">Two</p>", Encoding.UTF8);
        var root = S9.NewRoot();
        await using var app = await AppHost.LaunchAsync([], dataRoot: root, prepareDataRoot: r =>
            S9.WriteSettings(r, new System.Text.Json.Nodes.JsonObject { ["restoreSession"] = false, ["preferences"] = new System.Text.Json.Nodes.JsonObject { ["sidebarView"] = 1 } })); // the pages panel open
        await app.WaitForStateAsync(x => x.GetProperty("windowCount").GetInt32() == 1, "window");
        await PreviewAsync(app, html);
        await S9.WaitToolsAsync(app, "full", "none");
        var panel = await Panel.OfAsync(app, 0);
        await panel.CheckAsync(1);
        await app.AnswerNextPromptAsync("Cancel");
        await panel.ClickManageItemAsync("viewsManagerStatusActionExport");
        try
        {
            var s = await app.WaitForStateAsync(x => S9.Prompts(x, "saveFile") == 1, "asked where");
            Assert.Equal(files.Dir.TrimEnd('\\'), S9.LastPrompt(s, "saveFile").GetProperty("folder").GetString()!.TrimEnd('\\'), ignoreCase: true);
            Assert.Equal("page (pages).pdf", S9.LastPrompt(s, "saveFile").GetProperty("text").GetString());
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }

    [Trait("Req", "F31")]
    [Fact(Timeout = 180_000)] // E-F31-05: a preview is never part of the session, and opened twice it is shown once
    public async Task E_F31_05_a_preview_is_shown_once_and_never_restored()
    {
        using var files = new TempFiles();
        var html = Path.Combine(files.Dir, "page.html");
        File.WriteAllText(html, "<p>Hello</p>", Encoding.UTF8);
        var pdf = files.Pdf("a.pdf");
        var root = S9.NewRoot();
        try
        {
            await using (var app = await AppHost.LaunchAsync([pdf], dataRoot: root))
            {
                await app.WaitForTabAsync("Ready");
                await PreviewAsync(app, html);
                await app.WaitForTabAsync("Ready", 2);
                app.StartClient(html);
                await Task.Delay(1500, TestContext.Current.CancellationToken);
                var s = await app.GetStateAsync();
                Assert.Equal(2, S9.TabCount(s));
                Assert.Equal(1, S9.Active(s));
                await app.CommandAsync("closeWindow");
                Assert.True(app.Process.WaitForExit(30_000));
            }
            await using (var again = await AppHost.LaunchAsync([], dataRoot: root))
            {
                var s = await again.WaitForTabAsync("Ready");
                Assert.Equal(1, S9.TabCount(s));
                Assert.Equal(pdf, S9.Tab(s).GetProperty("path").GetString(), ignoreCase: true);
            }
        }
        finally
        {
            S9.DeleteRoot(root);
        }
    }

    [Trait("Req", "F31")]
    [Fact(Timeout = 180_000)] // E-F31-02: nothing of the page reaches the network, whatever it asks: no connection to a server listening on this PC
    public async Task E_F31_02_the_page_reaches_no_server()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var connections = 0;
        using var stop = new CancellationTokenSource();
        var accepting = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    using var client = await listener.AcceptTcpClientAsync(stop.Token);
                    Interlocked.Increment(ref connections);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        });
        try
        {
            using var files = new TempFiles();
            var html = Path.Combine(files.Dir, "mail.html");
            var at = $"http://127.0.0.1:{port}";
            var local = $"http://localhost:{port}";
            File.WriteAllText(html, $$"""
                <!DOCTYPE html><html><head><meta charset="utf-8">
                <link rel="preconnect" href="{{at}}"><link rel="dns-prefetch" href="{{local}}"><link rel="prefetch" href="{{at}}/prefetch">
                <link rel="stylesheet" href="{{at}}/style.css"><link rel="icon" href="{{at}}/icon.png">
                <meta http-equiv="refresh" content="0; url={{at}}/refresh">
                <style>@import url("{{at}}/import.css"); body { background: url("{{at}}/background.png"); }
                @font-face { font-family: X; src: url("{{at}}/font.woff2"); } p { font-family: X; }</style>
                <base href="{{at}}/base/"></head>
                <body><p>Hello from the mail</p><img src="{{at}}/img.png"><img srcset="{{local}}/srcset.png 1x"><iframe src="{{at}}/frame"></iframe>
                <object data="{{at}}/object"></object><video poster="{{at}}/poster.png"></video><audio src="{{at}}/a.mp3" autoplay></audio>
                <script src="{{at}}/script.js"></script><script>fetch("{{at}}/fetch"); new Image().src = "{{at}}/js.png";</script>
                <form action="{{at}}/form"><input type="image" src="{{at}}/input.png"></form><a href="{{at}}/link" ping="{{at}}/ping">link</a></body></html>
                """, Encoding.UTF8);
            await using var app = await LaunchAsync();
            var page = await PreviewAsync(app, html);
            Assert.Contains("Hello from the mail", await TextAsync(page), StringComparison.Ordinal);
            await Task.Delay(1000, TestContext.Current.CancellationToken);
            Assert.Equal(0, connections);
        }
        finally
        {
            await stop.CancelAsync();
            listener.Stop();
            await accepting;
        }
    }

    [Trait("Req", "F31")]
    [Fact(Timeout = 180_000)] // E-F31-03: no script runs, and no file outside the page's own folder is read, whatever its address
    public async Task E_F31_03_no_script_and_nothing_outside_its_folder()
    {
        using var files = new TempFiles();
        var folder = Path.Combine(files.Dir, "page");
        Directory.CreateDirectory(folder);
        var outside = Path.Combine(files.Dir, "outside.png");
        File.WriteAllBytes(outside, s_png);
        var html = Path.Combine(folder, "page.html");
        var escaped = new Uri(outside).AbsoluteUri;
        File.WriteAllText(html, $$"""
            <!DOCTYPE html><html><head><meta charset="utf-8"></head>
            <body><p id="t">Written by the file</p><script>document.getElementById("t").textContent = "SCRIPT RAN";</script>
            <img src="../outside.png"><img src="%2e%2e/outside.png"><img src="sub/../../outside.png"><img src="{{escaped}}">
            <img src="..\outside.png"><img src="/../outside.png"><img src="https://html.versopdf.invalid/../outside.png"></body></html>
            """, Encoding.UTF8);
        await using var app = await LaunchAsync();
        var page = await PreviewAsync(app, html);
        var shown = S9.Tab(await app.GetStateAsync()).GetProperty("path").GetString()!;
        var text = await TextAsync(page);
        Assert.Contains("Written by the file", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SCRIPT RAN", text, StringComparison.Ordinal);
        Assert.Equal(0, RedDots(shown)); // only the browser's 14×16 icon of a picture it could not load
    }

    [Trait("Req", "F31")]
    [Fact(Timeout = 180_000)] // E-F31-04: a cancelled Save dialog writes nothing and the preview stays; a page too large is refused, no tab
    public async Task E_F31_04_cancel_and_too_large_change_nothing()
    {
        using var files = new TempFiles();
        var html = Path.Combine(files.Dir, "page.html");
        File.WriteAllText(html, "<p>Hello</p>", Encoding.UTF8);
        await using var app = await LaunchAsync();
        await PreviewAsync(app, html);
        await app.AnswerNextPromptAsync("Cancel");
        await app.CommandAsync("saveAs");
        await app.WaitForStateAsync(x => S9.Prompts(x, "saveFile") == 1, "asked where");
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        var after = await app.GetStateAsync();
        Assert.Equal(1, S9.TabCount(after));
        Assert.Equal(html, S9.Tab(after).GetProperty("previewOf").GetString(), ignoreCase: true);
        Assert.Equal(["page.html"], Directory.GetFiles(files.Dir).Select(Path.GetFileName));
        await app.CommandAsync("closeTab");
        await app.WaitForStateAsync(x => S9.TabCount(x) == 0, "closed without a question");

        var large = Path.Combine(files.Dir, "large.html");
        File.WriteAllText(large, "<p>" + new string('x', 21 << 20) + "</p>", Encoding.ASCII);
        app.StartClient(large);
        var s = await app.WaitForStateAsync(x => S9.Prompts(x, "error") == 1, "refused");
        Assert.Contains("large.html", S9.LastPrompt(s, "error").GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Equal(0, S9.TabCount(s));
    }

    [Trait("Req", "F31")]
    [Fact(Timeout = 180_000)] // E-F31-12: every request of the page counts toward its limit of files, found or not: a page cannot make VersoPDF look for files without end
    public async Task E_F31_12_files_not_found_count_toward_the_limit()
    {
        using var files = new TempFiles();
        File.WriteAllBytes(Path.Combine(files.Dir, "dot.png"), s_png);
        var missing = string.Concat(Enumerable.Range(0, 400).Select(n => $"<img src=\"missing-{n}.png\" width=\"1\" height=\"1\">"));
        var html = Path.Combine(files.Dir, "page.html");
        // The picture that exists is asked for last: a background is asked for once the page is laid out, after the pictures of the page.
        File.WriteAllText(html, $"<!DOCTYPE html><html><body><p>Many pictures</p>{missing}<div style=\"width: 40px; height: 40px; background: url(dot.png)\"></div></body></html>", Encoding.UTF8);
        await using var app = await LaunchAsync();
        await PreviewAsync(app, html);
        var shown = S9.Tab(await app.GetStateAsync()).GetProperty("path").GetString()!;
        Assert.Equal(0, RedDots(shown));
    }

    [Trait("Req", "F31")]
    [Fact(Timeout = 180_000)] // E-F31-14: a page uses the files at the top of its own folder, never those of a folder there not named "…_files"
    public async Task E_F31_14_a_page_uses_no_file_of_its_other_folders()
    {
        using var files = new TempFiles();
        var below = Path.Combine(files.Dir, "below");
        Directory.CreateDirectory(Path.Combine(below, "images"));
        File.WriteAllBytes(Path.Combine(below, "images", "dot.png"), s_png);
        var html = Path.Combine(below, "page.html");
        File.WriteAllText(html, "<!DOCTYPE html><html><body><p>Below</p><img src=\"images/dot.png\" width=\"40\" height=\"40\"><div style=\"width: 40px; height: 40px; background: url(images/dot.png)\"></div></body></html>", Encoding.UTF8);
        var top = Path.Combine(files.Dir, "top");
        Directory.CreateDirectory(top);
        File.WriteAllBytes(Path.Combine(top, "dot.png"), s_png);
        var beside = Path.Combine(top, "page.html");
        File.WriteAllText(beside, "<!DOCTYPE html><html><body><p>Beside</p><img src=\"dot.png\" width=\"40\" height=\"40\"></body></html>", Encoding.UTF8);
        await using var app = await LaunchAsync();

        await PreviewAsync(app, html);
        var shown = S9.Tab(await app.GetStateAsync()).GetProperty("path").GetString()!;
        Assert.Equal(0, RedDots(shown));

        // In a second tab: closing the last tab ends the browser process, and the debugging connection with it.
        await app.AnswerNextPromptAsync(beside);
        await app.CommandAsync("open");
        var s = await app.WaitForStateAsync(x => S9.TabCount(x) == 2 && x.GetProperty("tabs").EnumerateArray().All(t => t.GetProperty("state").GetString() == "Ready"), "second preview");
        var second = s.GetProperty("tabs").EnumerateArray().Single(t => string.Equals(t.GetProperty("previewOf").GetString(), beside, StringComparison.OrdinalIgnoreCase));
        Assert.True(RedDots(second.GetProperty("path").GetString()!) >= 1, "the picture beside the page is in the PDF");
    }
}
