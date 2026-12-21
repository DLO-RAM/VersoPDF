using VersoPdf.App;
using VersoPdf.Documents;
using Xunit;

namespace VersoPdf.Tests;

// F2, F20: the message when a file cannot be opened. API: static string OpenErrorMessage.Text(DocumentOpenError error, string path,
// bool fromSession = false): a title, an empty line, then what happened and what to do; the file's name (not its whole path) and,
// when it helps, its folder, both shown as displayed text.
public class OpenErrorMessageTests
{
    const string Folder = @"C:\Users\someone\OneDrive - Contoso\Desktop";
    const string Name = "ITG-002-18_Annex 8_Operating Model Reporting of significant IT and security incidents.pdf";
    static readonly string Path = Folder + @"\" + Name;

    static (string Title, string Body) Parts(string text)
    {
        var parts = text.Split("\n\n");
        Assert.Equal(2, parts.Length);
        Assert.DoesNotContain('\n', parts[0]);
        return (parts[0], parts[1]);
    }

    [Trait("Req", "F2")]
    [Theory] // U-F2-01: every message has a title line, then a text that names the file
    [InlineData(DocumentOpenError.NotFound)]
    [InlineData(DocumentOpenError.AccessDenied)]
    [InlineData(DocumentOpenError.TooLarge)]
    [InlineData(DocumentOpenError.NotAPdf)]
    [InlineData(DocumentOpenError.Busy)]
    [InlineData(DocumentOpenError.ReadFailed)]
    public void U_F2_01_every_message_has_a_title_then_names_the_file(DocumentOpenError error)
    {
        var (title, body) = Parts(OpenErrorMessage.Text(error, Path));
        Assert.DoesNotContain(Name, title, StringComparison.Ordinal);
        Assert.Contains("\"" + Name + "\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain(Path, body, StringComparison.Ordinal);
    }

    [Trait("Req", "F2")]
    [Fact] // U-F2-02: a file that is gone: where it was, and why it may be gone
    public void U_F2_02_a_missing_file_says_where_it_was_and_why_it_may_be_gone()
    {
        var (title, body) = Parts(OpenErrorMessage.Text(DocumentOpenError.NotFound, Path));
        Assert.Equal("This file can't be found", title);
        Assert.Contains("\"" + Folder + "\"", body, StringComparison.Ordinal);
        Assert.Contains("moved, renamed or deleted", body, StringComparison.Ordinal);
    }

    [Trait("Req", "F20")]
    [Fact] // U-F2-03: a tab of the last session whose file is gone: said so, and that its tab was closed
    public void U_F2_03_a_missing_file_of_the_last_session_says_so()
    {
        var (title, body) = Parts(OpenErrorMessage.Text(DocumentOpenError.NotFound, Path, fromSession: true));
        Assert.Equal("A document from your last session can't be found", title);
        Assert.Contains("\"" + Folder + "\"", body, StringComparison.Ordinal);
        Assert.Contains("moved, renamed or deleted", body, StringComparison.Ordinal);
        Assert.Contains("Its tab was closed.", body, StringComparison.Ordinal);
    }

    [Trait("Req", "F2")]
    [Fact] // U-F2-04: the refusal of a file that is not a PDF keeps its words (E-F12-02 reads them)
    public void U_F2_04_a_file_that_is_not_a_pdf_is_said_so()
    {
        var (_, body) = Parts(OpenErrorMessage.Text(DocumentOpenError.NotAPdf, @"C:\docs\notes.docx"));
        Assert.Contains("\"notes.docx\" is not a PDF file", body, StringComparison.Ordinal);
    }

    [Trait("Req", "F2")]
    [Fact] // U-F2-05: the name and the folder are displayed text: no bidi override, no quote that ends the quoted name
    public void U_F2_05_the_name_and_folder_are_shown_as_displayed_text()
    {
        var text = OpenErrorMessage.Text(DocumentOpenError.NotFound, "C:\\in\u202Ebox\\fdp.\"exe\".pdf");
        Assert.DoesNotContain('\u202E', text);
        Assert.Contains("\"fdp.″exe″.pdf\"", text, StringComparison.Ordinal);
        Assert.Contains("\"C:\\inbox\"", text, StringComparison.Ordinal);
    }

    [Trait("Req", "F2")]
    [Fact] // U-F2-06: too large: the limit in MB
    public void U_F2_06_a_file_too_large_gives_the_limit()
    {
        var (_, body) = Parts(OpenErrorMessage.Text(DocumentOpenError.TooLarge, Path));
        Assert.Contains((DocumentRegistry.MaxDocumentBytes >> 20).ToString(System.Globalization.CultureInfo.CurrentCulture) + " MB", body, StringComparison.Ordinal);
    }

    [Trait("Req", "F2")]
    [Fact] // U-F2-07: a path that is not valid is shown whole, since it has no usable name
    public void U_F2_07_an_invalid_path_is_shown_whole()
    {
        var (_, body) = Parts(OpenErrorMessage.Text(DocumentOpenError.InvalidPath, @"\\.\CON"));
        Assert.Contains(@"""\\.\CON""", body, StringComparison.Ordinal);
    }
}
