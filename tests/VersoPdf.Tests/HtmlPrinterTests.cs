using Microsoft.Win32;
using VersoPdf.Web;
using Xunit;

namespace VersoPdf.Tests;

public class HtmlPrinterTests
{
    const string Folder = @"C:\Docs\Letter";

    [Trait("Req", "F31")]
    [Theory] // U-F31-01: an address of the page's origin is a file of its own folder, with a type the printer reads; anything else is nothing
    [InlineData("https://html.versopdf.invalid/page_files/dot.png", @"page_files\dot.png")]
    [InlineData("https://html.versopdf.invalid/a%20b/c.css", @"a b\c.css")]
    [InlineData("https://html.versopdf.invalid/Fonts/x.WOFF2", @"Fonts\x.WOFF2")]
    [InlineData("https://html.versopdf.invalid/pic.jpg?v=3#top", "pic.jpg")]
    [InlineData("https://html.versopdf.invalid/%2e%2e/outside.png", "outside.png")] // dot segments end at the origin's root: its folder
    [InlineData("https://html.versopdf.invalid/a/%2e%2e/%2e%2e/outside.png", "outside.png")]
    [InlineData("https://html.versopdf.invalid/%5c..%5coutside.png", null)]
    [InlineData("https://html.versopdf.invalid/%2fC:%2fWindows%2fwin.ini.png", null)]
    [InlineData("https://html.versopdf.invalid/C:/Windows/x.png", null)]
    [InlineData("https://html.versopdf.invalid/a.png:secret", null)]
    [InlineData("https://html.versopdf.invalid/con.png", null)]
    [InlineData("https://html.versopdf.invalid/page.html", null)]
    [InlineData("https://html.versopdf.invalid/script.js", null)]
    [InlineData("https://html.versopdf.invalid/", null)]
    [InlineData("http://html.versopdf.invalid/dot.png", null)]
    [InlineData("https://other.invalid/dot.png", null)]
    [InlineData("https://html.versopdf.invalid.evil.com/dot.png", null)]
    [InlineData("file:///C:/Docs/Letter/dot.png", null)]
    [InlineData("not a uri", null)]
    public void U_F31_01_only_files_of_its_own_folder_are_read(string uri, string? expected)
    {
        Assert.Equal(expected is null ? null : Path.Combine(Folder, expected), HtmlPrinter.LocalFile(uri, Folder));
    }

    [Trait("Req", "F31")]
    [Theory] // U-F31-02: the files the printer opens are HTML files, by their extension
    [InlineData(@"C:\a\page.html", true)]
    [InlineData(@"C:\a\PAGE.HTM", true)]
    [InlineData(@"C:\a\page.pdf", false)]
    [InlineData(@"C:\a\page.html.pdf", false)]
    [InlineData(@"C:\a\page.xhtml", false)]
    public void U_F31_02_html_files_are_known_by_their_extension(string path, bool html)
    {
        Assert.Equal(html, HtmlPrinter.IsHtml(path));
    }

    [Trait("Req", "F31")]
    [Fact] // U-F31-03: the PDF of a page is read up to the limit, and no further: never all of it in memory first
    public async Task U_F31_03_the_pdf_is_read_up_to_the_limit_only()
    {
        var data = new byte[200_000];
        Assert.Equal(200_000, (await HtmlPrinter.ReadAtMostAsync(new MemoryStream(data), 200_000))!.Length);
        Assert.Null(await HtmlPrinter.ReadAtMostAsync(new MemoryStream(data), 199_999));
        var endless = new EndlessStream();
        Assert.Null(await HtmlPrinter.ReadAtMostAsync(endless, 1_000_000));
        Assert.InRange(endless.Given, 1_000_001, 1_200_000);
    }

    [Trait("Req", "F31")]
    [Theory] // U-F31-04: a page uses the files at the top of its own folder and in the folders there named "…_files", nothing else; nothing at all at a drive or share root or in Downloads itself
    [InlineData(@"C:\Docs\Letter\dot.png", @"C:\Docs\Letter\Quarterly letter.html", null, true)]
    [InlineData(@"C:\Docs\Letter\Quarterly letter_files\dot.png", @"C:\Docs\Letter\Quarterly letter.html", null, true)]
    [InlineData(@"C:\Docs\Letter\QUARTERLY LETTER_FILES\fonts\a.woff2", @"C:\Docs\Letter\Quarterly letter.html", null, true)]
    [InlineData(@"C:\Docs\Letter\page_files\dot.png", @"C:\Docs\Letter\Quarterly letter.html", null, true)] // saved as page.html, renamed since
    [InlineData(@"C:\Docs\Letter\images\dot.png", @"C:\Docs\Letter\Quarterly letter.html", null, false)]
    [InlineData(@"C:\Docs\Letter\files\dot.png", @"C:\Docs\Letter\Quarterly letter.html", null, false)]
    [InlineData(@"C:\Docs\Letter\page_files.png", @"C:\Docs\Letter\Quarterly letter.html", null, true)]
    [InlineData(@"C:\Docs\Letter\images\Quarterly letter_files\dot.png", @"C:\Docs\Letter\Quarterly letter.html", null, false)]
    [InlineData(@"C:\Docs\dot.png", @"C:\Docs\Letter\Quarterly letter.html", null, false)]
    [InlineData(@"D:\dot.png", @"C:\Docs\Letter\Quarterly letter.html", null, false)]
    [InlineData(@"C:\Docs\Letter2\page_files\dot.png", @"C:\Docs\Letter\page.htm", null, false)]
    [InlineData(@"C:\Docs\Letter\page_files\dot.png", @"C:\Docs\Letter\page.htm", null, true)]
    [InlineData(@"C:\dot.png", @"C:\page.html", null, false)]
    [InlineData(@"C:\page_files\dot.png", @"C:\page.html", null, false)]
    [InlineData(@"\\server\share\dot.png", @"\\server\share\page.html", null, false)]
    [InlineData(@"\\server\share\Letters\dot.png", @"\\server\share\Letters\page.html", null, true)]
    [InlineData(@"C:\Users\a\Downloads\dot.png", @"C:\Users\a\Downloads\page.html", @"C:\Users\a\Downloads", false)]
    [InlineData(@"C:\Users\a\Downloads\page_files\dot.png", @"C:\Users\a\Downloads\page.html", @"c:\users\A\downloads\", false)]
    [InlineData(@"C:\Users\a\Downloads\site\dot.png", @"C:\Users\a\Downloads\site\page.html", @"C:\Users\a\Downloads", true)]
    [InlineData(@"C:\Users\a\Documents\dot.png", @"C:\Users\a\Documents\page.html", @"C:\Users\a\Downloads", true)]
    public void U_F31_04_a_page_uses_its_own_files_only(string file, string page, string? downloads, bool expected)
    {
        Assert.Equal(expected, HtmlPrinter.MayUse(file, page, downloads));
    }

    [Trait("Req", "F31")]
    [Fact] // U-F31-05: the Downloads folder is the one Windows names for the user, moved or not
    public void U_F31_05_downloads_is_the_users_own()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
        var named = key?.GetValue("{374DE290-123F-4565-9164-39C4925E467B}", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        var expected = named is null ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads") : Environment.ExpandEnvironmentVariables(named);
        Assert.Equal(expected.TrimEnd('\\'), HtmlPrinter.DownloadsFolder()?.TrimEnd('\\'), ignoreCase: true);
    }

    sealed class EndlessStream : Stream
    {
        public long Given { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => Given; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            Given += count;
            return count;
        }
    }
}
