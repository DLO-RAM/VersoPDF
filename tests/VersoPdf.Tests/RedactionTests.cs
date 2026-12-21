using System.IO.Compression;
using VersoPdf.App;
using VersoPdf.Bridge;
using VersoPdf.Documents;
using VersoPdf.Web;
using Xunit;

namespace VersoPdf.Tests;

// F28, the parts without qpdf or a page: U-F28-01..05.
public class RedactionTests
{
    [Trait("Req", "F28")]
    [Theory] // U-F28-01: what the file says is what the page drew, to the last pixel (predictor 15 of the PDF specification: the filters of PNG)
    [InlineData(1)]
    [InlineData(3)]
    public void U_F28_01_the_pixels_of_a_picture_are_kept_exactly(int colours)
    {
        const int width = 37, height = 29;
        var stride = width * colours;
        var pixels = new byte[stride * height];
        var random = new Random(28);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < stride; x++)
                pixels[y * stride + x] = (y % 4) switch { 0 => (byte)(x * 3), 1 => (byte)random.Next(256), 2 => pixels[(y - 1) * stride + x], _ => 0x80 }; // 0x80: the least signed value
        }
        var picture = PagePicture.FromPixels(5, width, height, 2.5, colours, pixels);
        Assert.Equal((5, width, height, 2.5, colours, false), (picture.Page, picture.Width, picture.Height, picture.Scale, picture.Colours, picture.Jpeg));
        using var z = new ZLibStream(new MemoryStream(picture.Data), CompressionMode.Decompress);
        var before = new byte[stride];
        var used = new HashSet<int>();
        for (var y = 0; y < height; y++)
        {
            var filter = z.ReadByte();
            used.Add(filter);
            var row = new byte[stride];
            z.ReadExactly(row);
            for (var x = 0; x < stride; x++) row[x] += filter switch { 0 => 0, 1 => x < colours ? (byte)0 : row[x - colours], 2 => before[x], _ => throw new InvalidDataException() };
            Assert.Equal(pixels.AsSpan(y * stride, stride).ToArray(), row);
            before = row;
        }
        Assert.Equal(-1, z.ReadByte());
        Assert.True(used.Count > 1, "one filter only");
        Assert.Throws<ArgumentException>(() => PagePicture.FromPixels(1, width, height, 1, colours, pixels.AsSpan(1)));
        Assert.Throws<ArgumentException>(() => PagePicture.FromPixels(1, width, height, 1, 2, pixels));
    }

    [Trait("Req", "F28")]
    [Theory] // U-F28-02
    [InlineData("3", 3)]
    [InlineData("2-3", 3, 2)]
    [InlineData("1, 3-5, 9", 9, 1, 3, 4, 5)]
    public void U_F28_02_page_numbers_are_grouped(string expected, params int[] pages) => Assert.Equal(expected, MainForm.PageRanges(pages));

    [Trait("Req", "F28")]
    [Fact] // U-F28-03: each thing the user must know is said, and only then
    public void U_F28_03_the_question_says_what_the_copy_holds_and_what_it_may_still_say()
    {
        var sound = new RedactionCheck(true, [], false);
        var plain = MainForm.RedactSummary([2], [2], 9, sound, repaired: false);
        Assert.Contains("in black: 2.", plain, StringComparison.Ordinal);
        Assert.Contains("Bookmarks, attachments, scripts", plain, StringComparison.Ordinal);
        Assert.Contains("anything that may be hidden in them", plain, StringComparison.Ordinal);
        foreach (var absent in new[] { "Warning", "share their content", "damaged" }) Assert.DoesNotContain(absent, plain, StringComparison.Ordinal);
        var all = MainForm.RedactSummary([2, 3], [2, 3, 5], 9, new RedactionCheck(true, [1, 7], true), repaired: true);
        Assert.Contains("in black: 2-3.", all, StringComparison.Ordinal);
        Assert.Contains("a page you marked: 5.", all, StringComparison.Ordinal);
        Assert.Contains("can still be read on these pages: 1, 7.", all, StringComparison.Ordinal);
        Assert.Contains("the name of the file says", all, StringComparison.Ordinal);
        Assert.Contains("damaged", all, StringComparison.Ordinal);
        var pictures = MainForm.RedactSummary([2], [1, 2, 3], 3, sound, repaired: false);
        Assert.Contains("Every page is now a picture", pictures, StringComparison.Ordinal);
        Assert.DoesNotContain("The other pages", pictures, StringComparison.Ordinal);
        Assert.DoesNotContain("share their content", pictures, StringComparison.Ordinal);
    }

    [Trait("Req", "S1")]
    [Trait("Req", "F28")]
    [Fact] // U-F28-04
    public void U_F28_04_the_messages_of_the_page_are_checked()
    {
        const string source = "https://versopdf-1.invalid/pdfjs/web/viewer.html?file=/doc/1";
        static string Msg(string type, string fields = "") => $"{{\"v\":1,\"type\":\"{type}\"{fields}}}";
        static string Ready(int id, int width, int height, string format, long size, int scale = 4_166_667) =>
            Msg("redactPageReady", $",\"requestId\":{id},\"width\":{width},\"height\":{height},\"scale\":{scale},\"format\":\"{format}\",\"size\":{size}");
        var v = new BridgeValidator("https://versopdf-1.invalid");
        BridgeResult Say(string message) => v.Validate(message, source);
        Assert.True(Say(Msg("ready", $",\"pdfjsVersion\":\"{BridgeValidator.PdfjsVersion}\"")).Accepted);
        Assert.False(Say(Msg("redactRequest")).Accepted);
        Assert.False(Say(Msg("redactPrint")).Accepted);
        Assert.False(Say(Msg("redactMarks", ",\"page\":1,\"count\":1")).Accepted);
        Assert.True(Say(Msg("loaded", ",\"numPages\":3,\"fingerprint\":\"0123456789abcdef0123456789abcdef\"")).Accepted);
        Assert.IsType<RedactRequestMessage>(Say(Msg("redactRequest")).Message);
        Assert.IsType<RedactPrintMessage>(Say(Msg("redactPrint")).Message);
        Assert.Equal(new RedactMarksMessage(3, 0), Say(Msg("redactMarks", ",\"page\":3,\"count\":0")).Message);
        foreach (var bad in new[] { "0,\"count\":1", "4,\"count\":1", "1,\"count\":-1", "1,\"count\":10001", "1,\"count\":1,\"more\":1" })
            Assert.False(Say(Msg("redactMarks", ",\"page\":" + bad)).Accepted, bad);

        Assert.False(Say(Ready(1, 100, 100, "grey", 10_000)).Accepted); // nothing was asked
        v.BeginRequest(1);
        foreach (var (w, h, format, size) in new[] { (0, 100, "grey", 0L), (10_001, 1, "grey", 10_001), (10_000, 10_000, "grey", 100_000_000), (100, 100, "grey", 9_999), (100, 100, "rgb", 10_000), (100, 100, "jpeg", 30_001), (100, 100, "jpeg", 3), (100, 100, "png", 10_000) })
            Assert.False(Say(Ready(1, w, h, format, size)).Accepted, $"{w} {h} {format} {size}");
        Assert.False(Say(Ready(1, 100, 100, "grey", 10_000, 0)).Accepted);
        Assert.False(Say(Ready(1, 100, 100, "grey", 10_000, 5_000_001)).Accepted);
        Assert.False(Say(Msg("redactPageWritten", ",\"requestId\":1")).Accepted);
        Assert.Equal(new RedactPageReadyMessage(1, 2480, 3508, 4_166_667, "rgb", 26_099_520), Say(Ready(1, 2480, 3508, "rgb", 26_099_520)).Message);
        Assert.False(Say(Ready(1, 2480, 3508, "rgb", 26_099_520)).Accepted);
        Assert.IsType<RedactPageWrittenMessage>(Say(Msg("redactPageWritten", ",\"requestId\":1")).Message);
        Assert.False(Say(Msg("redactPageWritten", ",\"requestId\":1")).Accepted);
        v.BeginRequest(2);
        Assert.False(Say(Msg("redactPageFailed", ",\"requestId\":1")).Accepted);
        Assert.IsType<RedactPageFailedMessage>(Say(Msg("redactPageFailed", ",\"requestId\":2")).Message);

        Assert.False(Say(Msg("redactFound", ",\"requestId\":2,\"page\":1")).Accepted);
        v.BeginRequest(3);
        Assert.Equal(new RedactFoundMessage(3, 2), Say(Msg("redactFound", ",\"requestId\":3,\"page\":2")).Message);
        Assert.False(Say(Msg("redactFound", ",\"requestId\":3,\"page\":4")).Accepted);
        Assert.False(Say(Msg("redactChecked", ",\"requestId\":3,\"ok\":1,\"inName\":false")).Accepted);
        Assert.Equal(new RedactCheckedMessage(3, true, false), Say(Msg("redactChecked", ",\"requestId\":3,\"ok\":true,\"inName\":false")).Message);
        Assert.False(Say(Msg("redactChecked", ",\"requestId\":3,\"ok\":true,\"inName\":false")).Accepted);
    }

    [Trait("Req", "S1")]
    [Trait("Req", "F28")]
    [Fact] // U-F28-05: only while the page checks it, and at an address nothing else can guess
    public void U_F28_05_the_copy_to_check_is_served_once_asked_for_and_no_longer()
    {
        using var dir = new TempDir();
        var web = Directory.CreateDirectory(Path.Combine(dir.Path, "web")).FullName;
        File.WriteAllText(Path.Combine(web, "manifest.json"), """{"files":[]}""");
        var bytes = "%PDF-1.7\n%%EOF"u8.ToArray();
        var server = new WebServer(web, 1, new DocumentSnapshot(7, @"C:\docs\a.pdf", bytes, bytes.Length, DateTime.UtcNow, new string('0', 64)));
        int Status(string path) => server.Handle(new WebRequest("GET", server.Origin + path, null)).StatusCode;
        var first = server.ServeCopy([1, 2, 3]);
        Assert.Matches("^/copy/[0-9a-f]{32}$", first);
        Assert.Equal(200, Status(first));
        Assert.Equal(404, Status("/copy/"));
        var second = server.ServeCopy([4]);
        Assert.NotEqual(first, second);
        Assert.Equal((404, 200), (Status(first), Status(second)));
        server.ServeCopy(null);
        Assert.Equal(404, Status(second));
    }
}
