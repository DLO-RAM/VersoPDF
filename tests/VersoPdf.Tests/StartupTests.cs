using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using VersoPdf.Startup;
using VersoPdf.TestMode;
using VersoPdf.Web;
using Xunit;

namespace VersoPdf.Tests;

// U-ARG-01, U-ARG-02, U-TM-01 and the WebView2 minimum version. Requirement: S4.
public class CommandLineTests
{
    [Trait("Req", "S4")]
    [Fact] // U-ARG-01
    public void U_ARG_01_options_and_files_are_separated()
    {
        var p = CommandLine.Parse(["--test-mode", "--cdp-port=9222", "a.pdf"]);
        Assert.True(p.Options.ContainsKey("test-mode"));
        Assert.Equal("9222", p.Options["cdp-port"]);
        Assert.Equal(["a.pdf"], p.Files);
        Assert.Empty(p.UnknownOptions);
    }

    [Trait("Req", "S4")]
    [Fact]
    public void U_ARG_01_a_rooted_path_whose_name_looks_like_an_option_is_a_file()
    {
        var p = CommandLine.Parse([@"C:\x\--test-mode.pdf"]);
        Assert.Equal([@"C:\x\--test-mode.pdf"], p.Files);
        Assert.False(p.Options.ContainsKey("test-mode"));
    }

    [Trait("Req", "S4")]
    [Fact]
    public void U_ARG_01_unknown_option_is_ignored_and_reported_not_a_file()
    {
        var p = CommandLine.Parse(["--inconnu", "b.pdf"]);
        Assert.Equal(["b.pdf"], p.Files);
        Assert.Equal(["--inconnu"], p.UnknownOptions);
        Assert.Empty(p.Options);
    }

    [Trait("Req", "S4")]
    [Fact]
    public void U_ARG_01_all_documented_test_options_are_known()
    {
        var p = CommandLine.Parse(["--test-mode", "--cdp-port=1", "--instance-scope=x", "--data-root=C:\\d", "--registry-root=Software\\T", "--production-settings", "--test-visible"]);
        Assert.Empty(p.UnknownOptions);
        Assert.Empty(p.Files);
        Assert.Equal(7, p.Options.Count);
        Assert.Equal("C:\\d", p.Options["data-root"]);
    }

    [Trait("Req", "S4")]
    [Fact]
    public void U_ARG_01_file_names_with_spaces_and_unicode_pass_through_unchanged()
    {
        var name = "\u00e9 \u6771\u4eac dossier\\fichier avec espaces.pdf";
        Assert.Equal([name], CommandLine.Parse([name]).Files);
    }
}

[Collection("cwd")] // changes the process working directory
public sealed class TestModeLoaderTests : IDisposable
{
    readonly TempDir _app = new();
    readonly TempDir _cwdDir = new();
    readonly string _dllSource = typeof(TestControlServer).Assembly.Location;
    readonly List<string> _log = [];
    readonly string _savedCwd = Environment.CurrentDirectory;

    public void Dispose()
    {
        Environment.CurrentDirectory = _savedCwd;
        _app.Dispose();
        _cwdDir.Dispose();
    }

    string[] Args(params string[] a) => [_app.File("VersoPDF.exe"), .. a];
    void PutDll(string dir) => File.Copy(_dllSource, Path.Combine(dir, "VersoPDF.TestMode.dll"), true);

    [Trait("Req", "S4")]
    [Fact] // U-ARG-02
    public void U_ARG_02_flag_absent_dll_present_is_not_loaded()
    {
        PutDll(_app.Path);
        Assert.Null(TestModeLoader.TryLoad(Args("a.pdf"), _app.Path, _log.Add));
    }

    [Trait("Req", "S4")]
    [Fact]
    public void U_ARG_02_flag_present_dll_absent_is_not_loaded_and_logged()
    {
        Assert.Null(TestModeLoader.TryLoad(Args("--test-mode", "--cdp-port=9222", "a.pdf"), _app.Path, _log.Add));
        Assert.Contains(_log, l => l.Contains("test mode ignored", StringComparison.OrdinalIgnoreCase));
    }

    [Trait("Req", "S4")]
    [Fact]
    public void U_ARG_02_flag_and_dll_next_to_the_exe_is_loaded()
    {
        PutDll(_app.Path);
        var ext = TestModeLoader.TryLoad(Args("--test-mode", "a.pdf"), _app.Path, _log.Add);
        Assert.NotNull(ext);
        Assert.Equal("VersoPDF.TestMode", ext!.GetType().Assembly.GetName().Name);
    }

    [Trait("Req", "S4")]
    [Fact]
    public void U_ARG_02_dll_only_in_the_current_directory_is_not_loaded()
    {
        PutDll(_cwdDir.Path);
        Environment.CurrentDirectory = _cwdDir.Path;
        Assert.Null(TestModeLoader.TryLoad(Args("--test-mode"), _app.Path, _log.Add));
    }

    [Trait("Req", "S4")]
    [Fact]
    public void U_ARG_02_flag_must_be_an_exact_argument_not_part_of_a_path()
    {
        PutDll(_app.Path);
        Assert.Null(TestModeLoader.TryLoad(Args(@"C:\x\--test-mode.pdf"), _app.Path, _log.Add));
        Assert.Null(TestModeLoader.TryLoad(Args("--test-mode=1"), _app.Path, _log.Add));
    }
}

public class TestControlServerSecurityTests
{
    [Trait("Req", "S4")]
    [Fact]
    public void Pipe_name_contains_user_sid_and_scope()
    {
        var sid = WindowsIdentity.GetCurrent().User!.Value;
        Assert.Equal($"VersoPDF.Test.{sid}.abc", TestControlServer.PipeName("abc"));
    }

    [Trait("Req", "S4")]
    [Fact] // U-TM-01
    public void U_TM_01_control_pipe_allows_only_the_current_user_and_not_network()
    {
        using var pipe = TestControlServer.CreatePipe(Guid.NewGuid().ToString("N"));
        var rules = pipe.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
        var me = WindowsIdentity.GetCurrent().User!;
        var network = new SecurityIdentifier(WellKnownSidType.NetworkSid, null);
        Assert.Contains(rules, r => r.AccessControlType == AccessControlType.Allow && r.IdentityReference.Equals(me));
        Assert.DoesNotContain(rules, r => r.AccessControlType == AccessControlType.Allow && !r.IdentityReference.Equals(me)
            && !r.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null))
            && !r.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)));
        Assert.DoesNotContain(rules, r => r.AccessControlType == AccessControlType.Allow && r.IdentityReference.Equals(network));
    }
}

public class WebViewVersionTests
{
    [Trait("Req", "S2")]
    [Theory] // minimum WebView2 runtime version
    [InlineData("157.0.4341.60", true)]
    [InlineData("158.0.0.0", true)]
    [InlineData("200.1.2.3", true)]
    [InlineData("156.0.9999.9", false)]
    [InlineData("99.0.0.0", false)]
    [InlineData("", false)]
    [InlineData("garbage", false)]
    [InlineData(null, false)]
    public void WebView2_runtime_minimum_version_is_157(string? version, bool supported)
    {
        Assert.Equal(157, WebViewFactory.MinWebView2Version);
        Assert.Equal(supported, WebViewFactory.IsSupportedVersion(version));
    }
}
