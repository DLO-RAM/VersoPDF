using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using VersoPdf.Instance;
using Xunit;

namespace VersoPdf.Tests;

// U-SI-*. Requirement: F1 (never a second window). Real mutexes and pipes, one unique scope per test.
// Contract: RunAsync returns Primary only after the pipe server is listening (when ServerStartDelay is zero);
// the guard must hold the mutex on a dedicated thread (Mutex is thread-affine) and be disposable.
[Collection("cwd")]
public sealed class InstanceGuardTests : IDisposable
{
    readonly string _scope = Guid.NewGuid().ToString("N");
    readonly InstanceNames _names;
    readonly ConcurrentQueue<IReadOnlyList<string>> _received = new();
    readonly ConcurrentQueue<string> _log = new();
    readonly List<IDisposable> _handles = [];
    readonly TempDir _dir = new();

    public InstanceGuardTests() => _names = InstanceNames.ForCurrentProcess(_scope);

    public void Dispose()
    {
        foreach (var h in _handles) h.Dispose();
        _dir.Dispose();
    }

    InstanceOptions Options(Action<InstanceOptions>? tweak = null)
    {
        var o = new InstanceOptions { OnFiles = f => _received.Enqueue(f), Log = _log.Enqueue };
        tweak?.Invoke(o);
        return o;
    }

    async Task<InstanceResult> StartPrimaryAsync(Action<InstanceOptions>? tweak = null)
    {
        var r = await InstanceGuard.RunAsync(_names, [], Options(tweak), TestContext.Current.CancellationToken);
        Assert.Equal(InstanceRole.Primary, r.Role);
        if (r.Handle != null) _handles.Add(r.Handle);
        return r;
    }

    Task<InstanceResult> Client(IReadOnlyList<string> files, Action<InstanceOptions>? tweak = null) =>
        InstanceGuard.RunAsync(_names, files, Options(tweak), TestContext.Current.CancellationToken);

