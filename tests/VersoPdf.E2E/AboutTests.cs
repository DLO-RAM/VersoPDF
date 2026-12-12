using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace VersoPdf.E2E;

// F22: "About" is the last item of the Tools menu; the dialog (recorded by the scripted prompt, kind "about") says which build runs and where from.
// Test-mode contract: state.toolsMenu ends with {id: "about"}; command toolsMenu {id: "about"} opens the dialog through IUserPrompt.ShowAbout; the queued
// answer "copy" presses its Copy button first; state.prompts then has {kind: "about", text}. Every test uses its own --data-root.
public class AboutE2ETests
{
    static string ExeProductVersion => FileVersionInfo.GetVersionInfo(Paths.Exe("e2e-app")).ProductVersion ?? "";

    static string AboutText(JsonElement state) =>
        state.GetProperty("prompts").EnumerateArray().Last(p => p.GetProperty("kind").GetString() == "about").GetProperty("text").GetString()!;

    [Trait("Req", "F22")]
    [Fact(Timeout = 180_000)] // E-F22-01
    public async Task E_F22_01_the_tools_menu_ends_with_about()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        var s = await app.WaitForTabAsync("Ready");
        var items = s.GetProperty("toolsMenu").EnumerateArray().ToList();
        Assert.Equal("about", items[^1].GetProperty("id").GetString());
        Assert.Equal("About VersoPDF", items[^1].GetProperty("text").GetString());
        Assert.True(items[^1].GetProperty("enabled").GetBoolean());
        Assert.Equal(["restoreSession", "register", "unregister", "about"], items.Select(i => i.GetProperty("id").GetString()!).ToArray()); // nothing else moved
    }

    [Trait("Req", "F22")]
    [Fact(Timeout = 180_000)] // E-F22-02
    public async Task E_F22_02_the_dialog_gives_the_version_of_the_exe_its_commit_and_the_folder_it_runs_from()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        await app.CommandAsync("toolsMenu", new { id = "about" });
        var text = AboutText(await app.GetStateAsync());
        var lines = text.Split(["\r\n", "\n"], StringSplitOptions.None);
        var productVersion = ExeProductVersion; // "<version>[+<hash>[.dirty]]", stamped by the build
        var version = productVersion.Split('+')[0];
        Assert.Matches(@"^\d+\.\d+\.\d+$", version);
        Assert.Equal("VersoPDF " + version, lines[0]);
        if (productVersion.Contains('+'))
        {
            var hash = productVersion.Split('+')[1].Split('.')[0];
            Assert.Contains(hash[..7], lines[1]);
            Assert.Equal(productVersion.EndsWith(".dirty", StringComparison.Ordinal), lines[1].Contains("uncommitted", StringComparison.Ordinal));
        }
        else Assert.DoesNotMatch("[0-9a-f]{7}", lines[1]);
        Assert.Contains(Path.GetDirectoryName(Paths.Exe("e2e-app"))!, lines[2], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("6.5.438", lines[3]);                                    // the pinned pdf.js
        Assert.Contains(".NET", lines[4]);
        Assert.Matches(@"\d+\.\d+\.\d+\.\d+", lines[5]);                         // the WebView2 runtime of the environment already created
    }

    [Trait("Req", "F22")]
    [Fact(Timeout = 180_000)] // E-F22-04
    public async Task E_F22_04_the_dialog_can_be_opened_again_and_the_tab_stays()
    {
        using var files = new TempFiles();
        await using var app = await AppHost.LaunchAsync([files.Pdf("a.pdf")]);
        await app.WaitForTabAsync("Ready");
        await app.CommandAsync("toolsMenu", new { id = "about" });
        await app.CommandAsync("toolsMenu", new { id = "about" });
        var s = await app.GetStateAsync();
        Assert.Equal(2, s.GetProperty("prompts").EnumerateArray().Count(p => p.GetProperty("kind").GetString() == "about"));
        Assert.Matches(new Regex(@"^VersoPDF \d+\.\d+\.\d+", RegexOptions.None, TimeSpan.FromSeconds(1)), AboutText(s));
        Assert.Equal(1, S9.TabCount(s));
    }
}
