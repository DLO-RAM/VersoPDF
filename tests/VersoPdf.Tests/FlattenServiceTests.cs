using System.Text;
using VersoPdf.Flatten;
using Xunit;

namespace VersoPdf.Tests;

// U-F6-01: FlattenService (F6) when its password pre-check cannot run.
public sealed class FlattenServiceTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    static byte[] Pdf => Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n");

    [Trait("Req", "F6")]
    [Fact] // U-F6-01: without an answer to --requires-password nothing can be flattened: Failed at once, no question to the user
    public async Task U_F6_01_a_password_check_that_cannot_run_fails_the_flatten_without_asking_the_user()
    {
        var missingQpdf = _dir.File(Path.Combine("qpdf", "qpdf.exe"));
        var asked = new List<string>();
        var (status, bytes, _) = await new FlattenService(missingQpdf, _dir.File("tmp")).RunAsync(Pdf, notice =>
        {
            asked.Add(notice);
            return true;
        }, TestContext.Current.CancellationToken);
        Assert.Equal(FlattenStatus.Failed, status);
        Assert.Null(bytes);
        Assert.Empty(asked);
    }
}
