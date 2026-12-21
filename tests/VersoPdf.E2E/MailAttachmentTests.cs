using Xunit;

namespace VersoPdf.E2E;

// F5: a PDF opened from a mail is a copy in the mail client's temporary folder. Saved there, the change never reaches the mail
// and goes away with the folder: Save asks for a place, as Save As does.
public class MailAttachmentTests
{
    [Trait("Req", "F5")]
    [Fact(Timeout = 180_000)] // E-F5-20
    public async Task E_F5_20_save_on_an_attachment_opened_from_outlook_asks_where_and_leaves_the_temporary_copy_alone()
    {
        using var files = new TempFiles();
        using var kept = new TempFiles();
        var folder = Directory.CreateDirectory(Path.Combine(files.Dir, "INetCache", "Content.Outlook", "NC42EYAM")).FullName;
        var attachment = Path.Combine(folder, "invoice.pdf");
        File.Copy(files.Pdf("source.pdf"), attachment);
        var original = File.ReadAllBytes(attachment);
        var target = Path.Combine(kept.Dir, "invoice.pdf");

        await using var app = await AppHost.LaunchAsync([attachment]);
        await app.WaitForTabAsync("Ready");
        await Edit.FreeTextAsync(await app.GetPageAsync(), "Approved");
        await Edit.WaitDirtyAsync(app, true);

        await app.AnswerNextPromptAsync(target);
        await app.CommandAsync("save");
        var dialog = S7.Prompts(await S7.WaitPromptsAsync(app, "saveFile", 1), "saveFile").Last();
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), S7.Str(dialog, "folder"), ignoreCase: true);
        Assert.Equal("invoice.pdf", S7.Str(dialog, "text"));
        await Edit.WaitDirtyAsync(app, false);

        Assert.Equal(original, File.ReadAllBytes(attachment));
        Assert.Single(Qpdf.Annotations(target, "FreeText"));

        // The tab is now the saved file: the next Save writes it without a dialog.
        await Edit.FreeTextAsync(await app.GetPageAsync(), "Twice", dx: 200, dy: 300);
        await Edit.WaitDirtyAsync(app, true);
        await Edit.SaveCleanAsync(app);
        Assert.Equal(2, Qpdf.Annotations(target, "FreeText").Count);
        Assert.Single(S7.Prompts(await app.GetStateAsync(), "saveFile"));
    }
}
