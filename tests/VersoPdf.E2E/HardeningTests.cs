using Microsoft.Playwright;
using Xunit;

namespace VersoPdf.E2E;

// Hardening checks: CSP against WebSocket, hidden pdf.js toolbar buttons, the hidden test window.
public class HardeningTests
{
    // Resolves with {opened, violated}: opened = the socket reached OPEN, violated = a CSP violation event named the URL.
    const string WebSocketProbe = @"async () => {
        const result = { opened: false, violated: false, threw: false };
        self.addEventListener('securitypolicyviolation', e => { if ((e.blockedURI || '').includes('example.invalid')) result.violated = true; });
        await new Promise(resolve => {
            let ws;
            try { ws = new WebSocket('wss://example.invalid/'); } catch (e) { result.threw = true; resolve(); return; }
            ws.onopen = () => { result.opened = true; resolve(); };
            ws.onerror = () => resolve();
            ws.onclose = () => resolve();
            setTimeout(resolve, 5000);
        });
        await new Promise(r => setTimeout(r, 200));
        return result;
    }";

    [Trait("Req", "S2")]
    [Fact(Timeout = 120_000)] // CSP connect-src blocks WebSocket from the page and from the pdf.js worker
    public async Task E_S2_06_websocket_is_refused_by_csp_in_page_and_worker()
    {
        await using var app = await AppHost.LaunchAsync([Paths.Fixture("simple-text.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);

        var fromPage = await page.EvaluateAsync<System.Text.Json.JsonElement>(WebSocketProbe);
        Assert.False(fromPage.GetProperty("opened").GetBoolean(), "page WebSocket opened");
        Assert.True(fromPage.GetProperty("violated").GetBoolean() || fromPage.GetProperty("threw").GetBoolean(), "page: no CSP violation observed");

        var fromWorker = await EvaluateInWorkerAsync(app.CdpPort, WebSocketProbe);
        Assert.False(fromWorker.GetProperty("opened").GetBoolean(), "worker WebSocket opened");
        Assert.True(fromWorker.GetProperty("violated").GetBoolean() || fromWorker.GetProperty("threw").GetBoolean(), "worker: no CSP violation observed");
    }

    // Playwright does not list the WebView2 worker under connectOverCDP: talk to its DevTools target directly.
    static async Task<System.Text.Json.JsonElement> EvaluateInWorkerAsync(int port, string function)
    {
        using var http = new HttpClient();
        string? wsUrl = null;
        for (var i = 0; i < 100 && wsUrl == null; i++)
        {
            using var targets = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync($"http://127.0.0.1:{port}/json", TestContext.Current.CancellationToken));
            foreach (var t in targets.RootElement.EnumerateArray())
                if (t.GetProperty("type").GetString() == "worker" && t.GetProperty("url").GetString()!.Contains("pdf.worker.mjs", StringComparison.Ordinal))
                    wsUrl = t.GetProperty("webSocketDebuggerUrl").GetString();
            if (wsUrl == null) await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.NotNull(wsUrl);
        using var ws = new System.Net.WebSockets.ClientWebSocket();
        await ws.ConnectAsync(new Uri(wsUrl!), TestContext.Current.CancellationToken);
        var req = System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new
        {
            id = 1,
            method = "Runtime.evaluate",
            @params = new { expression = "(" + function + ")()", awaitPromise = true, returnByValue = true },
        }));
        await ws.SendAsync(req, System.Net.WebSockets.WebSocketMessageType.Text, true, TestContext.Current.CancellationToken);
        var buf = new byte[1 << 16];
        while (true)
        {
            using var ms = new MemoryStream();
            System.Net.WebSockets.WebSocketReceiveResult r;
            do
            {
                r = await ws.ReceiveAsync(buf, TestContext.Current.CancellationToken);
                ms.Write(buf, 0, r.Count);
            }
            while (!r.EndOfMessage);
            using var doc = System.Text.Json.JsonDocument.Parse(ms.ToArray());
            if (!doc.RootElement.TryGetProperty("id", out var id) || id.GetInt32() != 1) continue;
            Assert.False(doc.RootElement.TryGetProperty("error", out var err), "CDP error: " + err);
            var res = doc.RootElement.GetProperty("result");
            Assert.False(res.TryGetProperty("exceptionDetails", out var ex), "worker evaluation threw: " + ex);
            return res.GetProperty("result").GetProperty("value").Clone();
        }
    }

    [Trait("Req", "S6")]
    [Fact(Timeout = 120_000)] // E-PJ-07: toolbar ids used by bridge.js (bridge.js internal no. 7) exist in pdf.js and are hidden by it
    public async Task E_PJ_07_toolbar_buttons_exist_and_are_hidden()
    {
        await using var app = await AppHost.LaunchAsync([Paths.Fixture("simple-text.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page);
        foreach (var id in new[] { "secondaryOpenFile", "downloadButton", "secondaryDownload", "viewBookmark" })
        {
            var display = await page.EvaluateAsync<string?>($"(() => {{ const e = document.getElementById('{id}'); return e ? getComputedStyle(e).display : null; }})()");
            Assert.True(display != null, $"#{id} no longer exists in pdf.js viewer.html: update bridge.js");
            Assert.Equal("none", display);
        }
    }

    [Trait("Req", "F1")]
    [Fact(Timeout = 120_000)] // by default the test window is off-screen and not foreground
    public async Task Test_window_is_off_screen_and_not_foreground_unless_visible_requested()
    {
        if (AppHost.Visible) Assert.Skip("VERSOPDF_E2E_VISIBLE=1: window intentionally on screen");
        await using var app = await AppHost.LaunchAsync([Paths.Fixture("simple-text.pdf")]);
        await app.WaitForTabAsync("Ready");
        var page = await app.GetPageAsync();
        await AppHost.WaitFirstCanvasAsync(page); // rendering still works off-screen
        var rect = NativeInput.WindowRect(app.Process);
        Assert.True(rect.Right > rect.Left && rect.Bottom > rect.Top, "no window rect");
        var monitors = NativeInput.Monitors();
        Assert.NotEmpty(monitors);
        Assert.DoesNotContain(monitors, m => NativeInput.Intersects(rect, m));
        Assert.False(NativeInput.IsForeground(app.Process), "test window took the foreground");
    }
}
