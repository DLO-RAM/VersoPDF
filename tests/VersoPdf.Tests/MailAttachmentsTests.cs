using VersoPdf.App;
using VersoPdf.Documents;
using Xunit;

namespace VersoPdf.Tests;

public class MailAttachmentsTests
{
    const string Local = @"C:\Users\someone\AppData\Local\";

    [Trait("Req", "F5")]
    [Theory] // U-F5-01: the folders of classic Outlook and the new Outlook, whatever the case
    [InlineData(Local + @"Microsoft\Windows\INetCache\Content.Outlook\NC42EYAM\invoice.pdf", true)]
    [InlineData(Local + @"Microsoft\Windows\inetcache\content.outlook\NC42EYAM\invoice (002).pdf", true)]
    [InlineData(Local + @"Microsoft\Windows\Temporary Internet Files\Content.Outlook\AB12CD34\invoice.pdf", true)]
    [InlineData(Local + @"Microsoft\Olk\Attachments\ooa-1\2f\invoice.pdf", true)]
    [InlineData(@"C:\Users\someone\Documents\invoice.pdf", false)]
    [InlineData(@"C:\Users\someone\Documents\Content.Outlook\invoice.pdf", false)]   // a user's own folder
    [InlineData(@"C:\Users\someone\Documents\Content.Outlook.pdf", false)]
    [InlineData(@"\\server\share\INetCache\invoice.pdf", false)]
    public void U_F5_01_attachments_opened_from_a_mail_are_recognised_by_their_folder(string path, bool expected) =>
        Assert.Equal(expected, MailAttachments.IsTemporaryCopy(path));

    [Trait("Req", "F5")]
    [Fact] // U-F5-02: no dialog starts in the temporary folder
    public void U_F5_02_dialogs_for_an_attachment_start_in_documents()
    {
        const string path = Local + @"Microsoft\Windows\INetCache\Content.Outlook\NC42EYAM\invoice.pdf";
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        Assert.Equal(new FileDialogRequest(FileDialogPurpose.PdfSave, documents, "invoice.pdf"), FileDialogs.SaveAs(path));
        Assert.Equal(documents, FileDialogs.Flatten(path).Folder);
        Assert.Equal(documents, FileDialogs.ExportPages(path).Folder);
        Assert.Equal(documents, FileDialogs.Open(path).Folder);
    }
}
