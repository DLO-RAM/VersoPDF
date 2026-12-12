using System.Security.Cryptography;
using System.Text;
using VersoPdf.Documents;
using Xunit;

namespace VersoPdf.Tests;

// U-SW-16, U-F5-01: the tab's own file as a write target when another program acts on it (F5, write targets rule).
public sealed class WriteTargetTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    static byte[] OldPdf => Encoding.ASCII.GetBytes("%PDF-1.4\nold content\n%%EOF\n");
    static byte[] NewPdf => Encoding.ASCII.GetBytes("%PDF-1.4\nnew content\n%%EOF\n");

    static DocumentSnapshot Snapshot(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return new DocumentSnapshot(1, path, bytes, bytes.Length, File.GetLastWriteTimeUtc(path), Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    [Trait("Req", "F5")]
    [Fact] // U-SW-16: the file deleted between the last check and the replace (the replace finds no file) is an external change
    public void U_SW_16_a_target_deleted_just_before_the_replace_is_an_external_change_and_is_not_recreated()
    {
        var path = _dir.File("doc.pdf");
        File.WriteAllBytes(path, OldPdf);
        var reference = Snapshot(path);
        var fs = new FaultFs(new RealFileSystem())
        {
            Fault = (op, p) =>
            {
                if (op != "Replace") return null;
                File.Delete(p);
                return new FileNotFoundException("simulated: the replaced file is gone", p);
            },
        };
        var bytes = NewPdf;
        var r = new SafeFileWriter(fs).Save(path, bytes, bytes.Length, reference);
        Assert.Equal(WriteOutcome.ExternalChange, r.Outcome);
        Assert.False(File.Exists(path), "the deleted file was recreated");
        Assert.Empty(Directory.GetFileSystemEntries(_dir.Path));                   // no temporary file left
    }

    [Trait("Req", "F5")]
    [Fact] // U-F5-01: a file another program holds without sharing still has its identity (metadata only, no read access)
    public void U_F5_01_the_identity_of_a_file_held_with_FileShare_None_is_still_read()
    {
        var path = _dir.File("held.pdf");
        File.WriteAllBytes(path, OldPdf);
        var free = FileIdentity.Of(path);
        Assert.NotNull(free);
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => File.ReadAllBytes(path));            // control: the file is really held
            Assert.Equal(free, FileIdentity.Of(path));
        }
    }

    [Trait("Req", "F5")]
    [Fact] // U-F5-01: the same identity beyond MAX_PATH
    public void U_F5_01_the_identity_of_a_file_beyond_MAX_PATH_is_read()
    {
        var deep = Path.Combine(_dir.Path, new string('d', 120), new string('e', 120));
        Directory.CreateDirectory(deep);
        var path = Path.Combine(deep, "long.pdf");
        Assert.True(path.Length > 260);
        File.WriteAllBytes(path, OldPdf);
        using var handle = File.OpenHandle(path);
        Assert.Equal(FileIdentity.Of(handle), FileIdentity.Of(path));
        Assert.NotNull(FileIdentity.Of(path));
    }
}
