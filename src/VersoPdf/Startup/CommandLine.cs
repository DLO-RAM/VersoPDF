namespace VersoPdf.Startup;

// Splits arguments into known options (exact "--name" or "--name=value") and files (F1).
public sealed record CommandLine(IReadOnlyDictionary<string, string> Options, IReadOnlyList<string> Files, IReadOnlyList<string> UnknownOptions)
{
    public const string TestMode = "test-mode";
    public const string CdpPort = "cdp-port";
    public const string InstanceScope = "instance-scope";
    public const string DataRoot = "data-root";
    public const string RegistryRoot = "registry-root";
    public const string ProductionSettings = "production-settings";
    public const string TestVisible = "test-visible";
    public const string QpdfDir = "qpdf-dir";

    static readonly HashSet<string> s_known = new(StringComparer.Ordinal) { TestMode, CdpPort, InstanceScope, DataRoot, RegistryRoot, ProductionSettings, TestVisible, QpdfDir };

    public static CommandLine Parse(IEnumerable<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var files = new List<string>();
        var unknown = new List<string>();
        foreach (var a in args)
        {
            if (!a.StartsWith("--", StringComparison.Ordinal))
            {
                files.Add(a);
                continue;
            }
            var eq = a.IndexOf('=', StringComparison.Ordinal);
            var name = eq < 0 ? a[2..] : a[2..eq];
            if (s_known.Contains(name))
                options[name] = eq < 0 ? "" : a[(eq + 1)..];
            else
                unknown.Add(a);
        }
        return new CommandLine(options, files, unknown);
    }
}
