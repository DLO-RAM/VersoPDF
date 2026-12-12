using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Playwright;
using VersoPdf.Testing;
using Xunit;
using Xunit.Sdk;
using Xunit.v3;

[assembly: VersoPdf.E2E.KeepFailureTraces]

namespace VersoPdf.E2E;

// Runs after every test, when xunit knows its result.
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class KeepFailureTracesAttribute : BeforeAfterTestAttribute
{
    public override void After(MethodInfo methodUnderTest, IXunitTest test) => FailureTraces.End(test);
}

// What a failed test leaves in artifacts\e2e-failures\<test>\: the app's log, settings, last state and page, and the small files of
// the test. The hosts and folders are gone before the result is known, so their traces are held in memory until then.
// Harness only: nothing here throws into a test, waits without a bound, or changes when the app stops and folders go.
internal sealed class FailureTraces
{
    const int MaxFileBytes = 1 << 20;
    const int MaxFolderFiles = 40;
    const int MaxConsoleLines = 500;
    static readonly TimeSpan PageBound = TimeSpan.FromSeconds(3);
    static readonly TimeSpan RecentFailure = TimeSpan.FromSeconds(10);
    static readonly ConcurrentDictionary<string, FailureTraces> s_tests = new();
    static readonly HashSet<string> s_ended = [];
    static readonly Lock s_currentLock = new();

    readonly Lock _lock = new();
    readonly Dictionary<string, byte[]> _files = [];
    readonly List<AppHost> _live = [];
    readonly Dictionary<AppHost, StringBuilder> _console = [];
    int _apps;
    int _folders;
    long _lastFailure = long.MinValue / 2;

    // A failing assertion or wait passes here before the app is disposed: only then is the page asked for a picture.
    static FailureTraces() => AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
    {
        var type = e.Exception.GetType();
        if (e.Exception is not (TimeoutException or PlaywrightException) && type.Namespace?.StartsWith("Xunit", StringComparison.Ordinal) != true) return;
        if (TestContext.Current.Test?.UniqueID is { } id && s_tests.TryGetValue(id, out var traces)) traces._lastFailure = Environment.TickCount64;
    };

