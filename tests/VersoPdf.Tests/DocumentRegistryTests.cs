using System.IO.Pipes;
using System.Security.Cryptography;
using VersoPdf.Documents;
using Xunit;

namespace VersoPdf.Tests;

// U-DOC-01/03/04. Requirements: S1 (no handle kept, size cap), step-2 "read-only, whole file in memory".
public sealed class DocumentRegistryTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    string Write(string name, byte[] bytes)
    {
        var p = _dir.File(name);
        File.WriteAllBytes(p, bytes);
        return p;
    }

    static byte[] Pdf(int extra = 0) => System.Text.Encoding.ASCII.GetBytes("%PDF-1.4\n" + new string('x', extra) + "\n%%EOF\n");

    [Trait("Req", "F3")]
    [Fact]
    public async Task Open_returns_snapshot_with_exact_bytes_size_date_and_sha256()
    {
        var bytes = Pdf(500);
        var path = Write("a.pdf", bytes);
        var snap = await new DocumentRegistry().OpenAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal(bytes, snap.Bytes.ToArray());
        Assert.Equal(bytes.Length, snap.Size);
        Assert.Equal(Path.GetFullPath(path), snap.Path);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), snap.Sha256);
        Assert.Equal(File.GetLastWriteTimeUtc(path), snap.LastWriteTimeUtc);
    }

    [Trait("Req", "F3")]
    [Fact]
    public async Task Open_keeps_no_handle_on_the_file_and_never_modifies_it()
    {
        var path = Write("a.pdf", Pdf());
        var before = File.ReadAllBytes(path);
        var stamp = File.GetLastWriteTimeUtc(path);
        await new DocumentRegistry().OpenAsync(path, TestContext.Current.CancellationToken);
        var moved = path + ".moved";
        File.Move(path, moved); // fails if a handle without FileShare.Delete is still open
        File.Move(moved, path);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
    }

    [Trait("Req", "F3")]
    [Fact] // U-DOC-01
    public async Task U_DOC_01_doc_ids_are_unique_and_never_reused_even_for_the_same_file()
    {
        var reg = new DocumentRegistry();
        var path = Write("a.pdf", Pdf());
        var ids = new HashSet<int>();
        for (var i = 0; i < 20; i++) Assert.True(ids.Add((await reg.OpenAsync(path, TestContext.Current.CancellationToken)).DocId));
    }

    [Trait("Req", "S1")]
    [Fact] // U-DOC-03
    public async Task U_DOC_03_file_without_pdf_signature_is_refused()
    {
        var path = Write("t.pdf", System.Text.Encoding.ASCII.GetBytes("hello world, definitely not a pdf"));
        var ex = await Assert.ThrowsAsync<DocumentOpenException>(() => new DocumentRegistry().OpenAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal(DocumentOpenError.NotAPdf, ex.Error);
    }

    [Trait("Req", "S1")]
    [Fact]
    public async Task U_DOC_03_signature_after_the_first_1024_bytes_does_not_count()
    {
        var bytes = new byte[2000];
        System.Text.Encoding.ASCII.GetBytes("%PDF-1.4").CopyTo(bytes, 1500);
        var path = Write("late.pdf", bytes);
        var ex = await Assert.ThrowsAsync<DocumentOpenException>(() => new DocumentRegistry().OpenAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal(DocumentOpenError.NotAPdf, ex.Error);
    }

    [Trait("Req", "S1")]
    [Fact] // U-DOC-03 (the cap is injectable so the test does not need 1 GiB)
    public async Task U_DOC_03_file_over_the_cap_is_refused_and_exactly_at_the_cap_is_accepted()
    {
        Assert.Equal(1L << 30, DocumentRegistry.MaxDocumentBytes);
        var bytes = Pdf(100);
        var path = Write("a.pdf", bytes);
        await new DocumentRegistry(bytes.Length).OpenAsync(path, TestContext.Current.CancellationToken);
        var ex = await Assert.ThrowsAsync<DocumentOpenException>(() => new DocumentRegistry(bytes.Length - 1).OpenAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal(DocumentOpenError.TooLarge, ex.Error);
    }

    [Trait("Req", "S1")]
    [Theory] // U-DOC-03
    [InlineData(@"\\.\C:\Windows\win.ini")]
    [InlineData(@"\\?\GLOBALROOT\Device\HarddiskVolume1\x.pdf")]
    [InlineData(@"\\.\pipe\something")]
    [InlineData(@"C:\x\CON")]
    [InlineData("")]
    public async Task U_DOC_03_device_paths_are_refused(string path)
    {
        var ex = await Assert.ThrowsAsync<DocumentOpenException>(() => new DocumentRegistry().OpenAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal(DocumentOpenError.InvalidPath, ex.Error);
    }

    [Trait("Req", "F3")]
    [Fact]
    public async Task Missing_file_is_reported_as_not_found()
    {
        var ex = await Assert.ThrowsAsync<DocumentOpenException>(() => new DocumentRegistry().OpenAsync(_dir.File("missing.pdf"), TestContext.Current.CancellationToken));
        Assert.Equal(DocumentOpenError.NotFound, ex.Error);
    }

    [Trait("Req", "F3")]
    [Fact]
    public async Task Paths_with_spaces_unicode_and_over_260_chars_open()
    {
        var deep = Path.Combine(_dir.Path, "\u00e9 \u6771\u4eac dossier", new string('d', 120), new string('e', 120));
        Directory.CreateDirectory(@"\\?\" + deep);
        var path = Path.Combine(deep, "fichier avec espaces.pdf");
        Assert.True(path.Length > 260);
        File.WriteAllBytes(@"\\?\" + path, Pdf(10));
        var snap = await new DocumentRegistry().OpenAsync(path, TestContext.Current.CancellationToken);
        Assert.True(snap.Size > 0);
    }

    [Trait("Req", "F3")]
    [Fact] // U-DOC-04
    public async Task U_DOC_04_file_held_open_for_writing_by_another_handle_is_still_read_consistently()
    {
        var bytes = Pdf(300);
        var path = Write("busy.pdf", bytes);
        using var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        var snap = await new DocumentRegistry().OpenAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal(bytes, snap.Bytes.ToArray());
    }

    // U-S1-01: a forwarded, dropped or remembered path naming a local named pipe through a UNC share is never opened
    // (local or UNC file paths only, no device): neither to read its identity nor its bytes.
    [Trait("Req", "S1")]
    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    public async Task U_S1_01_unc_paths_to_a_local_named_pipe_are_never_opened(string host)
    {
        var name = "versopdf-unc-pipe-" + Guid.NewGuid().ToString("N");
        var unc = $@"\\{host}\pipe\{name}";
        Assert.True(await ConnectsAsync(name, () =>
        {
            using var handle = File.OpenHandle(unc, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }), $"control: {unc} does not reach the local pipe on this PC, the test would prove nothing");

        Assert.False(await ConnectsAsync(name, () => FileIdentity.Of(unc)), "FileIdentity.Of opened the pipe");
        Assert.False(await ConnectsAsync(name, () =>
        {
            try
            {
                new DocumentRegistry().OpenAsync(unc, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (DocumentOpenException) { }
        }), "DocumentRegistry.OpenAsync opened the pipe");
    }

    // True when the action connected to the pipe server (within 5 s; the action is abandoned after that).
    static async Task<bool> ConnectsAsync(string name, Action open)
    {
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var connected = server.WaitForConnectionAsync(TestContext.Current.CancellationToken);
        var action = Task.Run(open, TestContext.Current.CancellationToken);
        var first = await Task.WhenAny(connected, Task.WhenAll(action, Task.Delay(500, TestContext.Current.CancellationToken)), Task.Delay(5000, TestContext.Current.CancellationToken));
        return first == connected && connected.IsCompletedSuccessfully;
    }
}

public sealed class DocumentRegistryLockTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Trait("Req", "S1")]
    [Fact] // exclusive lock held longer than the retry -> typed Busy error, never a raw IOException
    public async Task File_locked_without_sharing_gives_Busy_not_a_raw_IOException()
    {
        var path = _dir.File("locked.pdf");
        File.WriteAllBytes(path, System.Text.Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF\n"));
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var ex = await Record.ExceptionAsync(() => new VersoPdf.Documents.DocumentRegistry().OpenAsync(path, TestContext.Current.CancellationToken));
        var typed = Assert.IsType<VersoPdf.Documents.DocumentOpenException>(ex);
        Assert.Equal(VersoPdf.Documents.DocumentOpenError.Busy, typed.Error);
    }
}
