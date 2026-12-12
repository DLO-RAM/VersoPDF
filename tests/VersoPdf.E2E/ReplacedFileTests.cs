using System.Diagnostics;
using System.Text;
using Xunit;

namespace VersoPdf.E2E;

// The tab's own file replaced by another program the way editors and sync clients save (write a new file, then ReplaceFile):
// the file under the tab's path is a new file for NTFS (new file ID), yet it is still the tab's file. Reached through another
// path (a directory junction), it keeps the checks of the tab's own file: external change (F5), never a flatten target (F6).
public class ReplacedFileTests
{
    // The other program's save: a sibling file, then File.Replace onto the tab's file.
    static byte[] ReplaceAsAnotherProgram(string path)
    {
        var theirs = File.ReadAllBytes(path).Concat(Encoding.ASCII.GetBytes("\n% edited elsewhere\n")).ToArray();
        var staged = Path.Combine(Path.GetDirectoryName(path)!, "~staged.tmp");
        File.WriteAllBytes(staged, theirs);
        File.Replace(staged, path, null);
        return theirs;
    }

    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-14: E-F5-11 with the external change made by File.Replace
    public async Task E_F5_14_save_as_onto_another_path_of_the_same_file_replaced_by_another_program_still_detects_an_external_change()
    {
        using var files = new TempFiles();
        var path = files.Pdf(Path.Combine("real", "doc.pdf"));
        var alias = Path.Combine(files.Dir, "alias");
        MakeJunction(alias, Path.GetDirectoryName(path)!);
        try
        {
            await using var app = await AppHost.LaunchAsync([path]);
            await app.WaitForTabAsync("Ready");
            await Edit.FreeTextAsync(await app.GetPageAsync(), "mine");
            await Edit.WaitDirtyAsync(app, true);
            var theirs = ReplaceAsAnotherProgram(path);

            await app.AnswerNextPromptAsync(Path.Combine(alias, "doc.pdf"));
            await app.AnswerNextPromptAsync("Cancel");
            await app.CommandAsync("saveAs");

            await Edit.WaitPromptAsync(app, "externalChange");
            Assert.Equal(theirs, File.ReadAllBytes(path));
        }
        finally
        {
            Directory.Delete(alias);   // the link only, never its target
        }
    }

    [Trait("Req", "F6")]
    [Fact(Timeout = 180_000)] // E-F6-04: E-F6-02 (the tab's own file is refused) through a junction, after File.Replace by another program
    public async Task E_F6_04_flatten_onto_another_path_of_the_tab_file_replaced_by_another_program_is_refused()
    {
        using var files = new TempFiles();
        var path = files.Pdf(Path.Combine("real", "doc.pdf"));
        var alias = Path.Combine(files.Dir, "alias");
        MakeJunction(alias, Path.GetDirectoryName(path)!);
        try
        {
            await using var app = await AppHost.LaunchAsync([path]);
            await app.WaitForTabAsync("Ready");
            var theirs = ReplaceAsAnotherProgram(path);

            await app.AnswerNextPromptAsync(Path.Combine(alias, "doc.pdf"));
            await app.CommandAsync("flatten");

            await Edit.WaitPromptAsync(app, "flattenError", "TargetIsSource");
            Assert.Equal(theirs, File.ReadAllBytes(path));
        }
        finally
        {
            Directory.Delete(alias);   // the link only, never its target
        }
    }

    // A directory junction needs no privilege (unlike a symbolic link).
    static void MakeJunction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(Directory.Exists(link), $"mklink /J failed ({p.ExitCode})");
    }
}