    // The traces of the running test; null outside a test, and in what is left running of a test that has ended.
    public static FailureTraces? Current
    {
        get
        {
            try
            {
                if (TestContext.Current.Test is not { } test) return null;
                FailureTraces? traces;
                lock (s_currentLock)
                {
                    if (s_ended.Contains(test.UniqueID)) return null;
                    if (s_tests.TryGetValue(test.UniqueID, out traces)) return traces;
                    traces = s_tests[test.UniqueID] = new FailureTraces();
                }
                // A test stopped by its timeout never reaches End: its token is cancelled instead, its apps still running.
                TestContext.Current.CancellationToken.Register(() => End(test, ["stopped by its timeout, or with the run"], []));
                return traces;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    // The app just started answers: the waits that failed until then are not a failure of the test.
    public void Answered() => _lastFailure = long.MinValue / 2;

    public void Started(AppHost app)
    {
        lock (_lock) _live.Add(app);
    }

    public void Listen(AppHost app, IPage page)
    {
        StringBuilder lines;
        lock (_lock)
        {
            if (!_console.TryGetValue(app, out lines!)) _console[app] = lines = new StringBuilder();
        }
        var count = 0;
        void Add(string line)
        {
            lock (_lock)
            {
                if (count++ < MaxConsoleLines) lines.AppendLine($"{DateTime.Now:HH:mm:ss.fff} {line}");
            }
        }
        try
        {
            page.Console += (_, m) => Add($"[{m.Type}] {m.Text}");
            page.PageError += (_, error) => Add("[page error] " + error);
        }
        catch (Exception) { }
    }

    // Before the app is stopped: whether it still runs and, only when the test has just failed, what it shows.
    public async Task CaptureLiveAsync(AppHost app, IBrowser? browser)
    {
        RecordProcesses(app);
        if (Environment.TickCount64 - _lastFailure > RecentFailure.TotalMilliseconds) return;
        var prefix = Prefix(app);
        try
        {
            var state = await app.GetStateAsync().WaitAsync(PageBound);
            Add(prefix + "state-at-the-end.json", Pretty(state));
        }
        catch (Exception) { }
        List<IPage> pages = [];
        try
        {
            pages = browser?.Contexts.SelectMany(c => c.Pages).Take(3).ToList() ?? [];
        }
        catch (Exception) { }
        for (var i = 0; i < pages.Count; i++)
        {
            try
            {
                var view = await pages[i].EvaluateAsync<string>(PageView).WaitAsync(PageBound);
                Add($"{prefix}page{i + 1}.json", Encoding.UTF8.GetBytes(view));
                var picture = await pages[i].ScreenshotAsync(new() { Timeout = (float)PageBound.TotalMilliseconds }).WaitAsync(PageBound);
                Add($"{prefix}page{i + 1}.png", picture);
            }
            catch (Exception) { }
        }
    }

    const string PageView = """
        () => {
            const app = window.PDFViewerApplication;
            const active = document.activeElement;
            return JSON.stringify({
                url: location.href, visibility: document.visibilityState, focused: document.hasFocus(),
                size: [innerWidth, innerHeight], html: { ...document.documentElement.dataset },
                active: active && `${active.tagName}#${active.id}.${active.className}`,
                page: app?.page, pages: app?.pagesCount, scale: app?.pdfViewer?.currentScale, scaleValue: app?.pdfViewer?.currentScaleValue,
                scrollTop: app?.pdfViewer?.container?.scrollTop, editorMode: app?.pdfViewer?.annotationEditorMode,
                layers: [...document.querySelectorAll(".annotationEditorLayer")].map(l => l.className),
                editors: [...document.querySelectorAll(".annotationEditorLayer > [id]")].map(e => `${e.id} ${e.className}: ${e.innerText}`),
            }, null, 2);
        }
        """;

    // Running or exited, and the exit code: the first time only, before the app is stopped with its test.
    void RecordProcesses(AppHost app)
    {
        try
        {
            var name = Prefix(app) + "process.txt";
            lock (_lock)
            {
                if (_files.ContainsKey(name)) return;
            }
            var lines = new StringBuilder();
            foreach (var p in app.Processes.ToArray())
                lines.AppendLine(p.HasExited ? $"process {p.Id}: exited at {p.ExitTime:HH:mm:ss.fff} with code {p.ExitCode} (0x{p.ExitCode:x8})" : $"process {p.Id}: running");
            Add(name, Encoding.UTF8.GetBytes($"at {DateTime.Now:HH:mm:ss.fff}, before the test stopped it:\n{lines}"));
        }
        catch (Exception) { }
    }

    // Once the app is stopped, before its data root goes.
    public void Stopped(AppHost app)
    {
        lock (_lock)
        {
            if (!_live.Remove(app)) return;
        }
        Capture(app);
    }

    void Capture(AppHost app)
    {
        RecordProcesses(app);
        var prefix = Prefix(app);
        try
        {
            if (app.LastState is { } state) Add($"{prefix}last-state.json", Pretty(state));
            lock (_lock)
            {
                if (_console.TryGetValue(app, out var lines) && lines.Length > 0) _files[prefix + "console.txt"] = Encoding.UTF8.GetBytes(lines.ToString());
            }
            AddFile(prefix + "settings.json", Path.Combine(app.DataRoot, "settings.json"));
            var logs = Path.Combine(app.DataRoot, "logs");
            if (!Directory.Exists(logs)) return;
            foreach (var log in Directory.GetFiles(logs, "*.log")) AddFile(prefix + Path.GetFileName(log), log);
        }
        catch (Exception) { }
    }

    // The test's own folder (its documents), before it goes; a large file is only named.
    public void Folder(string dir)
    {
        try
        {
            var name = "files" + Interlocked.Increment(ref _folders);
            foreach (var path in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Take(MaxFolderFiles))
                AddFile(Path.Combine(name, Path.GetRelativePath(dir, path)), path);
        }
        catch (Exception) { }
    }

    void AddFile(string name, string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > MaxFileBytes)
            {
                Add(name + ".too-large.txt", Encoding.UTF8.GetBytes($"{file.Length} bytes"));
                return;
            }
            var bytes = new byte[file.Length];
            file.ReadExactly(bytes);
            Add(name, bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    void Add(string name, byte[] content)
    {
        lock (_lock) _files[name] = content;
    }

    readonly Dictionary<AppHost, string> _prefixes = [];

    string Prefix(AppHost app)
    {
        lock (_lock)
        {
            if (!_prefixes.TryGetValue(app, out var prefix)) _prefixes[app] = prefix = $"app{++_apps}-";
            return prefix;
        }
    }

    static byte[] Pretty(JsonElement state) => JsonSerializer.SerializeToUtf8Bytes(state, s_indented);

    static readonly JsonSerializerOptions s_indented = new() { WriteIndented = true };

    // After a success everything is dropped; after a failure it is written, replacing the test's previous traces.
    public static void End(ITest test)
    {
        try
        {
            if (TestContext.Current.TestState is { Result: TestResult.Failed } failed)
                End(test, failed.ExceptionMessages ?? [], failed.ExceptionStackTraces ?? []);
            else
                Remove(test);
        }
        catch (Exception) { }
    }

    static FailureTraces? Remove(ITest test)
    {
        lock (s_currentLock)
        {
            s_ended.Add(test.UniqueID);
            return s_tests.TryRemove(test.UniqueID, out var traces) ? traces : null;
        }
    }

    static void End(ITest test, string[] messages, string?[] stacks)
    {
        if (Remove(test) is not { } traces) return;
        try
        {
            AppHost[] live;
            lock (traces._lock)
            {
                live = [.. traces._live];
                traces._live.Clear();
            }
            foreach (var app in live) traces.Capture(app);
            traces.Write(test, messages, stacks);
        }
        catch (Exception) { }
    }

    void Write(ITest test, string[] messages, string?[] stacks)
    {
        var dir = Path.Combine(Repo.Root, "artifacts", "e2e-failures", FolderName(test.TestDisplayName));
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        var report = new StringBuilder().AppendLine(test.TestDisplayName).AppendLine($"failed on {DateTime.Now:yyyy-MM-dd HH:mm:ss}").AppendLine();
        foreach (var message in messages) report.AppendLine(message);
        foreach (var stack in stacks) report.AppendLine().AppendLine(stack);
        File.WriteAllText(Path.Combine(dir, "failure.txt"), report.ToString());
        lock (_lock)
        {
            foreach (var (name, content) in _files)
            {
                var path = Path.Combine(dir, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, content);
            }
        }
    }
    // The display name ends with the method's, or with a theory's arguments: the end tells tests apart.
    static string FolderName(string displayName)
    {
        const string Prefix = "VersoPdf.E2E.";
        var name = displayName.StartsWith(Prefix, StringComparison.Ordinal) ? displayName[Prefix.Length..] : displayName;
        var safe = new string([.. name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '_')]);
        if (safe.Length <= 100) return safe;
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(displayName)))[..8];
        return safe[..90].TrimEnd('.') + "_" + hash;
    }
}
