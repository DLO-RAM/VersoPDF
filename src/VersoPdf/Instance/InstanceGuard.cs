using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace VersoPdf.Instance;

// Refused: the primary answered a definitive ok:false (malformed request); the client stops at once.
public enum InstanceRole { Primary, Forwarded, TimedOut, Refused }

// Handle: non-null for the primary; disposing it stops the pipe server, then releases the mutex.
public sealed record InstanceResult(InstanceRole Role, int ExitCode, IDisposable? Handle);

public sealed class InstanceOptions
{
    // Receives forwarded files (always answered ok) unless AcceptFiles is set.
    public Action<IReadOnlyList<string>> OnFiles { get; set; } = _ => { };
    // When set, decides the answer: false (window closing, UI hung) makes the client retry, and possibly become primary.
    public Func<IReadOnlyList<string>, bool>? AcceptFiles { get; set; }
    public Action<string> Log { get; set; } = _ => { };
    public string? WorkingDirectory { get; set; }
    public TimeSpan ServerStartDelay { get; set; } = TimeSpan.Zero;
    public TimeSpan Deadline { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan ServerReadTimeout { get; set; } = TimeSpan.FromSeconds(5);
    // Wait between attempts to create the pipe server; must honour the token (replaced by tests).
    public Func<TimeSpan, CancellationToken, Task> PipeRetryDelay { get; set; } = Task.Delay;
}

// Named mutex = authority, named pipe = channel (F1). The pipe carries only rooted file paths, never options.
public static partial class InstanceGuard
{
    public const int MaxFrameBytes = 64 * 1024;
    public const int MaxFiles = 100;
    public const int MaxPathLength = 32_767;
    const int MaxServerInstances = 4;

    public static async Task<InstanceResult> RunAsync(InstanceNames names, IReadOnlyList<string> files, InstanceOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(options);
        var batches = Batches(Resolve(files, options), options.Log);
        var sent = 0;
        var clock = Stopwatch.StartNew();
        while (true)
        {
            if (MutexHolder.TryAcquire(names.MutexName) is { } holder)
            {
                var server = new PipeServer(names.PipeName, options, holder);
                if (options.ServerStartDelay > TimeSpan.Zero)
                    _ = Task.Delay(options.ServerStartDelay, CancellationToken.None).ContinueWith(_ => server.StartAsync(), TaskScheduler.Default).Unwrap();
                else
                    await server.StartAsync().ConfigureAwait(false);
                return new InstanceResult(InstanceRole.Primary, 0, server);
            }
            // Batches already delivered are not sent again after a retry.
            while (sent < batches.Count && options.Deadline - clock.Elapsed is var remaining && remaining > TimeSpan.Zero)
            {
                var answer = await TryForwardAsync(names.PipeName, batches[sent], options, remaining, ct).ConfigureAwait(false);
                if (answer == Answer.Refused) return new InstanceResult(InstanceRole.Refused, 1, null);
                // Someone else serves the pipe: no path is sent; this process opens its own window, without the instance roles.
                if (answer == Answer.Untrusted) return new InstanceResult(InstanceRole.Primary, 0, null);
                if (answer == Answer.Retry) break;
                sent++;
            }
            if (sent == batches.Count) return new InstanceResult(InstanceRole.Forwarded, 0, null);
            if (clock.Elapsed >= options.Deadline)
            {
                options.Log("single instance: the running instance did not answer in time; giving up");
                return new InstanceResult(InstanceRole.TimedOut, 2, null);
            }
            await Task.Delay(Random.Shared.Next(50, 151), ct).ConfigureAwait(false);
        }
    }

    // Current user only; NETWORK explicitly denied (F1).
    public static NamedPipeServerStream CreateServerStream(string pipeName) => CreateServerStream(pipeName, PipeOptions.None);

