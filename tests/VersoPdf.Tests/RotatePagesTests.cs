using VersoPdf.Bridge;
using VersoPdf.Documents;
using Xunit;

namespace VersoPdf.Tests;

// F21, saved rotation: the message, the marked order and the qpdf arguments.
public class RotatePagesTests
{
    const string Origin = "https://versopdf-1.invalid";
    const string Source = Origin + "/pdfjs/web/viewer.html?file=/doc/1";

    static BridgeValidator Loaded()
    {
        var v = new BridgeValidator(Origin);
        Assert.True(v.Validate($"{{\"v\":1,\"type\":\"ready\",\"pdfjsVersion\":\"{BridgeValidator.PdfjsVersion}\"}}", Source).Accepted);
        Assert.True(v.Validate("{\"v\":1,\"type\":\"loaded\",\"numPages\":3,\"fingerprint\":\"0123456789abcdef0123456789abcdef\"}", Source).Accepted);
        return v;
    }

    [Trait("Req", "S1")]
    [Trait("Req", "F21")]
    [Fact] // U-F21-10: a count within the pages shown and one of two turns, nothing else
    public void U_F21_10_rotateRequest_is_closed_and_bounded()
    {
        static string Msg(string fields) => "{\"v\":1,\"type\":\"rotateRequest\"" + fields + "}";
        var v = Loaded();
        Assert.Equal(new RotateRequestMessage(1, 1), v.Validate(Msg(",\"count\":1,\"turns\":1"), Source).Message);
        Assert.Equal(new RotateRequestMessage(3, 3), v.Validate(Msg(",\"count\":3,\"turns\":3"), Source).Message);
        foreach (var bad in new[] { "", ",\"count\":1", ",\"turns\":1", ",\"count\":0,\"turns\":1", ",\"count\":4,\"turns\":1", ",\"count\":1,\"turns\":0",
            ",\"count\":1,\"turns\":2", ",\"count\":1,\"turns\":4", ",\"count\":1,\"turns\":-1", ",\"count\":1,\"turns\":\"1\"", ",\"count\":1,\"turns\":1,\"path\":\"a\"" })
            Assert.False(v.Validate(Msg(bad), Source).Accepted, bad);
        var early = new BridgeValidator(Origin);
        early.Validate($"{{\"v\":1,\"type\":\"ready\",\"pdfjsVersion\":\"{BridgeValidator.PdfjsVersion}\"}}", Source);
        Assert.False(early.Validate(Msg(",\"count\":1,\"turns\":1"), Source).Accepted);
    }

    [Trait("Req", "F21")]
    [Fact] // U-F21-11: a negative number is a page to turn, at its position; nothing hostile becomes a page
    public void U_F21_11_the_marked_order_gives_the_pages_and_the_positions()
    {
        var (pages, turned) = PageOrder.ReadTurned([5, -1, 2, 4, -4]);
        Assert.Equal([5, 1, 2, 4, 4], pages);
        Assert.Equal([2, 5], turned);
        Assert.False(PageOrder.Validate(PageOrder.ReadTurned([int.MinValue]).Pages, 5));
        Assert.False(PageOrder.Validate(PageOrder.ReadTurned([0]).Pages, 5));
        Assert.False(PageOrder.Validate(PageOrder.ReadTurned([-6]).Pages, 5));
    }

    [Trait("Req", "F21")]
    [Fact] // U-F21-12
    public void U_F21_12_the_arguments_turn_positions_of_the_new_order()
    {
        Assert.Equal(["in.pdf", "--pages", ".", "5,1-2,4,4", "--", "--rotate=+90:2,5", "out.pdf"], PageOrder.RotateArgs([5, 1, 2, 4, 4], [2, 5], 1));
        Assert.Equal(["in.pdf", "--pages", ".", "1-3", "--", "--rotate=+270:1-3", "out.pdf"], PageOrder.RotateArgs([1, 2, 3], [1, 2, 3], 3));
        Assert.ThrowsAny<ArgumentException>(() => PageOrder.RotateArgs([1], [], 1));
        Assert.ThrowsAny<ArgumentException>(() => PageOrder.RotateArgs([1], [1], 2));
    }
}
