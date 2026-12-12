namespace VersoPdf;

// Single source of truth for the product name and every identifier derived from it.
// Directory.Build.props (ProductName) holds the same name for the build; a unit test checks that they agree.
public static class Product
{
    public const string Name = "VersoPDF";

    // Name used up to 0.5.x. Only the migration and the registry cleanup use it; remove them and this constant in a later version.
    public const string LegacyName = "PdfReader";

    // Lower case, for host names, file prefixes and suffixes.
    public static readonly string Id = Name.ToLowerInvariant();

    public static string ProgIdOf(string name) => name + ".Document";

    public static string ExeNameOf(string name) => name + ".exe";

    // HKCU\Software\<name>: the Capabilities key lives below it.
    public static string SoftwareKeyOf(string name) => @"Software\" + name;

    public static readonly string ProgId = ProgIdOf(Name);
    public static readonly string ExeName = ExeNameOf(Name);
    public static readonly string SoftwareKey = SoftwareKeyOf(Name);

    // Registry roots accepted in test mode (only below this prefix; never a real key).
    public static readonly string TestRegistryRoot = @"Software\" + Name + @".Tests\";

    // %LOCALAPPDATA%\<name>: settings, WebView2 data, logs. %APPDATA%\<name>: signature images.
    public static readonly string LocalDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name);
    public static readonly string RoamingDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Name);

    // Single instance (F1): mutex and pipe names start with these; the test-mode pipe has its own prefix.
    public static readonly string MutexPrefix = @"Local\" + Name + ".";
    public static readonly string PipePrefix = Name + ".";
    public static readonly string TestPipePrefix = Name + ".Test.";

    // Per-tab origin host: <prefix><slot or random hex>.invalid.
    public static readonly string OriginHostPrefix = Id + "-";

    public static readonly string LogFilePrefix = Id + "-";

    // Temporary and backup files of the safe writer, next to the saved document.
    public static readonly string TempFileSuffix = "." + Id + "-tmp";
    public static readonly string BackupFileSuffix = "." + Id + "-bak";

    // Embedded icon (LogicalName in the csproj is "$(RootNamespace).app.ico").
    public static readonly string IconResource = typeof(Product).Namespace + ".app.ico";

    // Test-mode assembly and its extension type, loaded only with --test-mode.
    public static readonly string TestModeAssemblyFile = Name + ".TestMode.dll";
    public static readonly string TestModeExtensionType = typeof(Product).Namespace + ".TestMode.TestModeExtension";
}
