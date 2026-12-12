using VersoPdf.Testing;

namespace VersoPdf.Tests;

internal static class RepoPaths
{
    public static readonly string Root = Repo.Root;
    public static string Fixture(string name) => Path.Combine(Root, "tests", "fixtures", name);
    public static string Combine(params string[] parts) => Path.Combine([Root, .. parts]);
}

// Unique temp directory removed on dispose.
internal sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "versopdf-tests-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

// Registry test roots: Product.TestRegistryRoot + a GUID per test class instance. Test classes run in parallel, so each one
// deletes only its own root, then the shared parent if it is left empty (a parent with subkeys is never deleted).
internal static class TestRegistry
{
    static readonly string s_parent = Product.TestRegistryRoot.TrimEnd('\\');

    public static void DeleteRoot(string root)
    {
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
        try
        {
            using (var parent = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(s_parent))
                if (parent is null || parent.SubKeyCount > 0 || parent.ValueCount > 0) return;
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(s_parent, throwOnMissingSubKey: false);
        }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or IOException)
        {
            // Another class created its root meanwhile: the parent stays.
        }
    }
}
