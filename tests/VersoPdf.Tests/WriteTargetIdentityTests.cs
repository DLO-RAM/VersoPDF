using System.Diagnostics;
using VersoPdf.Documents;
using Xunit;

namespace VersoPdf.Tests;

// U-F5-02, U-F5-03: the identities read when a write target is checked against the open tabs (F5, write targets rule).
// A file on a share that does not answer must not hold the save: the reads run in parallel within one time limit, and an
// identity that is not read in time is unknown (null): the checks by path and by the identity read at open still apply.
// The reader is replaced, so no test depends on a real network share.
public sealed class WriteTargetIdentityTests
{
    const string Target = @"C:\docs\target.pdf";
    const string Dead = @"\\offline\share\dead.pdf";

    static FileIdentity Id(string path) => new(7, (ulong)(path.Length * 1000 + path[^5]));

    [Trait("Req", "F5")]
    [Fact] // U-F5-02: a tab's file that does not answer does not hold the check beyond the limit; the other identities are read
    public async Task U_F5_02_an_identity_that_does_not_arrive_in_time_is_unknown_and_does_not_hold_the_others()
    {
        using var gate = new ManualResetEventSlim();
        FileIdentity? Read(string path)
        {
            if (path == Dead) gate.Wait(TimeSpan.FromSeconds(15));
            return Id(path);
        }
        string[] paths = [@"C:\docs\a.pdf", Dead, @"C:\docs\bb.pdf"];
        try
        {
            var clock = Stopwatch.StartNew();
            var (target, current) = await FileIdentity.OfAllAsync(Target, paths, TimeSpan.FromMilliseconds(500), Read)
                .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"the check waited {clock.Elapsed} for a file that does not answer");
            Assert.Equal(Id(Target), target);
            Assert.Equal(3, current.Length);
            Assert.Equal(Id(paths[0]), current[0]);
            Assert.Null(current[1]);
            Assert.Equal(Id(paths[2]), current[2]);
        }
        finally
        {
            gate.Set();
        }
    }

    [Trait("Req", "F5")]
    [Fact] // U-F5-03: the identities are read in parallel: no read waits for another to end
    public async Task U_F5_03_the_identities_are_read_in_parallel()
    {
        string[] paths = [@"C:\docs\a.pdf", @"C:\docs\bb.pdf", @"C:\docs\ccc.pdf", @"C:\docs\dddd.pdf"];
        // The target is read first. Each path read returns only once every path read has started: a sequential reader never gets there.
        using var started = new CountdownEvent(paths.Length);
        FileIdentity? Read(string path)
        {
            if (path == Target) return Id(path);
            started.Signal();
            return started.Wait(TimeSpan.FromSeconds(10)) ? Id(path) : null;
        }
        var (target, current) = await FileIdentity.OfAllAsync(Target, paths, TimeSpan.FromSeconds(8), Read)
            .WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        Assert.Equal(Id(Target), target);
        Assert.Equal(paths.Select(p => (FileIdentity?)Id(p)), current);
    }

    [Trait("Req", "F5")]
    [Fact] // U-F5-04: a target without identity (a new file) cannot be a tab's file by identity: no tab's file is opened for it
    public async Task U_F5_04_a_target_without_identity_reads_no_tab_file()
    {
        var reads = new System.Collections.Concurrent.ConcurrentQueue<string>();
        FileIdentity? Read(string path)
        {
            reads.Enqueue(path);
            return path == Target ? null : Id(path);
        }
        string[] paths = [@"C:\docs\a.pdf", @"C:\docs\bb.pdf"];
        var (target, current) = await FileIdentity.OfAllAsync(Target, paths, TimeSpan.FromSeconds(2), Read)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Null(target);
        Assert.All(current, Assert.Null);
        Assert.Equal([Target], reads);
    }
}