    static async Task WaitUntil(Func<bool> cond, int ms = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!cond() && sw.ElapsedMilliseconds < ms) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.True(cond(), "condition not met in time");
    }

    // Raw protocol helpers (F1): 4-byte little-endian length + UTF-8 JSON.
    static async Task<NamedPipeClientStream> RawConnect(string pipeName)
    {
        var c = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
        await c.ConnectAsync(2000, TestContext.Current.CancellationToken);
        return c;
    }

    static async Task<string?> ReadFrame(Stream s, int timeoutMs = 3000)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(timeoutMs);
        try
        {
            var len = new byte[4];
            await s.ReadExactlyAsync(len, cts.Token);
            var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(len)];
            await s.ReadExactlyAsync(body, cts.Token);
            return Encoding.UTF8.GetString(body);
        }
        catch (Exception e) when (e is EndOfStreamException or IOException or OperationCanceledException)
        {
            return null;
        }
    }

    static async Task WriteFrame(Stream s, string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        await WriteRaw(s, body.Length, body);
    }

    static async Task WriteRaw(Stream s, int declaredLength, byte[] body)
    {
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, declaredLength);
        body.CopyTo(frame, 4);
        try
        {
            await s.WriteAsync(frame, TestContext.Current.CancellationToken);
            await s.FlushAsync(TestContext.Current.CancellationToken);
        }
        catch (IOException) { /* server may already have dropped us */ }
    }

    static string FilesJson(params string[] files) => JsonSerializer.Serialize(new { v = 1, files });

    [Trait("Req", "F1")]
    [Fact] // U-SI-01
    public async Task U_SI_01_first_start_is_primary()
    {
        var r = await StartPrimaryAsync();
        Assert.NotNull(r.Handle);
    }

    [Trait("Req", "F1")]
    [Fact] // U-SI-02
    public async Task U_SI_02_second_start_forwards_files_exactly_and_exits_zero()
    {
        await StartPrimaryAsync();
        var files = new[]
        {
            @"C:\tmp dir\a file.pdf",
            "C:\\x\\\u00e9 \u6771\u4eac.pdf",
            "C:\\x\\quote\"inside.pdf",
            @"C:\" + new string('d', 150) + @"\" + new string('e', 150) + @"\long.pdf",
        };
        var r = await Client(files);
        Assert.Equal(InstanceRole.Forwarded, r.Role);
        Assert.Equal(0, r.ExitCode);
        Assert.Null(r.Handle);
        await WaitUntil(() => !_received.IsEmpty);
        Assert.Equal(files, _received.Single());
    }

    [Trait("Req", "F1")]
    [Fact] // U-SI-03
    public async Task U_SI_03_relative_path_is_resolved_against_the_clients_working_directory()
    {
        await StartPrimaryAsync();
        var r = await Client(["rel.pdf", @"sub\other.pdf"], o => o.WorkingDirectory = _dir.Path);
        Assert.Equal(InstanceRole.Forwarded, r.Role);
        await WaitUntil(() => !_received.IsEmpty);
        Assert.Equal([Path.Combine(_dir.Path, "rel.pdf"), Path.Combine(_dir.Path, "sub", "other.pdf")], _received.Single());
    }

    [Trait("Req", "F1")]
    [Fact] // U-SI-04
    public async Task U_SI_04_client_starting_before_the_server_exists_still_succeeds()
    {
        await StartPrimaryAsync(o => o.ServerStartDelay = TimeSpan.FromSeconds(1));
        var sw = Stopwatch.StartNew();
        var r = await Client([@"C:\x\late.pdf"]);
        Assert.Equal(InstanceRole.Forwarded, r.Role);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(8), sw.Elapsed.ToString());
        await WaitUntil(() => !_received.IsEmpty);
        Assert.Equal([@"C:\x\late.pdf"], _received.Single());
    }

    [Trait("Req", "F1")]
    [Fact] // U-SI-05 (in-process stand-in for 10 real processes)
    public async Task U_SI_05_ten_simultaneous_starters_give_one_primary_and_every_file_exactly_once()
    {
        var all = Enumerable.Range(0, 10).Select(i => $@"C:\burst\file{i}.pdf").ToArray();
        var results = await Task.WhenAll(all.Select(f => Task.Run(() =>
            InstanceGuard.RunAsync(_names, [f], Options(), TestContext.Current.CancellationToken), TestContext.Current.CancellationToken)));
        foreach (var r in results) if (r.Handle != null) _handles.Add(r.Handle);
        Assert.Single(results, r => r.Role == InstanceRole.Primary);
        Assert.Equal(9, results.Count(r => r.Role == InstanceRole.Forwarded));
        var primaryIndex = Array.FindIndex(results, r => r.Role == InstanceRole.Primary);
        await WaitUntil(() => _received.Sum(x => x.Count) == 9);
        var seen = _received.SelectMany(x => x).Append(all[primaryIndex]).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(all.Order(StringComparer.Ordinal).ToArray(), seen);
    }

    [Trait("Req", "F1")]
    [Fact] // U-SI-06
    public async Task U_SI_06_abandoned_mutex_is_taken_over_by_a_new_primary()
    {
        var t = new Thread(() =>
        {
            var m = new Mutex(false, _names.MutexName);
            m.WaitOne();
            // thread ends without releasing: the mutex becomes abandoned (previous primary died)
        });
        t.Start();
        t.Join();
        var r = await InstanceGuard.RunAsync(_names, [@"C:\x\mine.pdf"], Options(), TestContext.Current.CancellationToken);
        if (r.Handle != null) _handles.Add(r.Handle);
        Assert.Equal(InstanceRole.Primary, r.Role);
    }

    [Trait("Req", "F1")]
    [Fact] // U-SI-07 (deadline shortened from 10 s to 2 s through the options)
    public async Task U_SI_07_blocked_primary_makes_the_client_give_up_with_code_2_without_becoming_primary()
    {
        using var release = new ManualResetEventSlim();
        using var held = new ManualResetEventSlim();
        var holder = new Thread(() =>
        {
            using var m = new Mutex(false, _names.MutexName);
            m.WaitOne();
            held.Set();
            release.Wait();
            m.ReleaseMutex();
        });
        holder.Start();
        held.Wait(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource();
        var fake = Task.Run(async () =>
        {
            // accepts connections and never says anything
            var pipes = new List<NamedPipeServerStream>();
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var p = new NamedPipeServerStream(_names.PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    pipes.Add(p);
                    await p.WaitForConnectionAsync(cts.Token);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                foreach (var p in pipes) p.Dispose();
            }
        }, TestContext.Current.CancellationToken);
        try
        {
            var sw = Stopwatch.StartNew();
            var r = await Client([@"C:\x\a.pdf"], o => o.Deadline = TimeSpan.FromSeconds(2));
            Assert.Equal(InstanceRole.TimedOut, r.Role);
            Assert.Equal(2, r.ExitCode);
            Assert.Null(r.Handle);
            Assert.InRange(sw.Elapsed.TotalSeconds, 1.5, 8);
            Assert.NotEmpty(_log);
        }
        finally
        {
            cts.Cancel();
            release.Set();
            holder.Join();
            await fake;
        }
    }

    [Trait("Req", "F1")]
    [Fact] // U-SI-08
    public void U_SI_08_pipe_server_allows_only_the_current_user_and_not_network()
    {
        using var pipe = InstanceGuard.CreateServerStream(_names.PipeName + ".acl");
        var rules = pipe.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
        var me = WindowsIdentity.GetCurrent().User!;
        var network = new SecurityIdentifier(WellKnownSidType.NetworkSid, null);
        Assert.Contains(rules, r => r.AccessControlType == AccessControlType.Allow && r.IdentityReference.Equals(me));
        Assert.DoesNotContain(rules, r => r.AccessControlType == AccessControlType.Allow && !r.IdentityReference.Equals(me)
            && !r.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null))
            && !r.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)));
        Assert.DoesNotContain(rules, r => r.AccessControlType == AccessControlType.Allow && r.IdentityReference.Equals(network));
    }

    [Trait("Req", "F1")]
    [Fact] // U-SI-09
    public void U_SI_09_names_carry_sid_session_elevation_and_scope()
    {
        var sid = WindowsIdentity.GetCurrent().User!.Value;
        var session = Process.GetCurrentProcess().SessionId;
        var u = InstanceNames.Create(null, elevated: false);
        var a = InstanceNames.Create(null, elevated: true);
        Assert.StartsWith($@"Local\VersoPDF.{sid}.{session}.u", u.MutexName);
        Assert.StartsWith($@"Local\VersoPDF.{sid}.{session}.a", a.MutexName);
        Assert.StartsWith($"VersoPDF.{sid}.{session}.u", u.PipeName);
        Assert.StartsWith($"VersoPDF.{sid}.{session}.a", a.PipeName);
        Assert.DoesNotContain('\\', u.PipeName);
        Assert.NotEqual(u.MutexName, a.MutexName);
        Assert.NotEqual(u.PipeName, a.PipeName);
        var s1 = InstanceNames.Create("scope-one", elevated: false);
        var s2 = InstanceNames.Create("scope-two", elevated: false);
        Assert.Contains("scope-one", s1.MutexName);
        Assert.Contains("scope-one", s1.PipeName);
        Assert.NotEqual(s1.MutexName, s2.MutexName);
        Assert.NotEqual(s1.MutexName, u.MutexName);
        Assert.Equal(InstanceNames.Create(null, false), InstanceNames.Create(null, false));
    }

    [Trait("Req", "F1")]
    [Fact] // U-SI-10
    public async Task U_SI_10_malformed_frames_are_refused_and_the_server_keeps_working()
    {
        await StartPrimaryAsync();
        var tooMany = FilesJson(Enumerable.Range(0, 101).Select(i => $@"C:\x\{i}.pdf").ToArray());
        var bad = new List<Func<Stream, Task>>
        {
            s => WriteRaw(s, 70_000, new byte[100]),                                  // declared > 64 KiB
            s => WriteFrame(s, "{this is not json"),
            s => WriteFrame(s, "{\"v\":2,\"files\":[\"C:\\\\x\\\\a.pdf\"]}"),
            s => WriteFrame(s, "{\"v\":1}"),
            s => WriteFrame(s, tooMany),
            s => WriteFrame(s, "{\"v\":1,\"files\":[\"relative.pdf\"]}"),
            s => WriteFrame(s, "[1,2,3]"),
        };
        foreach (var send in bad)
        {
            await using var c = await RawConnect(_names.PipeName);
            await ReadFrame(c);                       // hello
            await send(c);
            var reply = await ReadFrame(c, 1500);
            if (reply != null)
            {
                using var d = JsonDocument.Parse(reply);
                Assert.False(d.RootElement.TryGetProperty("ok", out var ok) && ok.GetBoolean(), reply);
            }
        }
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Empty(_received);
        var r = await Client([@"C:\x\fine.pdf"]);
        Assert.Equal(InstanceRole.Forwarded, r.Role);
        await WaitUntil(() => !_received.IsEmpty);
        Assert.Equal([@"C:\x\fine.pdf"], _received.Single());
    }

    [Trait("Req", "F1")]
    [Fact] // U-SI-10 boundary: exactly 100 files is allowed
    public async Task U_SI_10_one_hundred_files_are_accepted()
    {
        await StartPrimaryAsync();
        var files = Enumerable.Range(0, 100).Select(i => $@"C:\x\{i}.pdf").ToArray();
        await using var c = await RawConnect(_names.PipeName);
        await ReadFrame(c);
        await WriteFrame(c, FilesJson(files));
        var reply = await ReadFrame(c);
        Assert.NotNull(reply);
        await WaitUntil(() => !_received.IsEmpty);
        Assert.Equal(files, _received.Single());
    }

    [Trait("Req", "F1")]
    [Fact] // U-SI-11
    public async Task U_SI_11_silent_client_is_cut_off_and_the_server_stays_available()
    {
        await StartPrimaryAsync(o => o.ServerReadTimeout = TimeSpan.FromSeconds(1));
        await using (var silent = await RawConnect(_names.PipeName))
        {
            Assert.NotNull(await ReadFrame(silent));  // hello
            var sw = Stopwatch.StartNew();
            Assert.Null(await ReadFrame(silent, 5000)); // server closes: EOF or broken pipe, not a frame
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(4), sw.Elapsed.ToString());
        }
        var r = await Client([@"C:\x\after.pdf"]);
        Assert.Equal(InstanceRole.Forwarded, r.Role);
    }

    [Trait("Req", "F1")]
    [Fact] // U-SI-12
    public async Task U_SI_12_fifty_successive_clients_are_all_served()
    {
        await StartPrimaryAsync();
        for (var i = 0; i < 50; i++)
        {
            var r = await Client([$@"C:\seq\{i}.pdf"]);
            Assert.Equal(InstanceRole.Forwarded, r.Role);
        }
        await WaitUntil(() => _received.Count == 50, 10_000);
        Assert.Equal(Enumerable.Range(0, 50).Select(i => $@"C:\seq\{i}.pdf").Order(StringComparer.Ordinal),
            _received.Select(x => Assert.Single(x)).Order(StringComparer.Ordinal));
    }

    [Trait("Req", "F1")]
    [Fact] // U-SI-13
    public async Task U_SI_13_empty_file_list_is_a_plain_activation()
    {
        await StartPrimaryAsync();
        var r = await Client([]);
        Assert.Equal(InstanceRole.Forwarded, r.Role);
        Assert.Equal(0, r.ExitCode);
        await WaitUntil(() => !_received.IsEmpty);
        Assert.Empty(_received.Single());
    }

    [Trait("Req", "S4")]
    [Fact] // U-SI-14: options smuggled through the pipe are never interpreted; a rooted path that looks like one stays a path
    public async Task U_SI_14_option_like_entries_are_refused_and_logged_but_a_rooted_path_is_forwarded()
    {
        await StartPrimaryAsync();
        await using var c = await RawConnect(_names.PipeName);
        await ReadFrame(c);
        await WriteFrame(c, FilesJson("--test-mode", "--cdp-port=9222", "--instance-scope=x", @"C:\x\--test-mode.pdf"));
        Assert.NotNull(await ReadFrame(c));
        await WaitUntil(() => !_received.IsEmpty);
        Assert.Equal([@"C:\x\--test-mode.pdf"], _received.Single());
        var log = string.Join("\n", _log);
        foreach (var refused in new[] { "--test-mode", "--cdp-port=9222", "--instance-scope=x" }) Assert.Contains(refused, log);
    }

    [Trait("Req", "F1")]
    [Fact] // many files / huge frames: the client splits into several frames, nothing is lost
    public async Task U_SI_15_more_than_100_files_and_over_64_KiB_are_all_delivered()
    {
        await StartPrimaryAsync();
        var many = Enumerable.Range(0, 250).Select(i => $@"C:\many\f{i}.pdf").ToArray();
        var huge = Enumerable.Range(0, 6).Select(i => @"C:\" + new string((char)('a' + i), 20_000) + ".pdf").ToArray();
        foreach (var batch in new[] { many, huge })
        {
            Assert.Equal(InstanceRole.Forwarded, (await Client(batch)).Role);
            await WaitUntil(() => _received.SelectMany(x => x).Intersect(batch).Count() == batch.Length, 10_000);
        }
        Assert.All(_received, f => Assert.True(f.Count <= InstanceGuard.MaxFiles));
        Assert.Equal(many.Length + huge.Length, _received.Sum(f => f.Count));
    }

    [Trait("Req", "F1")]
    [Fact] // a refused frame is answered with ok:false at once
    public async Task U_SI_16_malformed_frame_gets_an_immediate_ok_false()
    {
        await StartPrimaryAsync();
        await using var c = await RawConnect(_names.PipeName);
        await ReadFrame(c);
        await WriteFrame(c, "{this is not json");
        var reply = await ReadFrame(c, 2000);
        Assert.NotNull(reply);
        using var d = JsonDocument.Parse(reply!);
        Assert.False(d.RootElement.GetProperty("ok").GetBoolean());
    }

    [Trait("Req", "F1")]
    [Fact] // a primary that answers ok:false is a definitive answer: the client stops, it does not retry until the deadline
    public async Task U_SI_17_client_does_not_retry_after_a_definitive_refusal()
    {
        using var release = new ManualResetEventSlim();
        using var held = new ManualResetEventSlim();
        var holder = new Thread(() =>
        {
            using var m = new Mutex(false, _names.MutexName);
            m.WaitOne();
            held.Set();
            release.Wait();
            m.ReleaseMutex();
        });
        holder.Start();
        held.Wait(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource();
        var fake = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    await using var p = new NamedPipeServerStream(_names.PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await p.WaitForConnectionAsync(cts.Token);
                    await WriteFrame(p, "{\"v\":1,\"pid\":1}");
                    await ReadFrame(p, 2000);
                    await WriteFrame(p, "{\"v\":1,\"ok\":false}");
                    await Task.Delay(100, cts.Token);
                }
            }
            catch (OperationCanceledException) { }
        }, TestContext.Current.CancellationToken);
        try
        {
            var sw = Stopwatch.StartNew();
            var r = await Client([@"C:\x\a.pdf"], o => o.Deadline = TimeSpan.FromSeconds(10));
            Assert.NotEqual(InstanceRole.Primary, r.Role);
            Assert.NotEqual(InstanceRole.Forwarded, r.Role);
            Assert.NotEqual(0, r.ExitCode);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(4), sw.Elapsed.ToString());
        }
        finally
        {
            cts.Cancel();
            release.Set();
            holder.Join();
            await fake;
        }
    }

    [Trait("Req", "F1")]
    [Fact] // U-SI-18: a pipe this user may not open (squatted by another account) is not ours: no path is sent, own window at once
    public async Task U_SI_18_pipe_that_denies_the_current_user_gives_a_standalone_window_without_waiting_for_the_deadline()
    {
        using var release = new ManualResetEventSlim();
        using var held = new ManualResetEventSlim();
        var holder = new Thread(() =>
        {
            using var m = new Mutex(false, _names.MutexName);
            m.WaitOne();
            held.Set();
            release.Wait();
            m.ReleaseMutex();
        });
        holder.Start();
        held.Wait(TestContext.Current.CancellationToken);
        var me = WindowsIdentity.GetCurrent().User!;
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(me, PipeAccessRights.FullControl, AccessControlType.Deny));
        using var squatter = NamedPipeServerStreamAcl.Create(_names.PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 0, 0, security);
        try
        {
            var sw = Stopwatch.StartNew();
            var r = await Client([@"C:\x\a.pdf"], o => o.Deadline = TimeSpan.FromSeconds(10));
            Assert.Equal(InstanceRole.Primary, r.Role);
            Assert.Equal(0, r.ExitCode);
            Assert.Null(r.Handle);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(4), sw.Elapsed.ToString());
        }
        finally
        {
            release.Set();
            holder.Join();
        }
    }
}
