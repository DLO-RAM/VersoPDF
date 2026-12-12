using System.Globalization;
using VersoPdf.App;
using VersoPdf.Instance;
using VersoPdf.Localization;
using VersoPdf.Resilience;
using VersoPdf.Startup;

namespace VersoPdf;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        Windowing.NativeWindows.HardenDllSearch();
        var startupLog = new List<string>();
        ITestModeExtension? testMode = null;
        try
        {
            testMode = TestModeLoader.TryLoad(Environment.GetCommandLineArgs(), AppContext.BaseDirectory, startupLog.Add);
        }
        catch (Exception e) when (e is IOException or BadImageFormatException or TypeLoadException or InvalidCastException or MissingMethodException)
        {
            startupLog.Add("test mode ignored: " + e.Message);
        }

        var cmd = CommandLine.Parse(args);
        var dataRoot = testMode?.DataRoot is { Length: > 0 } d
            ? Path.GetFullPath(d)
            : Product.LocalDataDir;
        // Migration from the legacy product name, production only; per item, so the order with the log folder does not matter. Lines are logged once the log exists.
        var migration = testMode is null
            ? LegacyMigration.Run(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
            : [];
        Log.Initialize(Path.Combine(dataRoot, "logs"));
        foreach (var line in migration) Log.Write(line);
        Log.Write("start " + typeof(Program).Assembly.GetName().Version);
        Log.Write("runtime " + System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription);
        foreach (var line in startupLog) Log.Write(line);
        if (testMode is null && cmd.Options.Count > 0) Log.Write("test options ignored: " + string.Join(' ', cmd.Options.Keys));
        foreach (var u in cmd.UnknownOptions) Log.Write("unknown option ignored: " + Log.ForLog(u));

        var prompt = testMode?.Prompt ?? new MessageBoxPrompt();
        var language = LanguageSelector.Select(CultureInfo.CurrentUICulture.Name, LanguageSelector.Auto, LanguageSelector.Shipped);
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        // These two must come before anything creates a window handle on this thread; SetColorMode(Dark) below can (F18).
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        ApplicationConfiguration.Initialize(); // DPI awareness and visual styles, also for the message box of a secondary launch
        // F18: dark mode for what WinForms draws itself, before any window; Graphite for every tool strip
        // and menu. Windows high contrast wins: nothing of the theme is applied then (read once, at startup).
        Theme.Graphite.Applied = Theme.Graphite.ShouldApply(SystemInformation.HighContrast);
        if (Theme.Graphite.Applied)
        {
            Application.SetColorMode(SystemColorMode.Dark);
            ToolStripManager.Renderer = new Theme.GraphiteRenderer();
        }
        else
            Log.Write("high contrast: Graphite theme not applied");

        // Single instance first, before any heavy initialization (F1). Only files travel through the pipe.
        var inbox = new FileInbox();
        var names = InstanceNames.ForCurrentProcess(testMode?.InstanceScope);
        var instance = InstanceGuard.RunAsync(names, cmd.Files, new InstanceOptions { AcceptFiles = inbox.Post, Log = Log.Write }).GetAwaiter().GetResult();
        if (instance.Role == InstanceRole.TimedOut) prompt.ShowError(null, Strings.ErrorInstanceNotResponding);
        if (instance.Role != InstanceRole.Primary)
        {
            Log.Write($"secondary launch: {instance.Role}, exit {instance.ExitCode}");
            return instance.ExitCode;
        }

        using var guard = instance.Handle; // normally already stopped by the window (OnFormClosed); disposing twice is harmless
        Application.ThreadException += (_, e) =>
        {
            Log.Error("ui", e.Exception);
            prompt.ShowError(null, Strings.ErrorUnexpected);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("fatal: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("unobserved task", e.Exception);
            e.SetObserved();
        };

        var form = new MainForm(new StartupOptions(cmd.Files, dataRoot, language, testMode, prompt, inbox, instance.Handle));
        Application.Run(form);
        // A disk write still running (e.g. Windows ending the session) must finish: never leave an original under its backup name.
        if (!form.WaitForWrites(TimeSpan.FromSeconds(30))) Log.Write("exit with a save still writing");
        Log.Write("exit");
        return 0;
    }
}
