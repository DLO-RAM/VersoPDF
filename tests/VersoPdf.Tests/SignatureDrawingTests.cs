using System.Drawing;
using VersoPdf.Signatures;
using Xunit;

namespace VersoPdf.Tests;

// F32: a signature made in the application. API:
//   static class SignatureDrawing : const int Scale (output pixels per logical pixel of the pad) ; Color Black, Blue ;
//     IReadOnlyList<string> HandwritingFonts() (installed ones, in order of preference) ;
//     byte[]? FromStrokes(IReadOnlyList<IReadOnlyList<PointF>> strokes, Color ink) (pad coordinates; null without ink) ;
//     byte[]? FromName(string name, string fontFamily, Color ink) (null for a blank name)
//   PNG, transparent background, cropped to the ink with a small margin, every visible pixel of the ink's colour (no ClearType
//   fringe), at Scale times the pad (never a capture of the screen).
//   SignatureStore.Save(byte[] png, string name) -> SignatureImage? ; SignatureNames.ValidateNew(string name, string? directory)
public class SignatureDrawingTests
{
    static Bitmap Decode(byte[] png)
    {
        Assert.True(png is [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..], "not a PNG");
        using var stream = new MemoryStream(png);
        return new Bitmap(stream);
    }

    // Every pixel that shows (alpha > 0) has the ink's colour, within what its alpha keeps of it; the four corners are fully transparent; the ink reaches near every edge.
    static void AssertInkOnly(Bitmap b, Color ink)
    {
        var inkPixels = 0;
        int left = b.Width, right = -1, top = b.Height, bottom = -1;
        for (var y = 0; y < b.Height; y++)
        {
            for (var x = 0; x < b.Width; x++)
            {
                var p = b.GetPixel(x, y);
                if (p.A == 0) continue;
                // A faint edge pixel loses precision in its colour (stored premultiplied); a ClearType fringe is opaque and off-colour.
                var tolerance = 2 + 128 / p.A;
                Assert.True(Math.Abs(p.R - ink.R) <= tolerance && Math.Abs(p.G - ink.G) <= tolerance && Math.Abs(p.B - ink.B) <= tolerance, $"pixel ({x},{y}) is #{p.R:x2}{p.G:x2}{p.B:x2} alpha {p.A}, not the ink");
                inkPixels++;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
            }
        }
        Assert.True(inkPixels > 50, "almost no ink");
        foreach (var (x, y) in new[] { (0, 0), (b.Width - 1, 0), (0, b.Height - 1), (b.Width - 1, b.Height - 1) })
            Assert.Equal(0, b.GetPixel(x, y).A);
        var margin = Math.Max(b.Width, b.Height) / 4;
        Assert.True(left < margin && b.Width - 1 - right < margin && top < margin && b.Height - 1 - bottom < margin, $"not cropped to the ink: ink in ({left},{top})-({right},{bottom}) of {b.Width}x{b.Height}");
    }

    [Trait("Req", "F32")]
    [Fact] // U-F32-01: a typed name in a handwriting font: a PNG of the ink alone, cropped, no ClearType fringe
    public void U_F32_01_a_typed_name_gives_a_transparent_png_of_the_ink()
    {
        var font = SignatureDrawing.HandwritingFonts()[0];
        using var b = Decode(SignatureDrawing.FromName("Jane Doe", font, SignatureDrawing.Blue)!);
        AssertInkOnly(b, SignatureDrawing.Blue);
        Assert.True(b.Width > b.Height, $"{b.Width}x{b.Height}");
    }

    [Trait("Req", "F32")]
    [Theory] // U-F32-02: no name, no signature
    [InlineData("")]
    [InlineData("   ")]
    public void U_F32_02_a_blank_name_gives_nothing(string name) =>
        Assert.Null(SignatureDrawing.FromName(name, SignatureDrawing.HandwritingFonts()[0], SignatureDrawing.Black));

    [Trait("Req", "F32")]
    [Fact] // U-F32-03: strokes drawn on the pad: the ink alone, cropped, at Scale times the pad (5 cm at about 300 dpi for a full-width line)
    public void U_F32_03_strokes_give_a_transparent_png_at_a_fixed_resolution()
    {
        PointF[] stroke = [new(20, 120), new(80, 60), new(140, 130), new(220, 70), new(320, 110), new(420, 80), new(500, 100)];
        using var b = Decode(SignatureDrawing.FromStrokes([stroke], SignatureDrawing.Black)!);
        AssertInkOnly(b, SignatureDrawing.Black);
        Assert.True(b.Width >= (500 - 20) * SignatureDrawing.Scale, $"width {b.Width} for 480 pad pixels");
        Assert.True(b.Width >= 590, "below 300 dpi at 5 cm");
    }

