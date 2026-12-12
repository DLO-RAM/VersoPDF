namespace VersoPdf.Startup;

// Move of the data of the previous product name (Product.LegacyName, up to 0.5.x). Remove with Product.LegacyName in a later version.
// Production only. Decided per item, at every start: an item moves when its source exists and its destination does not, so a failed
// move is retried at the next start. Moves, never copies (signature images are sensitive); never overwrites; an error is reported and
// the app starts anyway. Concurrent first launches: the rename is atomic and never replaces; a racer sees it fail (logged) or, if it
// opened the source before the winner renamed it, renames the already moved item to its own name (a no-op Windows reports as success).
public static class LegacyMigration
{
    const string SignaturesFolder = "signatures";
    const string SettingsFile = "settings.json";

    // roaming = %APPDATA%, local = %LOCALAPPDATA%. Returns the lines to log (the log does not exist yet when this runs).
    public static IReadOnlyList<string> Run(string roaming, string local)
    {
        var lines = new List<string>();
        Migrate(lines, Path.Combine(roaming, Product.LegacyName, SignaturesFolder), Path.Combine(roaming, Product.Name, SignaturesFolder), isDirectory: true);
        // Settings only (positions, preferences, recent files); the old WebView2 data and logs stay where they are.
        Migrate(lines, Path.Combine(local, Product.LegacyName, SettingsFile), Path.Combine(local, Product.Name, SettingsFile), isDirectory: false);
        return lines;
    }

    static void Migrate(List<string> lines, string source, string target, bool isDirectory)
    {
        var item = Path.GetFileName(target);
        try
        {
            if (!(isDirectory ? Directory.Exists(source) : File.Exists(source))) return;
            if (Path.Exists(target)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            // Both fail if the target appeared meanwhile or the source is gone (another process won the race).
            if (isDirectory)
                Directory.Move(source, target);
            else
                File.Move(source, target, overwrite: false);
            lines.Add("migrated " + item + " from the previous product folder");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            lines.Add($"migration of {item} failed: {e.GetType().Name} 0x{e.HResult:X8}");
        }
    }
}
