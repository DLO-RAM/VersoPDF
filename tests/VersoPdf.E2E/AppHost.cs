using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Playwright;
using Xunit;
using VersoPdf.Testing;

namespace VersoPdf.E2E;

internal static class Paths
{
    public static readonly string Root = Repo.Root;
    public static string Exe(string dir) => Path.Combine(Root, "artifacts", dir, "VersoPDF.exe");
    public static string AppDir => Path.Combine(Root, "artifacts", "app");          // published folder, no test DLL
    public static string E2EDir => Path.Combine(Root, "artifacts", "e2e-app");      // published folder + VersoPDF.TestMode.dll
    public static string Fixture(string name) => Path.Combine(Root, "tests", "fixtures", name);
}

// Temp copies of fixtures so each tab has its own file name and nothing touches tests/fixtures.
internal sealed class TempFiles : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "versopdf-e2e-files-" + Guid.NewGuid().ToString("N"));
    readonly FailureTraces? _traces = FailureTraces.Current;
    public TempFiles() => Directory.CreateDirectory(Dir);

    public string Pdf(string name, string fixture = "simple-text.pdf")
    {
        var p = Path.Combine(Dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.Copy(Paths.Fixture(fixture), p);
        return p;
    }

    public void Dispose()
    {
        _traces?.Folder(Dir);
        try
        {
            Directory.Delete(Dir, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

// Protects the user's real installation: delivered-folder tests share the production single-instance names and settings.
internal static class Production
{
    public static string MutexName => $@"Local\VersoPDF.{WindowsIdentity.GetCurrent().User!.Value}.{Process.GetCurrentProcess().SessionId}.u";
    const string LegacyName = "PdfReader"; // the name up to 0.5.x, whose data the delivered exe migrates

    // Opt-in only: the delivered exe runs on the user's real settings, even though they are restored.
    // A running real VersoPDF would swallow the test's files into the user's window: do not run then either.
    public static bool Enabled => Environment.GetEnvironmentVariable("VERSOPDF_E2E_PRODUCTION") == "1";

    public static void RequireNoRealInstance()
    {
        if (!Enabled) Assert.Skip("set VERSOPDF_E2E_PRODUCTION=1 (build.ps1 test-e2e -Production) to run: the delivered exe runs on the user's real settings (saved, restored and checked)");
        if (Mutex.TryOpenExisting(MutexName, out var m))
        {
            m.Dispose();
            Assert.Skip("a real VersoPDF instance is running; close it to run this test");
        }
    }

    // The user's real data that a production-mode run touches. The delivered exe runs without test mode, so its startup migration
    // moves a pending legacy item (PdfReader settings.json, signatures\) into the VersoPDF folders, and the run writes settings.json.
    // Records the four places before the run; Dispose reverses the moves by renaming, deletes only files the run created, never
    // deletes or overwrites what existed before (except rewriting settings.json to its recorded bytes), and fails loudly, leaving
    // everything in place, when it cannot restore safely. Logs and WebView2 data of the run stay in %LOCALAPPDATA%\VersoPDF.
    public sealed class SettingsSnapshot : IDisposable
    {
        readonly string _legacySettings, _settings, _legacySignatures, _signatures, _roamingDir;
        readonly byte[]? _legacySettingsBefore, _settingsBefore;
        readonly string? _legacySignaturesBefore, _signaturesBefore; // file listings; null: absent
        readonly bool _roamingDirExisted;

        public SettingsSnapshot()
            : this(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
        {
        }

        // roaming = %APPDATA%, local = %LOCALAPPDATA%; the self-check passes temporary folders.
        internal SettingsSnapshot(string roaming, string local)
        {
            _legacySettings = Path.Combine(local, LegacyName, "settings.json");
            _settings = Path.Combine(local, "VersoPDF", "settings.json");
            _legacySignatures = Path.Combine(roaming, LegacyName, "signatures");
            _roamingDir = Path.Combine(roaming, "VersoPDF");
            _signatures = Path.Combine(_roamingDir, "signatures");
            _legacySettingsBefore = File.Exists(_legacySettings) ? File.ReadAllBytes(_legacySettings) : null;
            _settingsBefore = File.Exists(_settings) ? File.ReadAllBytes(_settings) : null;
            _legacySignaturesBefore = Listing(_legacySignatures);
            _signaturesBefore = Listing(_signatures);
            _roamingDirExisted = Directory.Exists(_roamingDir);
        }

        // The app moves an item when its source exists and its destination does not.
        bool SettingsMigrationPending => _settingsBefore == null && _legacySettingsBefore != null;
        bool SignaturesMigrationPending => _signaturesBefore == null && _legacySignaturesBefore != null;

        // F20 reopens the last session at startup: before the delivered exe is launched, the real settings.json gets restoreSession=false
        // (on top of the recorded content, or of the legacy content when its migration is pending), so the user's real session is never
        // reopened by a test. Dispose writes the recorded bytes back (or deletes the file when it did not exist).
        public void DisableSessionRestore()
        {
            var baseBytes = _settingsBefore ?? (SettingsMigrationPending ? _legacySettingsBefore : null);
            var root = baseBytes == null ? [] : System.Text.Json.Nodes.JsonNode.Parse(baseBytes)!.AsObject();
            root["restoreSession"] = false;
            Directory.CreateDirectory(Path.GetDirectoryName(_settings)!);
            File.WriteAllText(_settings, root.ToJsonString());
        }

        // Everything except the recentFiles, session and restoreSession keys (F15 records opened files; F20 records the session and the
        // harness writes restoreSession itself) must be identical. After a migration by the run, the reference is the legacy content:
        // that is what the app read as the user's settings.
        public void AssertUnchanged()
        {
            if (!File.Exists(_settings))
            {
                Assert.True(_settingsBefore == null, _settings + " existed before the run and is gone");
                return;
            }
            var reference = _settingsBefore ?? (SettingsMigrationPending ? _legacySettingsBefore : null);
            Assert.Equal(reference == null ? "{}" : WithoutRecentFiles(reference), WithoutRecentFiles(File.ReadAllBytes(_settings)));
        }

        static string WithoutRecentFiles(byte[] json)
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
            root.Remove("recentFiles");
            root.Remove("session");
            root.Remove("restoreSession");
            return root.ToJsonString();
        }

        public void Dispose()
        {
            var problems = new List<string>();
            RestoreSettings(problems);
            RestoreSignatures(problems);
            if (problems.Count > 0)
                Assert.Fail("The user's data could not be restored safely; nothing was deleted, check these folders by hand: " + string.Join(" | ", problems));
        }

        void RestoreSettings(List<string> problems)
        {
            var now = File.Exists(_settings);
            var legacyNow = File.Exists(_legacySettings);
            if (_settingsBefore != null)
            {
                // Already migrated (or nothing to migrate): undo the run's writes.
                if (!now || !File.ReadAllBytes(_settings).AsSpan().SequenceEqual(_settingsBefore))
                    Try(problems, "restoring " + _settings, () => File.WriteAllBytes(_settings, _settingsBefore));
            }
            else if (SettingsMigrationPending && now && !legacyNow)
            {
                // Migrated by the run: rename it back, then undo the run's writes.
                if (Try(problems, $"moving {_settings} back to {_legacySettings}", () => File.Move(_settings, _legacySettings, overwrite: false))
                    && !File.ReadAllBytes(_legacySettings).AsSpan().SequenceEqual(_legacySettingsBefore))
                    Try(problems, "restoring " + _legacySettings, () => File.WriteAllBytes(_legacySettings, _legacySettingsBefore!));
                return;
            }
            else if (SettingsMigrationPending && !now && !legacyNow)
                problems.Add($"{_legacySettings} is gone and {_settings} does not exist");
            else if (now)
                Try(problems, "deleting " + _settings + ", created by the run", () => File.Delete(_settings));
            if (_legacySettingsBefore != null && !(File.Exists(_legacySettings) && File.ReadAllBytes(_legacySettings).AsSpan().SequenceEqual(_legacySettingsBefore)))
                problems.Add(_legacySettings + " differs from before the run (left as is)");
        }

        void RestoreSignatures(List<string> problems)
        {
            var now = Directory.Exists(_signatures);
            var legacyNow = Directory.Exists(_legacySignatures);
            if (SignaturesMigrationPending && now && !legacyNow)
                Try(problems, $"moving {_signatures} back to {_legacySignatures}", () => Directory.Move(_signatures, _legacySignatures));
            else if (SignaturesMigrationPending && !now && !legacyNow)
                problems.Add($"{_legacySignatures} is gone and {_signatures} does not exist");
            else if (_signaturesBefore == null && now)
                problems.Add(_signatures + " appeared during the run (left in place)");
            if (_legacySignaturesBefore != null && Listing(_legacySignatures) != _legacySignaturesBefore)
                problems.Add(_legacySignatures + " differs from before the run (left as is)");
            if (_signaturesBefore != null && Listing(_signatures) != _signaturesBefore)
                problems.Add(_signatures + " differs from before the run (left as is)");
            // The migration creates the folder before moving into it; remove it only if the run created it and it is empty.
            if (!_roamingDirExisted && Directory.Exists(_roamingDir) && !Directory.EnumerateFileSystemEntries(_roamingDir).Any())
                Try(problems, "removing the empty " + _roamingDir, () => Directory.Delete(_roamingDir, recursive: false));
        }

        // Relative paths and sizes of every file; null when the folder does not exist.
        static string? Listing(string dir) => Directory.Exists(dir)
            ? string.Join("\n", Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(dir, f) + "|" + new FileInfo(f).Length)
                .Order(StringComparer.OrdinalIgnoreCase))
            : null;

        // A just-killed app may still hold a handle for a moment: a few attempts, then the failure is reported.
        static bool Try(List<string> problems, string what, Action action)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    action();
                    return true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (attempt == 10)
                    {
                        problems.Add($"{what} failed ({e.GetType().Name}: {e.Message})");
                        return false;
                    }
                    Thread.Sleep(300);
                }
            }
        }
    }
}

