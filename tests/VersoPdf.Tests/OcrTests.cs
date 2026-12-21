using System.Globalization;
using System.Text.RegularExpressions;
using VersoPdf.Bridge;
using VersoPdf.Ocr;
using Xunit;

namespace VersoPdf.Tests;

// F27: where each word goes, the direction and the language of a page, and the messages.
public class OcrTests
{
    static OcrPage Page(double? angle, params OcrWord[] words) => new([words], angle);

    // The words of a content stream: text, origin, direction, size and width on the page; without the space that ends a page of one line (U-F27-09).
    static List<(string Text, double X, double Y, double Dx, double Dy, double Size, double Width)> Read(OcrContent? content)
    {
        var all = ReadAll(content);
        return all is [.., { Text: " " }] ? all[..^1] : all;
    }

    static List<(string Text, double X, double Y, double Dx, double Dy, double Size, double Width)> ReadAll(OcrContent? content)
    {
        Assert.NotNull(content);
        double N(string s) => double.Parse(s, CultureInfo.InvariantCulture);
        return [.. Regex.Matches(content.Commands, @"/F(\d+) (\S+) Tf (\S+) Tc (\S+) (\S+) (\S+) (\S+) (\S+) (\S+) Tm <([0-9A-F]+)> Tj").Select(m =>
        {
            var text = string.Concat(Enumerable.Range(0, m.Groups[10].Length / 4).Select(i => (char)Convert.ToInt32(m.Groups[10].Value.Substring(4 * i, 4), 16)));
            return (text, N(m.Groups[8].Value), N(m.Groups[9].Value), N(m.Groups[4].Value), N(m.Groups[5].Value), N(m.Groups[2].Value), text.Length * (N(m.Groups[1].Value) / 1000 * N(m.Groups[2].Value) + N(m.Groups[3].Value)));
        })];
    }

    [Trait("Req", "F27")]
    [Theory] // U-F27-01: a page of 200 x 100 at (10, 20), drawn at 5 pixels per point; the word is at 20 points from the left and 30 from the top as shown
    [InlineData(0, 10 + 20, 20 + 100 - 30, 1, 0)]
    [InlineData(90, 10 + 30, 20 + 20, 0, 1)]
    [InlineData(180, 10 + 200 - 20, 20 + 30, -1, 0)]
    [InlineData(270, 10 + 200 - 30, 20 + 100 - 20, 0, -1)]
    public void U_F27_01_a_word_lands_where_it_is_shown(int rotate, double x, double y, double dx, double dy)
    {
        var (width, height) = rotate % 180 == 0 ? (1000, 500) : (500, 1000);
        // "Ab": no letter below the line, so the bottom of the box is the baseline.
        var word = Assert.Single(Read(OcrLayout.Content(Page(0, new OcrWord("Ab", 100, 150 - 36, 80, 36)), width, height, 0, new PageBox(10, 20, 210, 120, rotate), "/F")));
        Assert.Equal("Ab", word.Text);
        Assert.Equal(x, word.X, 2);
        Assert.Equal(y, word.Y, 2);
        Assert.Equal(dx, word.Dx, 4);
        Assert.Equal(dy, word.Dy, 4);
        Assert.Equal(16, word.Width, 2);          // 80 pixels
        Assert.Equal(36 / 0.72 / 5, word.Size, 2);
    }

    [Trait("Req", "F27")]
    [Theory] // U-F27-02: the picture turned by the host to be read: the word goes back to its place on the page as shown
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void U_F27_02_a_page_read_after_a_turn_is_placed_as_it_lies(int turns)
    {
        // The middle of a word on the shown page (1000 x 500), and where it is once the picture is turned.
        const double u = 300, v = 120;
        var (a, b) = turns switch { 1 => (500 - v, u), 2 => (1000 - u, 500 - v), _ => (v, 1000 - u) };
        var word = Assert.Single(Read(OcrLayout.Content(Page(0, new OcrWord("xx", a - 20, b - 25, 40, 25)), 1000, 500, turns, new PageBox(0, 0, 200, 100, 0), "/F")));
        var middle = (X: word.X + word.Dx * word.Width / 2, Y: word.Y + word.Dy * word.Width / 2);
        Assert.Equal(u / 5, middle.X, 2);
        Assert.Equal(100 - v / 5, middle.Y, 2);
        var (dx, dy) = turns switch { 1 => (0, 1), 2 => (-1, 0), _ => (0, -1) }; // the text as it lies: read upwards, upside down, downwards
        Assert.Equal((double)dx, word.Dx, 4);
        Assert.Equal((double)dy, word.Dy, 4);
    }

    [Trait("Req", "F27")]
    [Fact] // U-F27-03: leaning 10 degrees clockwise: the boxes are those of the straightened picture
    public void U_F27_03_a_leaning_line_is_followed()
    {
        var words = Read(OcrLayout.Content(Page(10, new OcrWord("xx", 480, 225, 40, 25), new OcrWord("xx", 680, 225, 40, 25)), 1000, 500, 0, new PageBox(0, 0, 200, 100, 0), "/F"));
        Assert.Equal(3, words.Count); // the space between them
        Assert.Equal(" ", words[1].Text);
        foreach (var w in words)
        {
            Assert.Equal(Math.Cos(10 * Math.PI / 180), w.Dx, 4);
            Assert.Equal(-Math.Sin(10 * Math.PI / 180), w.Dy, 4); // down to the right, as shown
        }
        Assert.Equal(40, Math.Sqrt(Math.Pow(words[2].X - words[0].X, 2) + Math.Pow(words[2].Y - words[0].Y, 2)), 2); // 200 pixels apart
    }