    static NamedPipeServerStream CreateServerStream(string pipeName, PipeOptions extra)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, MaxServerInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | extra, 0, 0, security);
    }

    // Client side: paths are made absolute against this process's working directory before being sent.
    static List<string> Resolve(IReadOnlyList<string> files, InstanceOptions options)
    {
        var baseDir = options.WorkingDirectory ?? Environment.CurrentDirectory;
        var list = new List<string>();
        foreach (var f in files)
        {
            try
            {
                list.Add(Path.GetFullPath(f, baseDir));
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException)
            {
                options.Log("single instance: unusable path skipped (" + e.GetType().Name + ")");
            }
        }
        return list;
    }

    // Frames of at most MaxFiles paths and MaxFrameBytes bytes; an empty list is one (activation-only) frame.
    static List<List<string>> Batches(List<string> files, Action<string> log)
    {
        const int Overhead = 64;
        var batches = new List<List<string>> { new() };
        var bytes = Overhead;
        foreach (var f in files)
        {
            var size = JsonSerializer.SerializeToUtf8Bytes(f).Length + 1;
            if (size + Overhead > MaxFrameBytes)
            {
                log("single instance: path too long to forward, skipped");
                continue;
            }
            if (batches[^1].Count == MaxFiles || bytes + size > MaxFrameBytes)
            {
                batches.Add([]);
                bytes = Overhead;
            }
            batches[^1].Add(f);
            bytes += size;
        }
        return batches;
    }

    enum Answer { Delivered, Retry, Refused, Untrusted }

    static async Task<Answer> TryForwardAsync(string pipeName, List<string> files, InstanceOptions options, TimeSpan remaining, CancellationToken ct)
    {
        await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
        try
        {
            await client.ConnectAsync((int)Math.Min(500, remaining.TotalMilliseconds), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is TimeoutException or IOException)
        {
            return Answer.Retry;
        }
        catch (UnauthorizedAccessException)
        {
            // Our pipe always admits the current user: a denial means another account holds the name.
            options.Log("single instance: the pipe is not owned by the current user; nothing forwarded, own window");
            return Answer.Untrusted;
        }
        if (!ServerTrusted(client, out var serverPid, options.Log)) return Answer.Untrusted;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(Math.Min(4000, Math.Max(1, remaining.TotalMilliseconds))));
        try
        {
            using (var hello = JsonDocument.Parse(await ReadFrameAsync(client, timeout.Token).ConfigureAwait(false) ?? throw new IOException("no hello")))
                if (hello.RootElement.TryGetProperty("pid", out var pid) && pid.TryGetInt32(out var p) && p == serverPid) _ = AllowSetForegroundWindow(p);
            await WriteFrameAsync(client, JsonSerializer.SerializeToUtf8Bytes(new { v = 1, files }), timeout.Token).ConfigureAwait(false);
            var reply = await ReadFrameAsync(client, timeout.Token).ConfigureAwait(false) ?? throw new IOException("no reply");
            using var doc = JsonDocument.Parse(reply);
            var root = doc.RootElement;
            if (root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True) return Answer.Delivered;
            if (root.TryGetProperty("retry", out var retry) && retry.ValueKind == JsonValueKind.True)
            {
                options.Log("single instance: the running instance is closing or busy; retrying");
                return Answer.Retry;
            }
            options.Log("single instance: the running instance refused the request");
            return Answer.Refused;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or JsonException)
        {
            if (ct.IsCancellationRequested) throw;
            options.Log("single instance: exchange failed (" + e.GetType().Name + "); retrying");
            return Answer.Retry;
        }
    }

    static async Task<byte[]?> ReadFrameAsync(Stream s, CancellationToken ct)
    {
        var len = new byte[4];
        await s.ReadExactlyAsync(len, ct).ConfigureAwait(false);
        var size = BinaryPrimitives.ReadInt32LittleEndian(len);
        if (size is <= 0 or > MaxFrameBytes) return null;
        var body = new byte[size];
        await s.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        return body;
    }

    static async Task WriteFrameAsync(Stream s, byte[] body, CancellationToken ct)
    {
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        await s.WriteAsync(frame, ct).ConfigureAwait(false);
        await s.FlushAsync(ct).ConfigureAwait(false);
    }

    // Validates {"v":1,"files":[rooted paths]} (F1). Entries that are not fully qualified paths are refused and logged.
    internal static List<string>? ParseFiles(byte[] body, Action<string> log)
    {
        try
        {
            using var doc = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 4 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version != 1
                || !root.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array || files.GetArrayLength() > MaxFiles)
                return null;
            var valid = new List<string>();
            foreach (var f in files.EnumerateArray())
            {
                var s = f.ValueKind == JsonValueKind.String ? f.GetString() ?? "" : "";
                if (s.Length is > 0 and <= MaxPathLength && !s.Contains('\0', StringComparison.Ordinal) && Path.IsPathFullyQualified(s))
                    valid.Add(s);
                else
                    log("single instance: refused entry (not a rooted path): " + Resilience.Log.ForLog(s));
            }
            return files.GetArrayLength() > 0 && valid.Count == 0 ? null : valid;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Client-supplied text in the log: bounded, one line.

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientProcessId(SafeHandle pipe, out uint processId);

    // An elevated primary only takes files from elevated clients (the pipe ACL alone admits the same user at medium IL).
    // The pipe name proves nothing: the server must be this same executable, at an integrity level not below ours (F1).
    static bool ServerTrusted(NamedPipeClientStream pipe, out int serverPid, Action<string> log)
    {
        serverPid = GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid) ? (int)pid : 0;
        var (path, integrity) = serverPid == 0 ? (null, -1) : ProcessToken.Describe(serverPid);
        if (path is not null && string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)
            && integrity >= ProcessToken.Describe(Environment.ProcessId).Integrity) return true;
        log("single instance: the pipe is served by another program (process " + serverPid + "); nothing forwarded, own window");
        return false;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(SafeHandle pipe, out uint processId);

    static bool ClientAllowed(NamedPipeServerStream pipe, Action<string> log)
    {
        if (!Environment.IsPrivilegedProcess) return true;
        try
        {
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid)) return false;
            var elevated = ProcessToken.IsElevated((int)pid);
            if (!elevated) log("single instance: non-elevated client refused by the elevated instance");
            return elevated;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    // Holds the mutex on its own thread (a Mutex is owned by the thread that acquired it).
    sealed class MutexHolder : IDisposable
    {
        readonly ManualResetEventSlim _release = new();

        public static MutexHolder? TryAcquire(string name)
        {
            var holder = new MutexHolder();
            var acquired = new TaskCompletionSource<bool>();
            var thread = new Thread(() =>
            {
                Mutex? mutex = null;
                var owned = false;
                try
                {
                    mutex = new Mutex(false, name);
                    try
                    {
                        owned = mutex.WaitOne(0);
                    }
                    catch (AbandonedMutexException)
                    {
                        owned = true;
                    } // the previous primary died: the mutex is now ours
                }
                catch (Exception e) when (e is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException) { }
                acquired.SetResult(owned);
                if (owned)
                {
                    holder._release.Wait();
                    mutex!.ReleaseMutex();
                }
                mutex?.Dispose();
            }) { IsBackground = true, Name = Product.Name + " instance mutex" };
            thread.Start();
            return acquired.Task.Result ? holder : null;
        }

        public void Dispose() => _release.Set();
    }

    sealed class PipeServer(string pipeName, InstanceOptions options, MutexHolder holder) : IDisposable
    {
        static readonly TimeSpan StopWait = TimeSpan.FromSeconds(2);
        static readonly TimeSpan FirstRetryDelay = TimeSpan.FromMilliseconds(50);
        static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(5);
        const int ForegroundAttempts = 8; // about 6 s of retries before StartAsync returns
        readonly CancellationTokenSource _stop = new();
        readonly ConcurrentDictionary<Task, byte> _serving = new();
        readonly TaskCompletionSource _foregroundDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task _starting = Task.CompletedTask;
        Task _acceptLoop = Task.CompletedTask;
        int _disposed;

        // Returns once the first instance exists (clients can connect) or after ForegroundAttempts failures; in the
        // second case the same loop keeps trying in the background, so the primary never runs pipe-less silently.
        public Task StartAsync()
        {
            _starting = CreateFirstInstanceAsync(); // the first attempt runs synchronously
            return _foregroundDone.Task;
        }

        // One loop: the backoff doubles up to MaxRetryDelay and never restarts; Dispose ends it at once.
        async Task CreateFirstInstanceAsync()
        {
            var delay = FirstRetryDelay;
            try
            {
                for (var attempt = 1; !_stop.IsCancellationRequested; attempt++)
                {
                    try
                    {
                        var first = CreateServerStream(pipeName, PipeOptions.FirstPipeInstance);
                        if (_stop.IsCancellationRequested)
                        {
                            first.Dispose();
                            return;
                        }
                        _acceptLoop = Task.Run(() => AcceptLoopAsync(first));
                        if (attempt > 1) options.Log($"single instance: pipe server started after {attempt} attempts");
                        return;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        if (attempt == 1) options.Log("single instance: cannot create the pipe server (" + e.GetType().Name + "); retrying");
                        if (attempt == ForegroundAttempts)
                        {
                            options.Log($"single instance: still no pipe server; retrying every {MaxRetryDelay.TotalSeconds} s in the background");
                            _foregroundDone.TrySetResult();
                        }
                    }
                    try
                    {
                        await options.PipeRetryDelay(delay, _stop.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxRetryDelay.Ticks));
                }
            }
            catch (Exception e)
            {
                // Not a failure to retry: the primary goes on without the pipe, and says so.
                options.Log("single instance: pipe server stopped by an unexpected error (" + e.GetType().Name + "); running without it");
            }
            finally
            {
                _foregroundDone.TrySetResult();
            }
        }

        async Task AcceptLoopAsync(NamedPipeServerStream? next)
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    try
                    {
                        next ??= CreateServerStream(pipeName);
                        await next.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                        var connected = next;
                        next = null;
                        var serve = Task.Run(() => ServeAsync(connected));
                        _serving.TryAdd(serve, 0);
                        _ = serve.ContinueWith(t => _serving.TryRemove(t, out _), TaskScheduler.Default);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        next?.Dispose();
                        next = null;
                        await Task.Delay(50).ConfigureAwait(false); // all instances busy: wait for one to finish
                    }
                }
            }
            finally
            {
                next?.Dispose();
            }
        }

        async Task ServeAsync(NamedPipeServerStream pipe)
        {
            await using var _ = pipe;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            timeout.CancelAfter(options.ServerReadTimeout);
            try
            {
                if (!ClientAllowed(pipe, options.Log)) return;
                await WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(new { v = 1, pid = Environment.ProcessId }), timeout.Token).ConfigureAwait(false);
                var body = await ReadFrameAsync(pipe, timeout.Token).ConfigureAwait(false);
                var files = body is null ? null : ParseFiles(body, options.Log);
                if (files is null) options.Log("single instance: malformed request refused");
                // ok:false = definitive (malformed); ok:false + retry = closing or not answering: the client tries again, maybe as primary.
                byte[] reply = files is null ? JsonSerializer.SerializeToUtf8Bytes(new { v = 1, ok = false })
                    : !_stop.IsCancellationRequested && Deliver(files) ? JsonSerializer.SerializeToUtf8Bytes(new { v = 1, ok = true })
                    : JsonSerializer.SerializeToUtf8Bytes(new { v = 1, ok = false, retry = true });
                await WriteFrameAsync(pipe, reply, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or EndOfStreamException or ObjectDisposedException) { }
        }

        bool Deliver(IReadOnlyList<string> files)
        {
            if (options.AcceptFiles is { } accept) return accept(files);
            options.OnFiles(files);
            return true;
        }

        // Pipe first (no client can be accepted any more), then the mutex: a later launch then becomes primary.
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _stop.Cancel();
            // Waits without throwing: a task that failed does not skip the waits after it.
            Task.WhenAny(_starting).Wait(StopWait); // after it, _acceptLoop no longer changes
            Task.WhenAny(Task.WhenAll([_acceptLoop, .. _serving.Keys])).Wait(StopWait);
            holder.Dispose();
        }
    }
}
