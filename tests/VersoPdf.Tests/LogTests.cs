using VersoPdf.Resilience;
using Xunit;

namespace VersoPdf.Tests;

// The application log: daily files, 7 days kept. The log is where S6 names a backup that stays behind (U-SW-14),
// so one old file that cannot be removed must not switch logging off for the whole run.
[Collection(LogFolder.Name)]
public sealed class LogTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Trait("Req", "S6")]
    [Theory] // U-LOG-01: an aged log that cannot be deleted is skipped; the other aged logs are cleaned and today's log is written
    [InlineData("readOnly")]
    [InlineData("locked")]
    public void U_LOG_01_an_old_log_that_cannot_be_deleted_does_not_disable_logging(string obstacle)
    {
        var logs = Path.Combine(_dir.Path, "logs");
        Directory.CreateDirectory(logs);
        var stuck = Path.Combine(logs, Product.LogFilePrefix + "20000101.log");
        var deletable = Path.Combine(logs, Product.LogFilePrefix + "20000102.log");
        var old = DateTime.UtcNow.AddDays(-30);
        foreach (var f in new[] { stuck, deletable })
        {
            File.WriteAllText(f, "old\n");
            File.SetLastWriteTimeUtc(f, old);
        }
        FileStream? holder = null;
        if (obstacle == "readOnly")
            File.SetAttributes(stuck, FileAttributes.ReadOnly);
        else
            holder = new FileStream(stuck, FileMode.Open, FileAccess.Read, FileShare.Read); // no FileShare.Delete
        var marker = "log-test-" + Guid.NewGuid().ToString("N");
        try
        {
            using (LogFolder.Redirect(logs))
                Log.Write(marker);
        }
        finally
        {
            holder?.Dispose();
            File.SetAttributes(stuck, FileAttributes.Normal);
        }
        var written = Directory.GetFiles(logs)
            .Where(f => !string.Equals(f, stuck, StringComparison.OrdinalIgnoreCase))
            .Any(f => File.ReadAllText(f).Contains(marker, StringComparison.Ordinal));
        Assert.True(written, "nothing was logged after the cleanup met an undeletable file");
        Assert.False(File.Exists(deletable), "an aged log that can be deleted is still there");
    }
}