    [Trait("Req", "F27")]
    [Fact] // U-F27-04: any character, whole; nothing to write is said
    public void U_F27_04_characters_are_kept_and_noise_is_left_out()
    {
        var box = new PageBox(0, 0, 200, 100, 0);
        Assert.Equal(["Zürich", " ", "œuvre€", " ", "😀"], Read(OcrLayout.Content(Page(0, new OcrWord("Zürich", 0, 0, 60, 20), new OcrWord("œu\u0007vre€", 70, 0, 60, 20), new OcrWord("😀\ud800", 140, 0, 20, 20)), 1000, 500, 0, box, "/F")).Select(w => w.Text));
        Assert.Null(OcrLayout.Content(Page(0, new OcrWord("\u0007", 0, 0, 10, 10), new OcrWord("a", 0, 0, 0, 10)), 1000, 500, 0, box, "/F"));
        Assert.Null(OcrLayout.Content(new OcrPage([], 0), 1000, 500, 0, box, "/F"));
    }

    [Trait("Req", "F27")]
    [Fact] // U-F27-09: MuPDF skips unseen text whose box has no height: the only line of a page ends with a space a little lower
    public void U_F27_09_the_text_of_a_page_is_never_all_on_one_level()
    {
        var box = new PageBox(0, 0, 200, 100, 0);
        var one = ReadAll(OcrLayout.Content(Page(0, new OcrWord("Total", 0, 0, 60, 20)), 1000, 500, 0, box, "/F"));
        Assert.Equal(["Total", " "], one.Select(w => w.Text));
        Assert.InRange(one[0].Y - one[1].Y, 0.1, 4);
        Assert.Equal(2, ReadAll(OcrLayout.Content(new OcrPage([[new OcrWord("Total", 0, 0, 60, 20)], [new OcrWord("Sum", 0, 60, 60, 20)]], 0), 1000, 500, 0, box, "/F")).Count);
    }

    [Trait("Req", "F27")]
    [Theory] // U-F27-10: pdf.js forgets the space after a word that reaches the next one
    [InlineData(30)]
    [InlineData(6)]
    [InlineData(0)]
    [InlineData(-5)]
    public void U_F27_10_a_word_never_reaches_the_next_one(double gap)
    {
        var words = Read(OcrLayout.Content(Page(0, new OcrWord("Illinois", 100, 100, 97, 36), new OcrWord("MW", 197 + gap, 100, 90, 36)), 1000, 500, 0, new PageBox(0, 0, 200, 100, 0), "/F"));
        Assert.Equal(["Illinois", " ", "MW"], words.Select(w => w.Text));
        Assert.True(words[2].X - words[0].X - words[0].Width > 0.05 * words[0].Size, $"{words[0]} {words[2]}");
    }

    static OcrPage Text(double? angle, string text) => new([[.. text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select((w, i) => new OcrWord(w, 50 * i, 0, 40, 20))]], angle);

    [Trait("Req", "F27")]
    [Theory] // U-F27-05: the direction that gives words, and only when the first one does not
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task U_F27_05_a_page_on_its_side_is_turned_until_it_reads(int lying)
    {
        // One dark pixel in the top left corner when the page is upright.
        var upright = new byte[6];
        upright[0] = 9;
        var (grey, width, height) = OcrReader.Turn(upright, 3, 2, (4 - lying) % 4);
        var asked = 0;
        var reader = new OcrReader(["en-US"], (g, w, h, _, _) =>
        {
            asked++;
            return Task.FromResult(w == 3 && g[0] == 9 ? Text(0, "The annual report of the fund") : Text(null, "ll i"));
        });
        var read = await reader.ReadAsync(grey, width, height, TestContext.Current.CancellationToken);
        Assert.Equal(lying, read.Turns);
        Assert.Equal(6, read.Page!.Lines[0].Count);
        Assert.Equal(lying == 0 ? 1 : 4, asked);
    }

