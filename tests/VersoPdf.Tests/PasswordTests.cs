using System.Windows.Forms;
using VersoPdf.App;
using VersoPdf.Bridge;
using VersoPdf.Documents;
using VersoPdf.Localization;
using Xunit;

namespace VersoPdf.Tests;

// F26: what a password may be, the dialog, and the message that asks for it.
public class PasswordTests
{
    [Trait("Req", "F26")]
    [Theory] // U-F26-01: prepared as every reader prepares it; what could not be typed again is refused
    [InlineData("secret", "secret")]
    [InlineData(" with spaces ", " with spaces ")]
    [InlineData("Été à Genève", "Été à Genève")]
    [InlineData("Été", "Été")]          // accents typed apart
    [InlineData("x² ﬁn", "x2 fin")]       // compatibility forms
    [InlineData("a b", "a b")]                 // no-break space
    [InlineData("日本語", "日本語")]
    [InlineData("", null)]
    [InlineData("tab\tin", null)]
    [InlineData("line\nbreak", null)]
    [InlineData("soft­hyphen", null)]
    [InlineData("zero​width", null)]
    public void U_F26_01_a_password_is_prepared_or_refused(string typed, string? expected) => Assert.Equal(expected, PasswordWriter.Prepare(typed));

    [Trait("Req", "F26")]
    [Fact] // U-F26-01: half a character (not a value an attribute can hold)
    public void U_F26_01_a_lone_surrogate_is_refused() => Assert.Null(PasswordWriter.Prepare("a" + (char)0xd800));

    [Trait("Req", "F26")]
    [Fact] // U-F26-02: bytes, not characters
    public void U_F26_02_the_length_is_limited_to_127_bytes()
    {
        Assert.NotNull(PasswordWriter.Prepare(new string('x', 127)));
        Assert.Null(PasswordWriter.Prepare(new string('x', 128)));
        Assert.NotNull(PasswordWriter.Prepare(new string('é', 63)));
        Assert.Null(PasswordWriter.Prepare(new string('é', 64)));
    }

    [Trait("Req", "F26")]
    [Fact] // U-F26-03
    public void U_F26_03_a_password_never_shows_in_a_text_made_from_the_change()
    {
        Assert.DoesNotContain("secret", $"{new PasswordChange("secret1", "secret2")}", StringComparison.Ordinal);
        Assert.DoesNotContain("secret", new PasswordChange("secret1", "secret2").ToString(), StringComparison.Ordinal);
    }

    static IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(x => All(x).Prepend(x));

    // Fills the fields in order and gives what the dialog then holds.
    static (bool Ok, string Problem, string? Current, string? New, int Fields, bool Masked) Fill(bool protectedNow, params string[] values) => GraphiteRendererTests.Sta(() =>
    {
        using var form = new PasswordForm(protectedNow);
        _ = form.Handle;
        var boxes = All(form).OfType<TextBox>().ToList();
        for (var i = 0; i < values.Length; i++) boxes[i].Text = values[i];
        var ok = All(form).OfType<Button>().Single(b => b.Text == Strings.ButtonSaveCopy).Enabled;
        return (ok, form.Problem, form.ToChange()?.Current, form.ToChange()?.New, boxes.Count, boxes.All(b => b.UseSystemPasswordChar));
    });

    [Trait("Req", "F26")]
    [Fact] // U-F26-04: the same password twice, masked; without it the copy cannot be asked for
    public void U_F26_04_a_new_password_is_typed_twice()
    {
        Assert.Equal((false, "", null, null, 2, true), Fill(false));
        Assert.Equal((false, "", null, null, 2, true), Fill(false, "secret"));
        Assert.Equal((false, Strings.PasswordsDiffer, null, null, 2, true), Fill(false, "secret", "secrat"));
        Assert.Equal((true, "", null, "secret", 2, true), Fill(false, "secret", "secret"));
        var tooLong = new string('x', 128);
        Assert.Equal((false, Strings.PasswordNotUsable, null, null, 2, true), Fill(false, tooLong, tooLong));
    }

    [Trait("Req", "F26")]
    [Fact] // U-F26-05: a protected document: the current password first; no new one removes the protection
    public void U_F26_05_the_current_password_is_asked_and_the_new_one_may_be_empty()
    {
        Assert.Equal((false, "", null, null, 3, true), Fill(true));
        Assert.Equal((false, "", null, null, 3, true), Fill(true, "", "new", "new"));
        Assert.Equal((true, "", "old", null, 3, true), Fill(true, "old"));
        Assert.Equal((true, "", "old", "new", 3, true), Fill(true, "old", "new", "new"));
    }

    [Trait("Req", "S1")]
    [Trait("Req", "F26")]
    [Fact] // U-F26-06: the page asks; a password cannot come from it
    public void U_F26_06_passwordRequest_carries_nothing_and_comes_after_loaded()
    {
        const string source = "https://versopdf-1.invalid/pdfjs/web/viewer.html?file=/doc/1";
        var v = new BridgeValidator("https://versopdf-1.invalid");
        Assert.True(v.Validate($"{{\"v\":1,\"type\":\"ready\",\"pdfjsVersion\":\"{BridgeValidator.PdfjsVersion}\"}}", source).Accepted);
        Assert.False(v.Validate("{\"v\":1,\"type\":\"passwordRequest\"}", source).Accepted);
        Assert.True(v.Validate("{\"v\":1,\"type\":\"loaded\",\"numPages\":3,\"fingerprint\":\"0123456789abcdef0123456789abcdef\"}", source).Accepted);
        Assert.IsType<PasswordRequestMessage>(v.Validate("{\"v\":1,\"type\":\"passwordRequest\"}", source).Message);
        Assert.False(v.Validate("{\"v\":1,\"type\":\"passwordRequest\",\"password\":\"x\"}", source).Accepted);
    }
}
