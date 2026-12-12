using System.Globalization;
using VersoPdf.App;
using VersoPdf.Bridge;
using VersoPdf.Documents;
using Xunit;

namespace VersoPdf.Tests;

// U-F21-09: the message of an insertion refused because the result would exceed what the reader opens (F21).
[Collection("cwd")] // reads CurrentCulture / CurrentUICulture
public class InsertRefusalTests
{
    [Trait("Req", "F21")]
    [Fact] // U-F21-09: TooLarge has its own message, which names the limits (pages and size); not the generic "could not be inserted"
    public void U_F21_09_an_insertion_refused_as_too_large_names_the_limits()
    {
        var (kind, text, _) = MainForm.InsertRefusal(PagesStatus.TooLarge, "other.pdf");
        var (genericKind, genericText, _) = MainForm.InsertRefusal(PagesStatus.Failed, "other.pdf");
        Assert.NotEqual(genericKind, kind);
        Assert.NotEqual(genericText, text);
        Assert.Contains("other.pdf", text, StringComparison.Ordinal);
        Assert.Contains(BridgeValidator.MaxPages.ToString("N0", CultureInfo.CurrentCulture), text, StringComparison.Ordinal);
        Assert.Contains((DocumentRegistry.MaxDocumentBytes >> 20).ToString(CultureInfo.CurrentCulture), text, StringComparison.Ordinal);
    }
}