// A launched VersoPDF.exe (artifacts/e2e-app) in test mode with unique scope, data root and CDP port.
internal sealed class AppHost : IAsyncDisposable
{
    // Windows are placed off-screen unless VERSOPDF_E2E_VISIBLE=1.
    public static bool Visible => Environment.GetEnvironmentVariable("VERSOPDF_E2E_VISIBLE") == "1";
    public Process Process { get; private set; } = null!;          // the primary (the one that stays alive)
    public List<Process> Processes { get; } = [];                   // every process this host started
    public int CdpPort { get; private set; }
    public string Scope { get; } = Guid.NewGuid().ToString("N");
    public string DataRoot { get; private set; } = Path.Combine(Path.GetTempPath(), "versopdf-e2e-" + Guid.NewGuid().ToString("N"));
    bool _ownsDataRoot = true;
    public DateTime StartedUtc { get; private set; }
    static readonly List<AppHost> s_live = [];

    static AppHost() => AppDomain.CurrentDomain.ProcessExit += (_, _) =>
    {
        AppHost[] live;
        lock (s_live) live = [.. s_live];
        foreach (var h in live) foreach (var p in h.Processes.ToArray()) KillTree(p);
    };

    IPlaywright? _pw;
    IBrowser? _browser;
    readonly FailureTraces? _traces = FailureTraces.Current;
    readonly HashSet<IPage> _listened = [];
    public JsonElement? LastState { get; private set; }            // the last one read, for the traces of a failed test

