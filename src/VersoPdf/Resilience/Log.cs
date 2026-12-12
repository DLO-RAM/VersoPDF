using System.Globalization;
using System.Text;

namespace VersoPdf.Resilience;

// Daily log files, 7 days kept, 5 MB cap per file, no dependency. Never logs document content.
public static class Log
{
    const long MaxFileBytes = 5 * 1024 * 1024;
    static readonly Lock s_lock = new();
    static string? s_dir;
    static readonly string s_home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static void Initialize(string directory)
    {
        s_dir = directory;
        string[] logs;
        try
        {
            Directory.CreateDirectory(directory);
            logs = Directory.GetFiles(directory, Product.LogFilePrefix + "*.log");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            s_dir = null;
            return;
        }
        // One aged log that cannot be removed (read-only, open elsewhere) is skipped; it does not stop logging.
        foreach (var f in logs)
        {
            try
            {
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-7)) File.Delete(f);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public static void Write(string line)
    {
        if (s_dir is null) return;
        var now = DateTime.Now;
        if (s_home.Length > 3) line = line.Replace(s_home, "~", StringComparison.OrdinalIgnoreCase); // no user name in the log
        var entry = string.Create(CultureInfo.InvariantCulture, $"{now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] {line}{Environment.NewLine}");
        lock (s_lock)
        {
            try
            {
                using var fs = new FileStream(Path.Combine(s_dir, $"{Product.LogFilePrefix}{now:yyyyMMdd}.log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length > MaxFileBytes) return;
                fs.Write(Encoding.UTF8.GetBytes(entry));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public static void Error(string context, Exception e) => Write(context + ": " + e);

    // Untrusted text (paths from other processes, qpdf output) in one bounded log line.
    public static string ForLog(string s) => new([.. (s.Length > 200 ? s[..200] : s).Select(c => char.IsControl(c) ? ' ' : c)]);
}
