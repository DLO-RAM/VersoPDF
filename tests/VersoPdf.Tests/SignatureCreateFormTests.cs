using System.Drawing;
using System.Runtime.InteropServices;
using VersoPdf.App;
using VersoPdf.Signatures;
using Xunit;

namespace VersoPdf.Tests;

// F32: the dialog that creates a signature (IUserPrompt.AskNewSignature). API: SignatureCreateForm(IReadOnlyList<string> fonts) ;
// SignatureDraft? Draft (after Save) ; internal: Pad (SignaturePad: Strokes, HasInk, Undo(), Clear()), CanSave, NameProblem,
// SetMode(bool typing), SetInk(Color), Type(string), SelectStyle(int), SetSignatureName(string).
// Drawing is real mouse input sent to the pad's window, on a desktop of the test's own (PrivateDesktop).
public class SignatureCreateFormTests
{
    const int WM_MOUSEMOVE = 0x0200;
    const int WM_LBUTTONDOWN = 0x0201;
    const int WM_LBUTTONUP = 0x0202;
    const int MK_LBUTTON = 0x0001;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    static extern nint SendMessage(nint window, int message, nint w, nint l);

    static nint At(int x, int y) => (y << 16) | (x & 0xFFFF);

    static void Drag(Control pad, params (int X, int Y)[] points)
    {
        SendMessage(pad.Handle, WM_LBUTTONDOWN, MK_LBUTTON, At(points[0].X, points[0].Y));
        foreach (var (x, y) in points.Skip(1)) SendMessage(pad.Handle, WM_MOUSEMOVE, MK_LBUTTON, At(x, y));
        SendMessage(pad.Handle, WM_LBUTTONUP, 0, At(points[^1].X, points[^1].Y));
        Application.DoEvents();
    }

    static SignatureCreateForm Shown()
    {
        var form = new SignatureCreateForm(SignatureDrawing.HandwritingFonts()) { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        form.Show();
        Application.DoEvents();
        return form;
    }

    static Bitmap Decode(byte[] png)
    {
        using var stream = new MemoryStream(png);
        return new Bitmap(stream);
    }

    static Color Opaque(Bitmap b)
    {
        for (var y = 0; y < b.Height; y++)
        {
            for (var x = 0; x < b.Width; x++)
            {
                if (b.GetPixel(x, y) is { A: 255 } p) return p;
            }
        }
        throw new InvalidOperationException("no opaque pixel");
    }

    [Trait("Req", "F32")]
    [Fact] // U-F32-10: a drag on the pad is a stroke; Save gives a PNG of it, at the output scale, under the default name
    public void U_F32_10_a_drag_on_the_pad_is_saved_as_the_signature() => PrivateDesktop.Run(() =>
    {
        using var form = Shown();
        Assert.False(form.CanSave);
        Drag(form.Pad, (20, 100), (80, 40), (140, 110), (200, 50), (260, 100));
        var stroke = Assert.Single(form.Pad.Strokes);
        Assert.True(stroke.Count >= 5, $"{stroke.Count} points");
        Assert.True(form.CanSave);
        ((Button)form.AcceptButton!).PerformClick();
        var draft = Assert.IsType<SignatureDraft>(form.Draft);
        Assert.Equal("My signature", draft.Name);
        using var b = Decode(draft.Png);
        var logicalWidth = (260 - 20) * 96f / form.Pad.DeviceDpi;
        Assert.True(b.Width >= logicalWidth * SignatureDrawing.Scale, $"width {b.Width} for {logicalWidth} logical pixels");
        Assert.Equal(0, b.GetPixel(0, 0).A);
    });

    [Trait("Req", "F32")]
    [Fact] // U-F32-11: a typed name: the name follows it, and Save writes it in the style chosen
    public void U_F32_11_a_typed_name_is_saved_in_the_style_chosen() => PrivateDesktop.Run(() =>
    {
        var fonts = SignatureDrawing.HandwritingFonts();
        using var form = Shown();
        form.SetMode(typing: true);
        Assert.False(form.CanSave);
        form.Type("Jane Doe");
        var style = Math.Min(1, fonts.Count - 1);
        form.SelectStyle(style);
        Assert.True(form.CanSave);
        ((Button)form.AcceptButton!).PerformClick();
        var draft = Assert.IsType<SignatureDraft>(form.Draft);
        Assert.Equal("Jane Doe", draft.Name);
        Assert.Equal(SignatureDrawing.FromName("Jane Doe", fonts[style], SignatureDrawing.Black), draft.Png);
    });

    [Trait("Req", "F32")]
    [Fact] // U-F32-12: a name Windows refuses stops Save and says why; a name typed by hand stops following the typed name
    public void U_F32_12_a_refused_name_stops_save_and_says_why() => PrivateDesktop.Run(() =>
    {
        using var form = Shown();
        Drag(form.Pad, (20, 60), (120, 80));
        form.SetSignatureName("a:b");
        Assert.False(form.CanSave);
        Assert.Contains(":", form.NameProblem, StringComparison.Ordinal);
        form.SetSignatureName("Initials");
        Assert.True(form.CanSave);
        Assert.Equal("", form.NameProblem);
        form.SetMode(typing: true);
        form.Type("Jane Doe");
        ((Button)form.AcceptButton!).PerformClick();
        Assert.Equal("Initials", form.Draft!.Name);
    });

    [Trait("Req", "F32")]
    [Fact] // U-F32-13: Undo takes the last stroke back, Clear all of them; with no ink, nothing to save
    public void U_F32_13_undo_and_clear() => PrivateDesktop.Run(() =>
    {
        using var form = Shown();
        Drag(form.Pad, (20, 60), (120, 80), (180, 40));
        Drag(form.Pad, (200, 60), (260, 90));
        Assert.Equal(2, form.Pad.Strokes.Count);
        form.Pad.Undo();
        Assert.Single(form.Pad.Strokes);
        form.Pad.Clear();
        Assert.Empty(form.Pad.Strokes);
        Assert.False(form.CanSave);
    });

    [Trait("Req", "F32")]
    [Fact] // U-F32-14: blue ink gives a blue signature
    public void U_F32_14_blue_ink_gives_a_blue_signature() => PrivateDesktop.Run(() =>
    {
        using var form = Shown();
        form.SetInk(SignatureDrawing.Blue);
        Drag(form.Pad, (20, 60), (120, 80), (180, 40), (240, 90));
        ((Button)form.AcceptButton!).PerformClick();
        using var b = Decode(form.Draft!.Png);
        var p = Opaque(b);
        Assert.Equal((SignatureDrawing.Blue.R, SignatureDrawing.Blue.G, SignatureDrawing.Blue.B), (p.R, p.G, p.B));
    });
}
