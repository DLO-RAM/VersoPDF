using VersoPdf.App;

namespace VersoPdf.Startup;

// Implemented only by the test-mode assembly, which is never shipped.
public interface ITestModeExtension
{
    void Initialize(CommandLine commandLine);
    string? DataRoot { get; }
    // F10 in test mode: registry writes go under HKCU\<root> only; null = registration disabled.
    string? RegistryRoot { get; }
    string? AdditionalBrowserArguments { get; }
    bool ProductionSettings { get; }
    // False: window off-screen, no taskbar button, never activated (E2E runs must not disturb the desktop).
    bool WindowVisible { get; }
    // Suffix of the single-instance names: test instances never meet the user's real instance (F1).
    string InstanceScope { get; }
    // Folder of qpdf.exe instead of <app>\qpdf (F14 test with qpdf unavailable); null = the application's copy.
    string? QpdfDirectory { get; }
    string TitleSuffix { get; }
    IUserPrompt Prompt { get; }
    // Records external links instead of opening a browser.
    VersoPdf.Web.IExternalLauncher ExternalLauncher { get; }
    // F19: records deleted signatures instead of using the real Recycle Bin.
    VersoPdf.Signatures.IRecycleBin RecycleBin { get; }
    void Attach(MainForm form);
}