    AppHost() => _traces?.Started(this);

    static List<string> BaseArgs(AppHost host, int port, bool productionSettings, string[]? extraArgs)
    {
        var args = new List<string> { "--test-mode", $"--cdp-port={port}", $"--instance-scope={host.Scope}", $"--data-root={host.DataRoot}" };
        if (productionSettings) args.Add("--production-settings");
        if (Visible) args.Add("--test-visible");
        args.AddRange(extraArgs ?? []);
        return args;
    }

    // dataRoot: reuse a folder (settings) across launches; the caller then owns it. prepareDataRoot runs before the process starts.
    public static async Task<AppHost> LaunchAsync(string[] files, bool productionSettings = false, string[]? extraArgs = null,
        string? dataRoot = null, Action<string>? prepareDataRoot = null)
    {
        var host = new AppHost();
        lock (s_live) s_live.Add(host);
        if (dataRoot != null)
        {
            host.DataRoot = dataRoot;
            host._ownsDataRoot = false;
        }
        var exe = Paths.Exe("e2e-app");
        Assert.True(File.Exists(exe), exe + " missing: run build.ps1 test-e2e");
        try
        {
            Directory.CreateDirectory(host.DataRoot);
            prepareDataRoot?.Invoke(host.DataRoot);
            host.CdpPort = FreePort();
            var args = BaseArgs(host, host.CdpPort, productionSettings, extraArgs);
            args.AddRange(files);
            host.Process = Start(exe, args);
            host.Processes.Add(host.Process);
            host.StartedUtc = DateTime.UtcNow;
            await host.WaitForPipeAsync();
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    // Explorer multi-select: all processes start at once in the same scope; whichever wins the mutex is the primary.
    public static async Task<AppHost> LaunchRaceAsync(string[] files)
    {
        var host = new AppHost();
        lock (s_live) s_live.Add(host);
        var exe = Paths.Exe("e2e-app");
        Assert.True(File.Exists(exe), exe + " missing: run build.ps1 test-e2e");
        try
        {
            Directory.CreateDirectory(host.DataRoot);
            var ports = files.Select(_ => FreePort()).ToArray();
            var started = new Process[files.Length];
            Parallel.For(0, files.Length, i => started[i] = Start(exe, [.. BaseArgs(host, ports[i], false, null), files[i]]));
            host.Processes.AddRange(started);
            host.StartedUtc = DateTime.UtcNow;
            await host.WaitForPipeAsync();
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (host.Processes.Count(p => !p.HasExited) > 1 && DateTime.UtcNow < deadline) await Task.Delay(50);
            var alive = host.Processes.Where(p => !p.HasExited).ToList();
            Assert.Single(alive);
            host.Process = alive[0];
            host.CdpPort = ports[host.Processes.IndexOf(alive[0])];
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    // A second launch in the same scope (what Explorer does for the next double-click). Returns the client process.
    public Process StartClient(params string[] files)
    {
        var p = Start(Paths.Exe("e2e-app"), [.. BaseArgs(this, FreePort(), false, null), .. files]);
        Processes.Add(p);
        return p;
    }

    public static Process Start(string exe, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var p = Process.Start(psi)!;
        TestProcessJob.Add(p);   // killed with the test process, whatever ends it
        return p;
    }

    static readonly HashSet<int> s_givenPorts = [];

    // Tests run in parallel: a port is free when probed but bound later by WebView2, so a port is never handed out twice in a run.
    public static int FreePort()
    {
        while (true)
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            lock (s_givenPorts)
            {
                if (s_givenPorts.Add(port)) return port;
            }
        }
    }

    public string PipeName => $"VersoPDF.Test.{WindowsIdentity.GetCurrent().User!.Value}.{Scope}";

    async Task WaitForPipeAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if (Processes.All(p => p.HasExited)) Assert.Fail("VersoPDF exited early with code " + Processes[0].ExitCode);
            try
            {
                await GetStateAsync();
                _traces?.Answered();
                return;
            }
            catch (Exception e) when (e is TimeoutException or IOException or OperationCanceledException)
            {
                await Task.Delay(100);
            }
        }
        throw new TimeoutException("control pipe never became available");
    }

    // Control protocol: 4-byte little-endian length + UTF-8 JSON, one response per request.
    public async Task<JsonElement> CallAsync(string json)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15)); // an unresponsive app fails the test instead of hanging the run
        var ct = cts.Token;
        await using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
        await pipe.ConnectAsync(500, ct);
        var body = Encoding.UTF8.GetBytes(json);
        var frame = new byte[4 + body.Length];
        BitConverter.TryWriteBytes(frame, body.Length);
        body.CopyTo(frame, 4);
        await pipe.WriteAsync(frame, ct);
        await pipe.FlushAsync(ct);
        var len = new byte[4];
        await pipe.ReadExactlyAsync(len, ct);
        var resp = new byte[BitConverter.ToInt32(len)];
        await pipe.ReadExactlyAsync(resp, ct);
        using var doc = JsonDocument.Parse(resp);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean(), Encoding.UTF8.GetString(resp));
        return doc.RootElement.Clone();
    }

    public async Task<JsonElement> GetStateAsync()
    {
        var state = (await CallAsync("{\"v\":1,\"cmd\":\"getState\"}")).GetProperty("state");
        LastState = state;
        return state;
    }

    // Test-mode commands (names: open, nextTab, previousTab, activateTab, closeTab, closeWindow, minimizeWindow, setPlacement).
    public Task<JsonElement> CommandAsync(string name, object? args = null)
    {
        var d = new Dictionary<string, object?> { ["v"] = 1, ["cmd"] = "command", ["name"] = name };
        if (args != null) foreach (var p in args.GetType().GetProperties()) d[p.Name] = p.GetValue(args);
        return CallAsync(JsonSerializer.Serialize(d));
    }

    // Queues the answer for the next native dialog (a path, or "Cancel").
    public Task<JsonElement> AnswerNextPromptAsync(string answer) =>
        CallAsync(JsonSerializer.Serialize(new { v = 1, cmd = "answerNextPrompt", answer }));

    public async Task<JsonElement> WaitForStateAsync(Func<JsonElement, bool> predicate, string what, int timeoutMs = 20_000)
    {
        var sw = Stopwatch.StartNew();
        JsonElement s = default;
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            s = await GetStateAsync();
            if (predicate(s)) return s;
            await Task.Delay(50);
        }
        throw new TimeoutException($"timed out waiting for {what}. Last state: {s}");
    }

    public async Task<JsonElement> WaitForTabAsync(string state, int tabCount = 1, int timeoutMs = 30_000)
    {
        return await WaitForStateAsync(s =>
        {
            var tabs = s.GetProperty("tabs");
            return tabs.GetArrayLength() >= tabCount && tabs.EnumerateArray().All(t => t.GetProperty("state").GetString() == state);
        }, $"{tabCount} tab(s) in state '{state}'", timeoutMs);
    }

    public async Task<IPage> GetPageAsync(int timeoutMs = 20_000) => await GetPageByOriginAsync("https://versopdf-", timeoutMs);

    // Page whose URL starts with the given origin (a tab's "origin" from getState, or the generic prefix).
    public async Task<IPage> GetPageByOriginAsync(string origin, int timeoutMs = 20_000)
    {
        _pw ??= await Playwright.CreateAsync().WaitAsync(TimeSpan.FromSeconds(60));
        if (_browser == null)
        {
            var until = DateTime.UtcNow.AddSeconds(15); // the debugging port may not be listening yet
            while (true)
            {
                try
                {
                    _browser = await _pw.Chromium.ConnectOverCDPAsync($"http://127.0.0.1:{CdpPort}").WaitAsync(TimeSpan.FromSeconds(30));
                    break;
                }
                catch (PlaywrightException) when (DateTime.UtcNow < until)
                {
                    await Task.Delay(250);
                }
            }
        }
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            var page = _browser.Contexts.SelectMany(c => c.Pages).FirstOrDefault(p => p.Url.StartsWith(origin, StringComparison.Ordinal));
            if (page != null)
            {
                if (_traces != null && _listened.Add(page)) _traces.Listen(this, page);
                return page;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("no versopdf page found over CDP for " + origin);
    }

    // Drops the Playwright connection (crashed pages stay unusable) and connects again on next use.
    public async Task ReconnectAsync()
    {
        try
        {
            if (_browser != null) await _browser.CloseAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception e) when (e is PlaywrightException or TimeoutException) { }
        _browser = null;
    }

    // Waits until pdf.js has rendered a first canvas on page 1.
    public static async Task WaitFirstCanvasAsync(IPage page) =>
        await page.WaitForSelectorAsync("#viewer .page[data-page-number='1'] canvas", new() { State = WaitForSelectorState.Attached, Timeout = 30_000 });

    public async ValueTask DisposeAsync()
    {
        if (_traces != null) await _traces.CaptureLiveAsync(this, _browser);
        try
        {
            if (_browser != null) await _browser.CloseAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception e) when (e is PlaywrightException or TimeoutException) { }
        _pw?.Dispose();
        lock (s_live) s_live.Remove(this);
        var survivors = new List<Exception>();
        foreach (var p in Processes)
        {
            try
            {
                KillTree(p);
            }
            catch (TimeoutException e)
            {
                survivors.Add(e);   // reported after the rest is cleaned up
            }
            finally
            {
                p.Dispose();
            }
        }
        _traces?.Stopped(this);
        for (var i = 0; i < 10 && _ownsDataRoot; i++)
        {
            try
            {
                if (Directory.Exists(DataRoot)) Directory.Delete(DataRoot, true);
                break;
            }
            catch (IOException)
            {
                await Task.Delay(300);
            }
            catch (UnauthorizedAccessException)
            {
                await Task.Delay(300);
            }
        }
        if (survivors.Count > 0) throw new AggregateException("processes survived the kill", survivors);
    }

    public static void KillTree(Process? p)
    {
        try
        {
            if (p is { HasExited: false }) ProcessTree.Kill(p);
        }
        catch (InvalidOperationException) { }
    }
}
