using System.Text.Json;
using Xunit;

namespace VersoPdf.E2E;

// F32: a signature created in the application. Test-mode contract: the prompt newSignature (IUserPrompt.AskNewSignature) records the
// fonts offered as its text, separated by "|", and takes "type:<name>|<font>", "draw" or Cancel; Manage signatures takes "create", and
// the Sign menu has a "create" item; the no-signature message (noSignatures) is a question whose "Continue" opens it. Images live in
// <data-root>\signatures.
public class CreateSignatureTests
{
    static async Task<(AppHost App, TempFiles Files, string Doc)> OpenAsync()
    {
        var files = new TempFiles();
        var doc = files.Pdf("doc.pdf");
        var app = await AppHost.LaunchAsync([doc]);
        await app.WaitForTabAsync("Ready");
        return (app, files, doc);
    }

    static string[] Labels(JsonElement s) => [.. s.GetProperty("signatureItems").EnumerateArray().Select(i => i.GetProperty("label").GetString()!)];

    [Trait("Req", "F32")]
    [Fact(Timeout = 180_000)] // E-F32-01: with no signature, Sign offers to create one; the typed name is saved, then inserted in one click and written
    public async Task E_F32_01_a_typed_signature_is_created_from_sign_then_inserted_and_saved()
    {
        var (app, files, doc) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        await app.AnswerNextPromptAsync("Continue");
        await app.AnswerNextPromptAsync("type:Jane Doe|Segoe Script");
        await app.CommandAsync("signButton");
        var s = await app.WaitForStateAsync(x => Labels(x).Length == 1, "the signature listed");
        Assert.Equal(["Jane Doe"], Labels(s));
        Assert.True(Edit.HasPrompt(s, "noSignatures"));
        var png = File.ReadAllBytes(Path.Combine(app.DataRoot, "signatures", "Jane Doe.png"));
        Assert.True(png is [0x89, 0x50, 0x4E, 0x47, ..], "not a PNG");

        await app.CommandAsync("signButton");                                    // the only signature: inserted in one click (F7)
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        Assert.Single(Qpdf.Annotations(doc, "Stamp"));
        Assert.Contains(Qpdf.Dictionaries(doc), d => Qpdf.Str(d, "/Subtype") == "/Image");
    }

    [Trait("Req", "F32")]
    [Fact(Timeout = 180_000)] // E-F32-02: Manage signatures creates a drawn one under the default name; only installed fonts are offered
    public async Task E_F32_02_manage_signatures_creates_a_drawn_signature()
    {
        var (app, files, _) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        foreach (var a in new[] { "create", "draw", "close" }) await app.AnswerNextPromptAsync(a);
        await app.CommandAsync("manageSignatures");
        var s = await app.WaitForStateAsync(x => Labels(x).Length == 1, "the signature listed");
        Assert.Equal(["My signature"], Labels(s));
        Assert.True(File.Exists(Path.Combine(app.DataRoot, "signatures", "My signature.png")));
        var offered = s.GetProperty("prompts").EnumerateArray().Single(p => p.GetProperty("kind").GetString() == "newSignature").GetProperty("text").GetString()!.Split('|');
        using var installed = new System.Drawing.Text.InstalledFontCollection();
        var names = installed.Families.Select(f => f.Name).ToHashSet();
        Assert.NotEmpty(offered);
        Assert.All(offered, f => Assert.Contains(f, names));
    }

    [Trait("Req", "F32")]
    [Fact(Timeout = 180_000)] // E-F32-03: a creation cancelled writes nothing and reports nothing
    public async Task E_F32_03_a_cancelled_creation_writes_nothing()
    {
        var (app, files, _) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        await app.AnswerNextPromptAsync("Continue");
        await app.AnswerNextPromptAsync("Cancel");
        await app.CommandAsync("signButton");
        await app.WaitForStateAsync(x => Edit.HasPrompt(x, "newSignature"), "the creation asked");
        var s = await app.GetStateAsync();                                         // read on the window's thread, after the answer
        Assert.Empty(Labels(s));
        Assert.False(Directory.Exists(Path.Combine(app.DataRoot, "signatures")) && Directory.EnumerateFiles(Path.Combine(app.DataRoot, "signatures")).Any());
        Assert.False(Edit.HasPrompt(s, "error") || Edit.HasPrompt(s, "signatureSaveFailed"));
    }

    [Trait("Req", "F32")]
    [Fact(Timeout = 180_000)] // E-F32-04: the Sign menu creates a signature too, next to the ones there are already
    public async Task E_F32_04_the_sign_menu_creates_a_signature()
    {
        var (app, files, _) = await OpenAsync();
        using var _f = files;
        await using var _a = app;
        File.Copy(S9.MakeSignaturePng(files.Dir, "a.png"), Path.Combine(Directory.CreateDirectory(Path.Combine(app.DataRoot, "signatures")).FullName, "a.png"));
        await app.WaitForStateAsync(x => Labels(x).SequenceEqual(["a"]), "the first signature listed");
        await app.AnswerNextPromptAsync("type:Anna Muster|Segoe Script");
        await app.CommandAsync("signMenu", new { id = "create" });
        var s = await app.WaitForStateAsync(x => Labels(x).Length == 2, "the new signature listed");
        Assert.Equal(["a", "Anna Muster"], Labels(s));
        Assert.True(Edit.HasPrompt(s, "newSignature"));
        Assert.True(File.Exists(Path.Combine(app.DataRoot, "signatures", "Anna Muster.png")));
    }
}