    [Trait("Req", "F27")]
    [Fact] // U-F27-08: upside down, the engine finds a direction and words, none of them real; a table without small words is left as it lies unless another way up is clearly better
    public async Task U_F27_08_an_upside_down_page_is_known_by_its_words()
    {
        const string wrong = "6moqwexn pue eaueo Kweueno JO e6ed quen swap wes sem puru uod91 lenuue eqL";
        // The dark pixel is in the first corner as the page lies, in the last one when it is upside down; stray letters on its sides.
        static Task<OcrPage> Read(byte[] grey, string asItLies, string turned) => Task.FromResult(Text(0.5, grey[0] == 9 ? asItLies : grey[^1] == 9 ? turned : "o c O 3 o c"));
        var grey = new byte[] { 9, 0, 0, 0, 0, 0 };
        var upsideDown = await new OcrReader(["en-US"], (g, _, _, _, _) => Read(g, wrong, "The annual report of the fund was sent to the clients in March")).ReadAsync(grey, 3, 2, TestContext.Current.CancellationToken);
        Assert.Equal(2, upsideDown.Turns);
        Assert.Equal("annual", upsideDown.Page!.Lines[0][1].Text);
        var table = await new OcrReader(["en-US"], (g, _, _, _, _) => Read(g, "Nestle 4.2 Roche 3.9 Novartis 3.1 Cash 12", "suenon eqooh eisen acedo moral tenor louver")).ReadAsync(grey, 3, 2, TestContext.Current.CancellationToken);
        Assert.Equal(0, table.Turns);
        var upright = await new OcrReader(["en-US"], (g, _, _, _, _) => g[0] == 9 ? Read(g, "The note of the board is in the file", "") : throw new InvalidOperationException("read twice")).ReadAsync(grey, 3, 2, TestContext.Current.CancellationToken);
        Assert.Equal(0, upright.Turns);
    }

    [Trait("Req", "F27")]
    [Fact] // U-F27-06: an installed language that the page is written in is used, and kept for the next page; another one is never invented
    public async Task U_F27_06_the_language_of_the_page_is_used_when_it_is_installed()
    {
        var french = Text(0, "Le comite des risques et la direction dans une note pour le conseil");
        var used = new List<string>();
        Task<OcrPage> Engine(byte[] g, int w, int h, string language, CancellationToken c)
        {
            used.Add(language);
            return Task.FromResult(french);
        }
        var both = new OcrReader(["en-US", "fr-CH"], Engine);
        Assert.Equal("fr-CH", (await both.ReadAsync(new byte[6], 3, 2, TestContext.Current.CancellationToken)).Language);
        await both.ReadAsync(new byte[6], 3, 2, TestContext.Current.CancellationToken);
        Assert.Equal(["en-US", "fr-CH", "fr-CH"], used);
        Assert.Equal("en-US", (await new OcrReader(["en-US"], Engine).ReadAsync(new byte[6], 3, 2, TestContext.Current.CancellationToken)).Language);
        Assert.Null(OcrReader.Guess(Text(0, "4.2 % 2026 EUR")));
        Assert.Equal("de", OcrReader.Guess(Text(0, "Der Fonds und die Auswahl der Emittenten ist gut")));
    }

    [Trait("Req", "S1")]
    [Trait("Req", "F27")]
    [Fact] // U-F27-07: closed, bounded, and only as answers to the page asked for
    public void U_F27_07_the_messages_are_closed_and_in_order()
    {
        const string source = "https://versopdf-1.invalid/pdfjs/web/viewer.html?file=/doc/1";
        static string Msg(string type, string fields = "") => $"{{\"v\":1,\"type\":\"{type}\"{fields}}}";
        var v = new BridgeValidator("https://versopdf-1.invalid");
        Assert.True(v.Validate(Msg("ready", $",\"pdfjsVersion\":\"{BridgeValidator.PdfjsVersion}\""), source).Accepted);
        Assert.False(v.Validate(Msg("ocrRequest"), source).Accepted);
        Assert.True(v.Validate(Msg("loaded", ",\"numPages\":3,\"fingerprint\":\"0123456789abcdef0123456789abcdef\""), source).Accepted);
        Assert.IsType<OcrRequestMessage>(v.Validate(Msg("ocrRequest"), source).Message);
        Assert.False(v.Validate(Msg("ocrRequest", ",\"page\":1"), source).Accepted);
        Assert.False(v.Validate(Msg("ocrPageReady", ",\"requestId\":1,\"width\":100,\"height\":100"), source).Accepted); // nothing was asked
        v.BeginRequest(1);
        foreach (var bad in new[] { "0,\"height\":100", "10001,\"height\":100", "100,\"height\":0", "10000,\"height\":10000", "1.5,\"height\":100" })
            Assert.False(v.Validate(Msg("ocrPageReady", ",\"requestId\":1,\"width\":" + bad), source).Accepted, bad);
        Assert.False(v.Validate(Msg("ocrPageWritten", ",\"requestId\":1"), source).Accepted);
        Assert.Equal(new OcrPageReadyMessage(1, 2480, 3508), v.Validate(Msg("ocrPageReady", ",\"requestId\":1,\"width\":2480,\"height\":3508"), source).Message);
        Assert.IsType<OcrPageWrittenMessage>(v.Validate(Msg("ocrPageWritten", ",\"requestId\":1"), source).Message);
        Assert.False(v.Validate(Msg("ocrPageWritten", ",\"requestId\":1"), source).Accepted);
        v.BeginRequest(2);
        Assert.False(v.Validate(Msg("ocrPageFailed", ",\"requestId\":2,\"reason\":\"other\""), source).Accepted);
        Assert.Equal(new OcrPageFailedMessage(2, "hasText"), v.Validate(Msg("ocrPageFailed", ",\"requestId\":2,\"reason\":\"hasText\""), source).Message);
    }
}
