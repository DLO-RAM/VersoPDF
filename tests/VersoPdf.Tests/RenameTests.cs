using System.Reflection;
using System.Xml.Linq;
using Microsoft.Win32;
using VersoPdf.Registration;
using VersoPdf.Startup;
using Xunit;

namespace VersoPdf.Tests;

// Rename to VersoPDF: one source of truth, and the migration from the previous name (Product.LegacyName).
public class ProductNameTests
{
    [Fact] // MSBuild ProductName, the app assembly and Product.Name must never drift apart
    public void Product_name_equals_the_app_assembly_name()
    {
        Assert.Equal(Product.Name, typeof(Product).Assembly.GetName().Name);
        var product = typeof(Product).Assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product;
        Assert.Equal(Product.Name, product);
    }

    [Fact]
    public void Product_name_equals_ProductName_in_Directory_Build_props()
    {
        var props = XDocument.Load(RepoPaths.Combine("Directory.Build.props"));
        Assert.Equal(Product.Name, props.Descendants("ProductName").Single().Value);
    }

    [Fact]
    public void Derived_identifiers_come_from_the_name()
    {
        Assert.Equal("versopdf", Product.Id);
        Assert.Equal("VersoPDF.exe", Product.ExeName);
        Assert.Equal("VersoPDF.Document", Product.ProgId);
        Assert.StartsWith(Product.Name, Product.MutexPrefix.Replace(@"Local\", ""), StringComparison.Ordinal);
        Assert.Equal("PdfReader", Product.LegacyName);
    }
}

public sealed class LegacyMigrationTests : IDisposable
{
    readonly TempDir _temp = new();
    string Roaming => Path.Combine(_temp.Path, "roaming");
    string Local => Path.Combine(_temp.Path, "local");

    public void Dispose() => _temp.Dispose();

    string OldSignatures => Path.Combine(Roaming, Product.LegacyName, "signatures");
    string NewSignatures => Path.Combine(Roaming, Product.Name, "signatures");
    string OldSettings => Path.Combine(Local, Product.LegacyName, "settings.json");
    string NewSettings => Path.Combine(Local, Product.Name, "settings.json");

    void WriteOld()
    {
        Directory.CreateDirectory(OldSignatures);
        File.WriteAllText(Path.Combine(OldSignatures, "sig.png"), "old-signature");
        Directory.CreateDirectory(Path.Combine(Local, Product.LegacyName, "logs"));
        File.WriteAllText(OldSettings, "{\"old\":true}");
        File.WriteAllText(Path.Combine(Local, Product.LegacyName, "logs", "x.log"), "log");
    }

    [Fact]
    public void Only_the_old_folders_exist_signatures_and_settings_are_moved()
    {
        WriteOld();
        var lines = LegacyMigration.Run(Roaming, Local);
        Assert.Equal("old-signature", File.ReadAllText(Path.Combine(NewSignatures, "sig.png")));
        Assert.Equal("{\"old\":true}", File.ReadAllText(NewSettings));
        Assert.False(Directory.Exists(OldSignatures)); // moved, not copied
        Assert.False(File.Exists(OldSettings));
        Assert.True(File.Exists(Path.Combine(Local, Product.LegacyName, "logs", "x.log"))); // old logs (and WebView2 data) stay
        Assert.Equal(2, lines.Count);
        Assert.All(lines, l => Assert.StartsWith("migrated ", l));
    }

    [Fact]
    public void Both_exist_nothing_is_touched_and_nothing_is_overwritten()
    {
        WriteOld();
        Directory.CreateDirectory(NewSignatures);
        File.WriteAllText(Path.Combine(NewSignatures, "sig.png"), "new-signature");
        Directory.CreateDirectory(Path.Combine(Local, Product.Name));
        File.WriteAllText(NewSettings, "{\"new\":true}");
        var lines = LegacyMigration.Run(Roaming, Local);
        Assert.Empty(lines);
        Assert.Equal("new-signature", File.ReadAllText(Path.Combine(NewSignatures, "sig.png")));
        Assert.Equal("{\"new\":true}", File.ReadAllText(NewSettings));
        Assert.Equal("old-signature", File.ReadAllText(Path.Combine(OldSignatures, "sig.png")));
        Assert.True(File.Exists(OldSettings));
    }

    [Fact]
    public void Only_the_new_folders_exist_nothing_happens()
    {
        Directory.CreateDirectory(NewSignatures);
        Directory.CreateDirectory(Path.Combine(Local, Product.Name));
        File.WriteAllText(NewSettings, "{}");
        Assert.Empty(LegacyMigration.Run(Roaming, Local));
        Assert.Equal("{}", File.ReadAllText(NewSettings));
    }

    [Fact]
    public void Neither_exists_nothing_is_created()
    {
        Assert.Empty(LegacyMigration.Run(Roaming, Local));
        Assert.False(Directory.Exists(Path.Combine(Roaming, Product.Name)));
        Assert.False(Directory.Exists(Path.Combine(Local, Product.Name)));
    }

    [Fact]
    public void Old_folder_without_the_items_creates_no_new_folder()
    {
        Directory.CreateDirectory(Path.Combine(Roaming, Product.LegacyName));
        Directory.CreateDirectory(Path.Combine(Local, Product.LegacyName, "logs"));
        Assert.Empty(LegacyMigration.Run(Roaming, Local));
        Assert.False(Directory.Exists(Path.Combine(Roaming, Product.Name)));
        Assert.False(Directory.Exists(Path.Combine(Local, Product.Name)));
    }

    [Fact]
    public void A_move_failure_is_reported_leaves_the_data_in_place_and_does_not_throw()
    {
        WriteOld();
        // An open handle without delete sharing inside the folder makes the rename fail.
        using var lockedFile = new FileStream(Path.Combine(OldSignatures, "sig.png"), FileMode.Open, FileAccess.Read, FileShare.None);
        var lines = LegacyMigration.Run(Roaming, Local);
        Assert.Contains(lines, l => l.StartsWith("migration of signatures failed", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(OldSignatures, "sig.png")));
        Assert.False(Directory.Exists(NewSignatures)); // nothing at the destination, so the next start tries again
        Assert.True(File.Exists(NewSettings)); // the other item is independent
    }

    [Fact]
    public void A_failed_signatures_move_is_retried_at_the_next_start()
    {
        WriteOld();
        using (new FileStream(Path.Combine(OldSignatures, "sig.png"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Contains(LegacyMigration.Run(Roaming, Local), l => l.StartsWith("migration of signatures failed", StringComparison.Ordinal));
        var lines = LegacyMigration.Run(Roaming, Local);
        Assert.Equal(["migrated signatures from the previous product folder"], lines);
        Assert.Equal("old-signature", File.ReadAllText(Path.Combine(NewSignatures, "sig.png")));
        Assert.False(Directory.Exists(OldSignatures));
    }

    [Fact]
    public void A_settings_move_failure_is_reported_and_retried_although_the_new_local_folder_exists()
    {
        WriteOld();
        using (new FileStream(OldSettings, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var failed = LegacyMigration.Run(Roaming, Local);
            Assert.Contains(failed, l => l.StartsWith("migration of settings.json failed", StringComparison.Ordinal));
            Assert.True(File.Exists(Path.Combine(NewSignatures, "sig.png"))); // the other item is independent
        }
        Assert.True(File.Exists(OldSettings));
        Assert.False(File.Exists(NewSettings));
        Directory.CreateDirectory(Path.Combine(Local, Product.Name, "logs")); // what the log does right after a failed start
        var lines = LegacyMigration.Run(Roaming, Local);
        Assert.Equal(["migrated settings.json from the previous product folder"], lines);
        Assert.Equal("{\"old\":true}", File.ReadAllText(NewSettings));
        Assert.False(File.Exists(OldSettings));
    }

    [Fact]
    public void A_second_start_has_nothing_left_to_migrate()
    {
        WriteOld();
        Assert.Equal(2, LegacyMigration.Run(Roaming, Local).Count);
        Assert.Empty(LegacyMigration.Run(Roaming, Local));
    }

    // Several racers may each report "migrated": one that opened the source before the winner renamed it renames the same object to
    // the name it already has, which Windows treats as success. What matters: moved once, nothing lost, nothing overwritten, no throw.
    [Fact]
    public void Concurrent_first_starts_move_each_item_once_and_never_throw()
    {
        WriteOld();
        var all = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.For(0, 8, _ =>
        {
            foreach (var line in LegacyMigration.Run(Roaming, Local)) all.Add(line);
        });
        Assert.Contains("migrated signatures from the previous product folder", all);
        Assert.Contains("migrated settings.json from the previous product folder", all);
        Assert.Equal(["sig.png"], Directory.GetFiles(NewSignatures).Select(Path.GetFileName));
        Assert.All(all, l => Assert.True(l.StartsWith("migrated ", StringComparison.Ordinal) || l.Contains(" failed: ", StringComparison.Ordinal), l));
        Assert.Equal("old-signature", File.ReadAllText(Path.Combine(NewSignatures, "sig.png")));
        Assert.Equal("{\"old\":true}", File.ReadAllText(NewSettings));
        Assert.False(Directory.Exists(OldSignatures));
        Assert.False(File.Exists(OldSettings));
    }
}

// A registry written the way 0.5.x did it (Product.LegacyName), on a test root: Register and Unregister remove exactly those keys,
// and only when they are clearly ours.
public sealed class LegacyRegistryCleanupTests : IDisposable
{
    readonly string _root = @"Software\VersoPDF.Tests\" + Guid.NewGuid().ToString("N");
    const string Exe = @"C:\Apps\VersoPDF\VersoPDF.exe";
    const string LegacyExe = @"C:\Users\u\Apps\PdfReader\PdfReader.exe";

    public void Dispose() => TestRegistry.DeleteRoot(_root);

    void Set(string key, string? name, string value)
    {
        using var k = Registry.CurrentUser.CreateSubKey(_root + @"\" + key);
        k.SetValue(name, value);
    }

    bool Exists(string key)
    {
        using var k = Registry.CurrentUser.OpenSubKey(_root + @"\" + key);
        return k is not null;
    }

    object? Get(string key, string? name)
    {
        using var k = Registry.CurrentUser.OpenSubKey(_root + @"\" + key);
        return k?.GetValue(name);
    }

    // Exactly what 0.5.x wrote (Register with the path of PdfReader.exe); exe: the command of a foreign program using the same ProgId.
    void WriteLegacy(string exe = LegacyExe)
    {
        Set(@"Software\Classes\PdfReader.Document", null, "PDF Document");
        Set(@"Software\Classes\PdfReader.Document\DefaultIcon", null, $"\"{exe}\",0");
        Set(@"Software\Classes\PdfReader.Document\shell\open\command", null, $"\"{exe}\" \"%1\"");
        Set(@"Software\Classes\.pdf\OpenWithProgids", "PdfReader.Document", "");
        Set(@"Software\Classes\Applications\PdfReader.exe\SupportedTypes", ".pdf", "");
        Set(@"Software\PdfReader\Capabilities", "ApplicationName", "PDF Reader");
        Set(@"Software\PdfReader\Capabilities", "ApplicationDescription", "d");
        Set(@"Software\PdfReader\Capabilities\FileAssociations", ".pdf", "PdfReader.Document");
        Set(@"Software\RegisteredApplications", "PdfReader", @"Software\PdfReader\Capabilities");
    }

    // Foreign entries next to the legacy ones: they must survive.
    void WriteForeign()
    {
        Set(@"Software\Classes\.pdf\OpenWithProgids", "Foreign.App", "");
        Set(@"Software\RegisteredApplications", "Other", @"Software\Other\Capabilities");
        Set(@"Software\Classes\Applications\PdfReader.exe\SupportedTypes", ".txt", ""); // not ours: keeps the shared parents
        Set(@"Software\PdfReaderOther", "k", "v"); // a sibling key that only starts with the legacy name
    }

    void AssertLegacyGone()
    {
        Assert.False(Exists(@"Software\Classes\PdfReader.Document"));
        Assert.Null(Get(@"Software\Classes\.pdf\OpenWithProgids", "PdfReader.Document"));
        Assert.Null(Get(@"Software\Classes\Applications\PdfReader.exe\SupportedTypes", ".pdf"));
        Assert.False(Exists(@"Software\PdfReader"));
        Assert.Null(Get(@"Software\RegisteredApplications", "PdfReader"));
    }

    [Fact]
    public void Register_removes_the_legacy_keys_and_writes_the_new_ones()
    {
        WriteLegacy();
        new FileAssociation(new RegistryWriter(_root), Exe).Register();
        AssertLegacyGone();
        Assert.Equal("VersoPDF.Document", Get(@"Software\VersoPDF\Capabilities\FileAssociations", ".pdf"));
        Assert.NotNull(Get(@"Software\Classes\.pdf\OpenWithProgids", "VersoPDF.Document"));
        Assert.Equal(@"Software\VersoPDF\Capabilities", Get(@"Software\RegisteredApplications", "VersoPDF"));
    }

    [Fact]
    public void Unregister_removes_the_legacy_keys_too_and_leaves_no_trace()
    {
        WriteLegacy();
        var association = new FileAssociation(new RegistryWriter(_root), Exe);
        association.Register();
        association.Unregister();
        AssertLegacyGone();
        Assert.False(Exists(@"Software\Classes\VersoPDF.Document"));
        Assert.False(Exists(@"Software\VersoPDF"));
        Assert.Null(Get(@"Software\RegisteredApplications", "VersoPDF"));
    }

    [Fact]
    public void Unregister_without_a_registration_removes_the_legacy_keys()
    {
        WriteLegacy();
        new FileAssociation(new RegistryWriter(_root), Exe).Unregister();
        AssertLegacyGone();
    }

    [Fact]
    public void Foreign_entries_and_sibling_keys_survive_the_cleanup()
    {
        WriteLegacy();
        WriteForeign();
        var association = new FileAssociation(new RegistryWriter(_root), Exe);
        association.Register();
        association.Unregister();
        Assert.NotNull(Get(@"Software\Classes\.pdf\OpenWithProgids", "Foreign.App"));
        Assert.NotNull(Get(@"Software\RegisteredApplications", "Other"));
        Assert.NotNull(Get(@"Software\Classes\Applications\PdfReader.exe\SupportedTypes", ".txt"));
        Assert.Equal("v", Get(@"Software\PdfReaderOther", "k"));
    }

    void AssertLegacyKept(string exe)
    {
        Assert.Equal($"\"{exe}\" \"%1\"", Get(@"Software\Classes\PdfReader.Document\shell\open\command", null));
        Assert.NotNull(Get(@"Software\Classes\.pdf\OpenWithProgids", "PdfReader.Document"));
        Assert.NotNull(Get(@"Software\Classes\Applications\PdfReader.exe\SupportedTypes", ".pdf"));
        Assert.Equal("PdfReader.Document", Get(@"Software\PdfReader\Capabilities\FileAssociations", ".pdf"));
        Assert.NotNull(Get(@"Software\RegisteredApplications", "PdfReader"));
    }

    [Fact]
    public void Legacy_keys_whose_command_opens_another_exe_are_kept_by_Register_and_Unregister()
    {
        const string foreign = @"C:\Program Files\Other\OtherViewer.exe";
        WriteLegacy(foreign);
        var association = new FileAssociation(new RegistryWriter(_root), Exe);
        association.Register();
        AssertLegacyKept(foreign);
        Assert.Equal("VersoPDF.Document", Get(@"Software\VersoPDF\Capabilities\FileAssociations", ".pdf")); // the registration itself is done
        association.Unregister();
        AssertLegacyKept(foreign);
        Assert.False(Exists(@"Software\VersoPDF"));
    }

    [Fact]
    public void Legacy_keys_registered_elsewhere_in_RegisteredApplications_are_kept()
    {
        WriteLegacy();
        Set(@"Software\RegisteredApplications", "PdfReader", @"Software\Other\Capabilities");
        new FileAssociation(new RegistryWriter(_root), Exe).Register();
        AssertLegacyKept(LegacyExe);
    }

    [Fact]
    public void The_legacy_exe_name_is_matched_without_regard_to_case()
    {
        WriteLegacy(@"C:\Apps\PDFREADER\pdfreader.EXE");
        new FileAssociation(new RegistryWriter(_root), Exe).Register();
        AssertLegacyGone();
    }

    // Every delete fails (as with a locked or protected key): the registration still succeeds.
    sealed class DeleteFails(IRegistryWriter inner) : IRegistryWriter
    {
        public void SetValue(string keyPath, string? name, string value) => inner.SetValue(keyPath, name, value);
        public void DeleteValue(string keyPath, string name) => throw new UnauthorizedAccessException();
        public void DeleteKeyTree(string keyPath) => throw new UnauthorizedAccessException();
        public string? GetString(string keyPath, string? name) => inner.GetString(keyPath, name);
    }

    [Fact]
    public void A_legacy_cleanup_failure_does_not_fail_the_registration()
    {
        WriteLegacy();
        new FileAssociation(new DeleteFails(new RegistryWriter(_root)), Exe).Register();
        Assert.Equal(@"Software\VersoPDF\Capabilities", Get(@"Software\RegisteredApplications", "VersoPDF"));
        AssertLegacyKept(LegacyExe);
    }
}
