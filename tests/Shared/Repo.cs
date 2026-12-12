using System.Reflection;

namespace VersoPdf.Testing;

// The repository root, given by the build: AssemblyMetadata "RepoRoot", set in each test project from Directory.Build.props.
internal static class Repo
{
    public static readonly string Root = ReadRoot();

    // mutool, test oracle only: restored by build.ps1 test / test-e2e from deps.json, never shipped.
    public static readonly string MutoolExe = Path.Combine(Root, "artifacts", "mutool", "mutool.exe");

    static string ReadRoot()
    {
        var root = typeof(Repo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().SingleOrDefault(a => a.Key == "RepoRoot")?.Value;
        if (string.IsNullOrEmpty(root) || !File.Exists(Path.Combine(root, "VersoPdf.slnx")))
            throw new InvalidOperationException($"RepoRoot metadata missing or wrong ('{root}'): see the test project file");
        return root;
    }
}
