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

public class MailAttachmentCopiesTests
{
    static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + "\\";

    [Trait("Req", "F5")]
    [Fact] // U-F5-04: the copies of an attachment opened from a mail (redacted F28, password F26, combined F25) are offered in Documents, like Save As
    public void U_F5_04_copies_of_a_mail_attachment_are_offered_in_documents()
    {
        const string name = @"Microsoft\Windows\INetCache\Content.Outlook\NC42EYAM\invoice.pdf";
        var path = Local + name;
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        Assert.Equal(documents, VersoPdf.App.FileDialogs.Redacted(path).Folder);
        Assert.Equal(documents, VersoPdf.App.FileDialogs.PasswordCopy(path, "invoice (protected).pdf").Folder);
        Assert.Equal(documents, VersoPdf.App.FileDialogs.Combined(path).Folder);
        Assert.Equal(documents, VersoPdf.App.FileDialogs.HtmlToPdf(System.IO.Path.ChangeExtension(path, ".html")).Folder); // F31: a web page opened from a mail
        Assert.Equal(@"C:\Docs", VersoPdf.App.FileDialogs.Redacted(@"C:\Docs\a.pdf").Folder);
    }
}

// F31 with F5: a web page opened from a mail uses no file of the mail client's temporary folder, where its other attachments sit.
public class MailAttachmentPagesTests
{
    static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + "\\";

    [Trait("Req", "F31")]
    [Theory] // U-F31-06: a page in Outlook's temporary folder (classic or new) uses no file beside it, nor in its "<name>_files" folder
    [InlineData(@"Microsoft\Windows\INetCache\Content.Outlook\NC42EYAM\")]
    [InlineData(@"Microsoft\Olk\Attachments\ooa-5a1c2b3d\")]
    public void U_F31_06_a_page_from_a_mail_uses_no_file_beside_it(string folder)
    {
        var page = Local + folder + "page.html";
        Assert.False(VersoPdf.Web.HtmlPrinter.MayUse(Local + folder + "image001.png", page, null));
        Assert.False(VersoPdf.Web.HtmlPrinter.MayUse(Local + folder + @"page_files\image001.png", page, null));
        Assert.True(VersoPdf.Web.HtmlPrinter.MayUse(@"C:\Docs\image001.png", @"C:\Docs\page.html", null));
    }
}
