using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using VersoPdf.Instance;
using Xunit;

namespace VersoPdf.Tests;

// U-SI-19, U-SI-20. Requirement: F1. The primary whose pipe server cannot be created (the name is held by another server)
// keeps trying with one capped backoff, logs a bounded number of lines, and stops trying as soon as it is disposed.
// The waits between attempts go through InstanceOptions.PipeRetryDelay, so no test depends on timing.
public sealed class InstanceGuardPipeRetryTests : IDisposable
{
    readonly InstanceNames _names = InstanceNames.ForCurrentProcess(Guid.NewGuid().ToString("N"));
    readonly ConcurrentQueue<string> _log = new();
    readonly List<IDisposable> _handles = [];

    public void Dispose()
    {
        foreach (var h in _handles) h.Dispose();
    }

    NamedPipeServerStream Squat() =>
        new(_names.PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

    [Trait("Req", "F1")]
    [Fact] // U-SI-19: the backoff doubles from 50 ms to 5 s and stays there (never back to 50 ms); the server starts once the name is free
    public async Task U_SI_19_pipe_server_retries_with_one_capped_backoff_and_starts_when_the_name_is_free()
    {
        var squatter = Squat();
        var delays = new ConcurrentQueue<TimeSpan>();
        const int FreeAfter = 20;
        var options = new InstanceOptions
        {
            Log = _log.Enqueue,
            PipeRetryDelay = async (d, ct) =>
            {
                delays.Enqueue(d);
                if (delays.Count == FreeAfter) squatter.Dispose();
                await Task.Delay(1, ct);
            },
        };
        try
        {
            var primary = await InstanceGuard.RunAsync(_names, [], options, TestContext.Current.CancellationToken);
            Assert.Equal(InstanceRole.Primary, primary.Role);
            Assert.NotNull(primary.Handle);
            _handles.Add(primary.Handle);

            var started = Stopwatch.StartNew();
            while (!_log.Any(l => l.Contains("pipe server started", StringComparison.Ordinal)) && started.Elapsed < TimeSpan.FromSeconds(10))
                await Task.Delay(20, TestContext.Current.CancellationToken);
            Assert.Contains(_log, l => l.Contains($"pipe server started after {FreeAfter + 1} attempts", StringComparison.Ordinal));

            var expected = new List<TimeSpan>();
            for (var d = TimeSpan.FromMilliseconds(50); expected.Count < FreeAfter; d = TimeSpan.FromTicks(Math.Min(d.Ticks * 2, TimeSpan.FromSeconds(5).Ticks)))
                expected.Add(d);
            Assert.Equal(expected, delays.ToList());
            Assert.Single(_log, l => l.Contains("cannot create the pipe server", StringComparison.Ordinal));
            Assert.True(_log.Count <= 3, string.Join(" | ", _log));

            var client = await InstanceGuard.RunAsync(_names, [@"C:\x\a.pdf"], new InstanceOptions { Log = _log.Enqueue },
                TestContext.Current.CancellationToken);
            Assert.Equal(InstanceRole.Forwarded, client.Role);
        }
        finally
        {
            squatter.Dispose();
        }
    }

    [Trait("Req", "F1")]
    [Fact] // U-SI-20: disposing the primary cancels the wait between attempts at once, and no pipe server is created afterwards
    public async Task U_SI_20_disposing_the_primary_stops_the_pipe_server_retries_at_once()
    {
        using var squatter = Squat();
        var waiting = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var options = new InstanceOptions
        {
            Log = _log.Enqueue,
            PipeRetryDelay = (d, ct) =>
            {
                // The foreground attempts pass at once; from then on the wait lasts until cancelled.
                if (Interlocked.Increment(ref calls) < 8) return Task.CompletedTask;
                waiting.TrySetResult(ct);
                return Task.Delay(Timeout.InfiniteTimeSpan, ct);
            },
        };
        var primary = await InstanceGuard.RunAsync(_names, [], options, TestContext.Current.CancellationToken);
        Assert.Equal(InstanceRole.Primary, primary.Role);
        Assert.NotNull(primary.Handle);
        var token = await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var callsBefore = Volatile.Read(ref calls);

        var sw = Stopwatch.StartNew();
        primary.Handle.Dispose();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"Dispose waited {sw.Elapsed} for the retry loop");
        Assert.True(token.IsCancellationRequested, "the wait between attempts was not given the stop token");

        squatter.Dispose();
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(callsBefore, Volatile.Read(ref calls));
        using var mine = new NamedPipeServerStream(_names.PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance); // the disposed primary took no instance
    }

    [Trait("Req", "F1")]
    [Fact] // U-SI-21: an unexpected failure while starting the pipe server is logged (never pipe-less silently), and Dispose still completes
    public async Task U_SI_21_an_unexpected_failure_of_the_pipe_server_start_is_logged_and_dispose_completes()
    {
        using var squatter = Squat();
        var options = new InstanceOptions
        {
            Log = _log.Enqueue,
            PipeRetryDelay = (_, _) => throw new InvalidOperationException("test: unexpected failure"),
        };
        var primary = await InstanceGuard.RunAsync(_names, [], options, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal(InstanceRole.Primary, primary.Role);
        Assert.NotNull(primary.Handle);
        Assert.Contains(_log, l => l.Contains(nameof(InvalidOperationException), StringComparison.Ordinal));

        var sw = Stopwatch.StartNew();
        primary.Handle.Dispose();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"Dispose took {sw.Elapsed}");
        using var mutexFree = new Mutex(false, _names.MutexName, out _);
        Assert.True(mutexFree.WaitOne(TimeSpan.FromSeconds(5)), "the mutex was not released by Dispose");
        mutexFree.ReleaseMutex();
    }
}
