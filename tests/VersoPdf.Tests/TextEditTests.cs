using System.Buffers.Binary;
using System.Text;
using VersoPdf.Bridge;
using VersoPdf.Documents;
using VersoPdf.Web;
using Xunit;

namespace VersoPdf.Tests;

// F24, host side: the page is not trusted (S1). Its messages follow one order, an edit is checked field by field, and what is served
// to it is one random address at a time.
public class TextEditTests
{
    const string Origin = "https://versopdf-1.invalid";
    const string Source = Origin + "/pdfjs/web/viewer.html?file=/doc/1";

    static BridgeValidator Loaded(int pages = 3)
    {
        var v = new BridgeValidator(Origin);
        Assert.True(v.Validate("""{"v":1,"type":"ready","pdfjsVersion":"6.5.438"}""", Source).Accepted);
        Assert.True(v.Validate($$"""{"v":1,"type":"loaded","numPages":{{pages}},"fingerprint":"0123456789abcdef0123456789abcdef"}""", Source).Accepted);
        return v;
    }

    static BridgeResult Send(BridgeValidator v, string fields) => v.Validate("{\"v\":1," + fields + "}", Source);

    [Trait("Req", "F24")]
    [Trait("Req", "S1")]
    [Fact] // U-F24-01
    public void U_F24_01_an_edit_goes_through_its_steps_in_order_once()
    {
        var v = Loaded();
        Assert.Equal(new TextModeRequestMessage(), Send(v, "\"type\":\"textModeRequest\"").Message);
        Assert.False(Send(v, "\"type\":\"textApply\",\"seq\":1,\"size\":100").Accepted);
        Assert.Equal(new TextPickMessage(1, 3), Send(v, "\"type\":\"textPick\",\"seq\":1,\"page\":3").Message);
        Assert.False(Send(v, "\"type\":\"textPick\",\"seq\":1,\"page\":3").Accepted);        // the same number again
        Assert.False(Send(v, "\"type\":\"textPick\",\"seq\":2,\"page\":4").Accepted);        // no such page
        Assert.False(Send(v, "\"type\":\"textWritten\",\"seq\":1").Accepted);
        Assert.False(Send(v, "\"type\":\"textApply\",\"seq\":2,\"size\":100").Accepted);     // another edit
        Assert.Equal(new TextApplyMessage(1, 100), Send(v, "\"type\":\"textApply\",\"seq\":1,\"size\":100").Message);
        Assert.False(Send(v, "\"type\":\"textApply\",\"seq\":1,\"size\":100").Accepted);
        Assert.False(Send(v, "\"type\":\"textVerified\",\"seq\":1,\"ok\":true").Accepted);   // before the bytes
        Assert.Equal(new TextWrittenMessage(1), Send(v, "\"type\":\"textWritten\",\"seq\":1").Message);
        Assert.Equal(new TextVerifiedMessage(1, false), Send(v, "\"type\":\"textVerified\",\"seq\":1,\"ok\":false").Message);
        Assert.True(Send(v, "\"type\":\"textApply\",\"seq\":1,\"size\":100").Accepted);      // refused: the user changes the text and applies it again
        v.EndTextEdit();                                                                      // the host gave up: likewise
        Assert.True(Send(v, "\"type\":\"textApply\",\"seq\":1,\"size\":100").Accepted);
    }

    [Trait("Req", "F24")]
    [Trait("Req", "S1")]
    [Theory] // U-F24-02: closed schema and bounds
    [InlineData("\"type\":\"textPick\",\"seq\":0,\"page\":1")]
    [InlineData("\"type\":\"textPick\",\"seq\":1,\"page\":1,\"path\":\"C:\\\\x\"")]
    [InlineData("\"type\":\"textState\",\"editing\":1,\"changed\":false")]
    [InlineData("\"type\":\"textRefused\",\"reason\":\"because\"")]
    [InlineData("\"type\":\"textApply\",\"seq\":1,\"size\":67108865")]
    [InlineData("\"type\":\"textModeRequest\",\"on\":true")]
    public void U_F24_02_messages_outside_the_schema_are_refused(string fields)
    {
        var v = Loaded();
        Send(v, "\"type\":\"textPick\",\"seq\":1,\"page\":1");
        Assert.False(Send(v, fields).Accepted);
    }

    const string Line = """{"x":72,"x1":200,"y":700,"text":"New text"}""";

    static string Header(string page = "1", string box = "[0,0,612,792]", string font = "\"Calibri\"", string size = "12", string colour = "\"#102030\"", string lines = Line, string extra = "") =>
        $$"""{"page":{{page}},"box":{{box}},"font":{{font}},"bold":false,"size":{{size}},"colour":{{colour}},"lines":[{{lines}}]{{extra}}}""";

