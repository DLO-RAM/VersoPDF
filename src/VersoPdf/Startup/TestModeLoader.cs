using System.Runtime.Loader;

namespace VersoPdf.Startup;

// Loads the test-mode assembly (Product.TestModeAssemblyFile) only if "--test-mode" is an exact argument of this process AND the DLL sits beside the exe.
public static class TestModeLoader
{
    public static readonly string AssemblyFile = Product.TestModeAssemblyFile;
    static readonly string ExtensionType = Product.TestModeExtensionType;

    // commandLineArgs: Environment.GetCommandLineArgs() (index 0 is the program).
    public static ITestModeExtension? TryLoad(string[] commandLineArgs, string exeDirectory, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(commandLineArgs);
        ArgumentNullException.ThrowIfNull(log);
        var args = commandLineArgs.Skip(1).ToArray();
        if (!args.Contains("--" + CommandLine.TestMode, StringComparer.Ordinal)) return null;
        var dll = Path.Combine(Path.GetFullPath(exeDirectory), AssemblyFile);
        if (!File.Exists(dll))
        {
            log("test mode ignored: " + AssemblyFile + " is not beside the exe");
            return null;
        }
        // Own load context: never probed from the current directory or PATH; the app itself resolves to the default context.
        var context = new AssemblyLoadContext(Path.GetFileNameWithoutExtension(AssemblyFile));
        using var stream = File.OpenRead(dll);
        var type = context.LoadFromStream(stream).GetType(ExtensionType, throwOnError: true)!;
        var ext = (ITestModeExtension)Activator.CreateInstance(type)!;
        ext.Initialize(CommandLine.Parse(args));
        log("test mode enabled from " + dll);
        return ext;
    }
}
