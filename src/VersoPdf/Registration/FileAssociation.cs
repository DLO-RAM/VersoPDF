using System.Runtime.InteropServices;
using Microsoft.Win32;
using VersoPdf.Localization;
using VersoPdf.Resilience;

namespace VersoPdf.Registration;

// Key paths are relative to HKCU (starting with "Software"). The root is injectable: tests write under Product.TestRegistryRoot plus a GUID.
public interface IRegistryWriter
{
    void SetValue(string keyPath, string? name, string value);
    void DeleteValue(string keyPath, string name);
    void DeleteKeyTree(string keyPath);
    // Removes the key only when it has no value and no subkey left.
    void DeleteKeyIfEmpty(string keyPath) { }
    // A string value, or null when absent or not a string. A writer that cannot read returns null: nothing is then proven ours.
    string? GetString(string keyPath, string? name) => null;
}

// rootPath "": the real HKCU (product only).
public sealed class RegistryWriter(string rootPath) : IRegistryWriter
{
    string Full(string keyPath) => rootPath.Length == 0 ? keyPath : rootPath + "\\" + keyPath;

    public void SetValue(string keyPath, string? name, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Full(keyPath));
        key.SetValue(name, value);
    }

    public void DeleteValue(string keyPath, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Full(keyPath), writable: true);
        key?.DeleteValue(name, false);
    }

    public void DeleteKeyTree(string keyPath) => Registry.CurrentUser.DeleteSubKeyTree(Full(keyPath), throwOnMissingSubKey: false);

    public void DeleteKeyIfEmpty(string keyPath)
    {
        using (var key = Registry.CurrentUser.OpenSubKey(Full(keyPath))) if (key is null || key.ValueCount > 0 || key.SubKeyCount > 0) return;
        Registry.CurrentUser.DeleteSubKey(Full(keyPath), throwOnMissingSubKey: false);
    }

    public string? GetString(string keyPath, string? name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Full(keyPath));
        return key?.GetValue(name) as string;
    }
}

// "Register as PDF reader" (F10): HKCU only, no administrator rights; the default reader stays the user's choice.
public sealed partial class FileAssociation(IRegistryWriter writer, string exePath)
{
    const string Classes = @"Software\Classes\";
    static readonly string s_capabilities = Product.SoftwareKey + @"\Capabilities";
    static readonly string s_appKey = Classes + @"Applications\" + Product.ExeName;

    public void Register()
    {
        var progId = Product.ProgId;
        writer.SetValue(Classes + progId, null, Strings.RegistryDocumentName);
        writer.SetValue(Classes + progId + @"\DefaultIcon", null, $"\"{exePath}\",0");
        writer.SetValue(Classes + progId + @"\shell\open\command", null, $"\"{exePath}\" \"%1\"");
        writer.SetValue(Classes + @".pdf\OpenWithProgids", progId, "");
        writer.SetValue(s_appKey + @"\SupportedTypes", ".pdf", "");
        writer.SetValue(s_capabilities, "ApplicationName", Strings.AppTitle);
        writer.SetValue(s_capabilities, "ApplicationDescription", Strings.RegistryAppDescription);
        writer.SetValue(s_capabilities + @"\FileAssociations", ".pdf", progId);
        writer.SetValue(@"Software\RegisteredApplications", Product.Name, s_capabilities);
        RemoveLegacyIfOurs();
        Notify();
    }

    // Removes only what Register wrote (the ProgId is ours entirely) and the legacy set when it is ours; shared parents only when left empty.
    public void Unregister()
    {
        RemoveEntriesOf(Product.Name);
        RemoveLegacyIfOurs();
        Notify();
    }

    // The keys of 0.5.x (Product.LegacyName), removed only when they are clearly ours. Best effort: a failure is logged,
    // never reported as a failed (un)registration.
    void RemoveLegacyIfOurs()
    {
        try
        {
            var command = writer.GetString(Classes + Product.ProgIdOf(Product.LegacyName) + @"\shell\open\command", null);
            var registered = writer.GetString(@"Software\RegisteredApplications", Product.LegacyName);
            if (command is null && registered is null) return;
            if (!IsLegacyOurs(command, registered))
            {
                Log.Write("legacy registration kept: not recognized as written by " + Product.LegacyName);
                return;
            }
            RemoveEntriesOf(Product.LegacyName);
            Log.Write("legacy registration removed");
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Log.Error("legacy registration cleanup", e);
        }
    }

    // Ours: the ProgId opens an exe named <LegacyName>.exe ("<exe>" "%1", as 0.5.x wrote it), RegisteredApplications points to the
    // legacy Capabilities key, and that key maps .pdf to the legacy ProgId.
    bool IsLegacyOurs(string? command, string? registered)
    {
        var capabilities = Product.SoftwareKeyOf(Product.LegacyName) + @"\Capabilities";
        if (command is null || !command.StartsWith('"')) return false;
        var end = command.IndexOf('"', 1);
        if (end < 0) return false;
        var exeName = Path.GetFileName(command[1..end]);
        return string.Equals(exeName, Product.ExeNameOf(Product.LegacyName), StringComparison.OrdinalIgnoreCase)
            && string.Equals(registered, capabilities, StringComparison.OrdinalIgnoreCase)
            && string.Equals(writer.GetString(capabilities + @"\FileAssociations", ".pdf"), Product.ProgIdOf(Product.LegacyName), StringComparison.OrdinalIgnoreCase);
    }

    // The same set of keys for any product name: the current one (Unregister) and the legacy one when it is ours.
    void RemoveEntriesOf(string name)
    {
        var progId = Product.ProgIdOf(name);
        var software = Product.SoftwareKeyOf(name);
        var appKey = Classes + @"Applications\" + Product.ExeNameOf(name);
        writer.DeleteKeyTree(Classes + progId);
        writer.DeleteValue(Classes + @".pdf\OpenWithProgids", progId);
        writer.DeleteValue(appKey + @"\SupportedTypes", ".pdf");
        writer.DeleteKeyTree(software + @"\Capabilities");
        writer.DeleteValue(@"Software\RegisteredApplications", name);
        foreach (var key in new[] { appKey + @"\SupportedTypes", appKey, software }) writer.DeleteKeyIfEmpty(key);
    }

    static void Notify() => SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