    static byte[] Payload(string header, string content = "q Q")
    {
        var head = Encoding.UTF8.GetBytes(header);
        var bytes = new byte[4 + head.Length + content.Length];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, head.Length);
        head.CopyTo(bytes, 4);
        Encoding.Latin1.GetBytes(content).CopyTo(bytes, 4 + head.Length);
        return bytes;
    }

    [Trait("Req", "F24")]
    [Fact] // U-F24-03
    public void U_F24_03_a_valid_edit_is_read_with_its_content()
    {
        var edit = TextEdit.Read(Payload(Header()), pages: 3);
        Assert.NotNull(edit);
        Assert.Equal((1, 612d, 792d, "Calibri", 12d, "#102030"), (edit.Page, edit.Width, edit.Height, edit.Font, edit.Size, edit.Colour));
        Assert.Equal(new TextEditLine(72, 200, 700, "New text"), Assert.Single(edit.Lines));
        Assert.Equal("q Q", Encoding.Latin1.GetString(edit.Content));
        Assert.Empty(TextEdit.Read(Payload(Header(lines: "")), 3)!.Lines); // the paragraph is removed
    }

    [Trait("Req", "F24")]
    [Trait("Req", "S1")]
    [Fact] // U-F24-04
    public void U_F24_04_anything_out_of_bounds_is_refused()
    {
        string[] bad =
        [
            Header(page: "0"), Header(page: "4"), Header(box: "[0,0,612]"), Header(box: "[0,0,0,792]"), Header(box: "[0,0,1e9,792]"),
            Header(font: "\"x\\\");}*{}\""), Header(font: "\"\""), Header(font: "null"), Header(size: "0"), Header(size: "1e300"),
            Header(colour: "\"red\""), Header(colour: "\"#10203\""), Header(lines: Line.Replace("New", "New\\n")), Header(lines: Line.Replace("700", "\"700\"")),
            Header(lines: string.Join(',', Enumerable.Repeat(Line, TextEdit.MaxLines + 1))), Header(lines: Line.Replace("New text", new string('a', TextEdit.MaxLineLength + 1))),
            Header(extra: ",\"path\":\"C:\\\\x\""), "[]", "{", "{}",
        ];
        Assert.All(bad, h => Assert.Null(TextEdit.Read(Payload(h), 3)));
        Assert.Null(TextEdit.Read([], 3));
        Assert.Null(TextEdit.Read([255, 255, 255, 127, 0, 0, 0, 0], 3)); // a length past the end
        Assert.Null(TextEdit.Read([255, 255, 255, 255, 0, 0, 0, 0], 3)); // a negative one
    }

    [Trait("Req", "F24")]
    [Trait("Req", "S1")]
    [Fact] // U-F24-05: what the user typed is text, never markup
    public void U_F24_05_the_printed_page_holds_the_text_escaped_at_its_place()
    {
        var edit = TextEdit.Read(Payload(Header(box: "[10,20,310,420]", lines: Line.Replace("New text", "<script>alert(1)</script> & \\\"it\\\""))), 3)!;
        var html = edit.ToHtml();
        Assert.DoesNotContain("<script", html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt; &amp; &quot;it&quot;", html);
        Assert.Contains("<text x=\"62\" y=\"-280\">", html);                  // from the box's top left corner, y downwards
        Assert.Contains("src:local(\"Calibri\")", html);
    }

    [Trait("Req", "F24")]
    [Fact] // U-F24-06: names are written as PDF names, whatever they hold
    public void U_F24_06_the_paragraph_describes_itself_for_the_next_edit()
    {
        var edit = TextEdit.Read(Payload(Header(font: "\"Franklin Gothic (Book)\"", colour: "\"#ff0080\"")), 3)!;
        Assert.Equal("/VersoText << /Font /Franklin#20Gothic#20#28Book#29 /Size 12 /Bold false /Colour [1 0 0.502] /Lines [72 200 700] >> BDC", edit.ToMarkedContent());
    }

    [Trait("Req", "F24")]
    [Trait("Req", "S2")]
    [Fact] // U-F24-07
    public void U_F24_07_one_random_address_is_served_at_a_time()
    {
        var root = Directory.CreateTempSubdirectory("versopdf-tests-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "manifest.json"), "{\"files\":[]}");
            var server = new WebServer(root, "versopdf-1.invalid", new DocumentSnapshot(1, @"C:\a.pdf", [1], 1, default, ""));
            int Status(string path) => server.Handle(new WebRequest("GET", "https://versopdf-1.invalid" + path)).StatusCode;
            var first = server.ServeTextEdit([1, 2, 3]);
            Assert.Matches("^/edit/[0-9a-f]{32}$", first);
            Assert.Equal(200, Status(first));
            var second = server.ServeTextEdit([4], "application/pdf");
            Assert.NotEqual(first, second);
            Assert.Equal((404, 200), (Status(first), Status(second)));
            Assert.Equal(404, Status("/edit/"));
            server.ServeTextEdit(null);
            Assert.Equal(404, Status(second));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