    [Trait("Req", "F32")]
    [Fact] // U-F32-04: a single tap is a dot; no stroke, or only empty ones, is no signature
    public void U_F32_04_a_tap_is_a_dot_and_no_stroke_is_nothing()
    {
        using var dot = Decode(SignatureDrawing.FromStrokes([[new PointF(50, 50)]], SignatureDrawing.Black)!);
        Assert.Contains(Enumerable.Range(0, dot.Width), x => dot.GetPixel(x, dot.Height / 2).A > 0);
        Assert.Null(SignatureDrawing.FromStrokes([], SignatureDrawing.Black));
        Assert.Null(SignatureDrawing.FromStrokes([[]], SignatureDrawing.Black));
    }

    [Trait("Req", "F32")]
    [Fact] // U-F32-05: the fonts offered are installed ones, in the order of preference, Windows' own first when Office's are absent
    public void U_F32_05_the_handwriting_fonts_are_installed_ones()
    {
        using var installed = new System.Drawing.Text.InstalledFontCollection();
        var names = installed.Families.Select(f => f.Name).ToHashSet();
        var fonts = SignatureDrawing.HandwritingFonts();
        Assert.NotEmpty(fonts);
        Assert.All(fonts, f => Assert.Contains(f, names));
        Assert.Equal(fonts.Distinct().Count(), fonts.Count);
        Assert.Equal("Segoe Script", fonts[0]);
    }

    [Trait("Req", "F32")]
    [Fact] // U-F32-06: a very long name stays within the largest side, proportions kept
    public void U_F32_06_a_long_name_is_bounded()
    {
        using var b = Decode(SignatureDrawing.FromName(new string('W', 300), "Segoe Script", SignatureDrawing.Black)!);
        Assert.True(Math.Max(b.Width, b.Height) <= SignatureDrawing.MaxSide, $"{b.Width}x{b.Height}");
    }
}

public sealed class SignatureSaveTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "verso-sigsave-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    static byte[] Png() => SignatureDrawing.FromStrokes([[new PointF(10, 10), new PointF(60, 40)]], SignatureDrawing.Black)!;

    [Trait("Req", "F32")]
    [Fact] // U-F32-07: saved under its name as a PNG; the same name again gets "(2)", never over the first; listed with its label
    public void U_F32_07_saved_under_its_name_never_over_another()
    {
        var store = new SignatureStore(_dir);
        var first = store.Save(Png(), "Jane Doe");
        var second = store.Save(Png(), "Jane Doe");
        Assert.Equal("Jane Doe.png", first!.DisplayName);
        Assert.Equal("Jane Doe (2).png", second!.DisplayName);
        Assert.Equal(["Jane Doe", "Jane Doe (2)"], store.List().Select(s => s.Label).Order());
        Assert.Equal(Png().Length, new FileInfo(Path.Combine(_dir, "Jane Doe.png")).Length);
    }

    [Trait("Req", "F32")]
    [Fact] // U-F32-08: what is not a PNG, too large, or under a name Windows refuses, is not saved, and leaves no file
    public void U_F32_08_bad_content_or_name_is_not_saved()
    {
        var store = new SignatureStore(_dir);
        Assert.Null(store.Save([1, 2, 3], "x"));
        Assert.Null(store.Save([.. Png(), .. new byte[SignatureStore.MaxBytes]], "big"));
        Assert.Null(store.Save(Png(), "a/b"));
        Assert.Null(store.Save(Png(), "CON"));
        Assert.Null(store.Save(Png(), " edge"));
        Assert.Null(store.Save(Png(), ""));
        Assert.False(Directory.Exists(_dir) && Directory.EnumerateFiles(_dir).Any(), "a file was left");
    }

    [Trait("Req", "F32")]
    [Theory] // U-F32-09: the name of a new signature: the rules of a rename, except that a name already taken is allowed (the store adds "(2)")
    [InlineData("Jane", SignatureNameCheck.Ok)]
    [InlineData("", SignatureNameCheck.Empty)]
    [InlineData("a:b", SignatureNameCheck.Char)]
    [InlineData("LPT1", SignatureNameCheck.Reserved)]
    [InlineData("name.", SignatureNameCheck.Edges)]
    public void U_F32_09_the_name_of_a_new_signature(string name, SignatureNameCheck expected) =>
        Assert.Equal(expected, SignatureNames.ValidateNew(name));
}
