using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using VersoPdf.Documents;
using Xunit;

namespace VersoPdf.Tests;

// U-SW-01..12, U-DIRTY-01. Requirements: F5, S6 (safe write).
// Contract: SafeFileWriter.Save is synchronous (callers offload it); every disk operation goes through IFileSystem.
internal sealed class FaultFs(IFileSystem inner) : IFileSystem
{
    public Func<string, string, Exception?> Fault { get; set; } = (_, _) => null; // (operation, path) -> exception to throw
    public List<string> Calls { get; } = [];

    void Check(string op, string path)
    {
        Calls.Add(op);
        var e = Fault(op, path);
        if (e != null) throw e;
    }

    public FileStatInfo? Stat(string path) => inner.Stat(path);
    public FileAttributes GetAttributes(string path) => inner.GetAttributes(path);
    public Stream OpenRead(string path) => inner.OpenRead(path);

    public Stream CreateNew(string path)
    {
        Check("CreateNew", path);
        return new FaultStream(inner.CreateNew(path), () => Fault("Write", path));
    }

    public void FlushToDisk(Stream stream)
    {
        Check("Flush", "");
        inner.FlushToDisk(stream is FaultStream f ? f.Inner : stream);
    }

    public void Replace(string source, string destination, string backup)
    {
        Calls.Add("Replace");
        var e = Fault("Replace", destination);
        if (e is IOException io && io.HResult == unchecked((int)0x80070499)) // ERROR_UNABLE_TO_MOVE_REPLACEMENT_2 (1177): original is left under the backup name
        {
            File.Move(destination, backup);
            throw e;
        }
        if (e != null) throw e;
        inner.Replace(source, destination, backup);
    }

    public void Move(string source, string destination, bool overwrite)
    {
        Check("Move", destination);
        inner.Move(source, destination, overwrite);
    }

    public void Delete(string path)
    {
        Calls.Add("Delete");
        inner.Delete(path);
    }

    sealed class FaultStream(Stream inner, Func<Exception?> fault) : Stream
    {
        public Stream Inner => inner;
        public override bool CanRead => false;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => true;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (fault() is { } e) throw e;
            inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (fault() is { } e) throw e;
            inner.Write(buffer);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}

public sealed class SafeFileWriterTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly FaultFs _fs = new(new RealFileSystem());
    SafeFileWriter MakeWriter() => new(_fs);

    public void Dispose()
    {
        try
        {
            var di = new DirectoryInfo(_dir.Path);
            var acl = di.GetAccessControl();
            foreach (FileSystemAccessRule r in acl.GetAccessRules(true, false, typeof(NTAccount))) if (r.AccessControlType == AccessControlType.Deny) acl.RemoveAccessRule(r);
            di.SetAccessControl(acl);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        foreach (var f in Directory.GetFiles(_dir.Path, "*", SearchOption.AllDirectories)) try
        {
            File.SetAttributes(f, FileAttributes.Normal);
        }
        catch (IOException) { }
        _dir.Dispose();
    }

    static byte[] OldPdf => Encoding.ASCII.GetBytes("%PDF-1.4\nold content\n%%EOF\n");
    static byte[] NewPdf(int pad = 0) => Encoding.ASCII.GetBytes("%PDF-1.4\nnew content " + new string('n', pad) + "\n%%EOF\n");
    static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    string Original(string name = "doc.pdf", byte[]? bytes = null)
    {
        var p = _dir.File(name);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, bytes ?? OldPdf);
        return p;
    }

    static DocumentSnapshot Snapshot(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return new DocumentSnapshot(1, path, bytes, bytes.Length, File.GetLastWriteTimeUtc(path), Sha(bytes));
    }

    void AssertNoLeftovers(string dir) =>
        Assert.DoesNotContain(Directory.GetFileSystemEntries(dir), e => e.EndsWith(".versopdf-tmp", StringComparison.Ordinal) || e.EndsWith(".versopdf-bak", StringComparison.Ordinal));

    [Trait("Req", "F5")]
    [Fact] // U-SW-01
    public void U_SW_01_nominal_save_replaces_content_and_keeps_creation_time_and_zone_identifier()
    {
        var path = Original();
        File.SetCreationTimeUtc(path, new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
        var bytes = NewPdf(100);
        var r = MakeWriter().Save(path, bytes, bytes.Length, Snapshot(path));
        Assert.Equal(WriteOutcome.Success, r.Outcome);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        AssertNoLeftovers(_dir.Path);
        Assert.Equal(new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc), File.GetCreationTimeUtc(path));
        Assert.Contains("ZoneId=3", File.ReadAllText(path + ":Zone.Identifier"));
    }

    [Trait("Req", "S6")]
    [Theory] // U-SW-02: failure injected at each step -> original byte-identical, temp removed, matching outcome
    [InlineData("CreateNew", WriteOutcome.Failed)]
    [InlineData("Write", WriteOutcome.Failed)]
    [InlineData("Flush", WriteOutcome.Failed)]
    [InlineData("Replace", WriteOutcome.Failed)]
    public void U_SW_02_failure_at_each_step_leaves_the_original_untouched(string step, WriteOutcome expected)
    {
        var path = Original();
        var before = File.ReadAllBytes(path);
        _fs.Fault = (op, _) => op == step ? new IOException("simulated " + step) : null;
        var bytes = NewPdf(10);
        var r = MakeWriter().Save(path, bytes, bytes.Length, Snapshot(path));
        Assert.Equal(expected, r.Outcome);
        Assert.Equal(before, File.ReadAllBytes(path));
        AssertNoLeftovers(_dir.Path);
    }

    [Trait("Req", "F5")]
    [Fact] // U-SW-03
    public void U_SW_03_read_only_original_gives_ReadOnly_and_nothing_is_written()
    {
        var path = Original();
        var snap = Snapshot(path);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        var bytes = NewPdf();
        var r = MakeWriter().Save(path, bytes, bytes.Length, snap);
        Assert.Equal(WriteOutcome.ReadOnly, r.Outcome);
        Assert.Equal(OldPdf, File.ReadAllBytes(path));
        AssertNoLeftovers(_dir.Path);
    }

    [Trait("Req", "F5")]
    [Fact] // U-SW-04
    public void U_SW_04_original_open_elsewhere_without_share_delete_gives_Locked()
    {
        var path = Original();
        var snap = Snapshot(path);
        using var other = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); // no FileShare.Delete
        var bytes = NewPdf();
        var r = MakeWriter().Save(path, bytes, bytes.Length, snap);
        Assert.Equal(WriteOutcome.Locked, r.Outcome);
        other.Dispose();
        Assert.Equal(OldPdf, File.ReadAllBytes(path));
        AssertNoLeftovers(_dir.Path);
    }

    [Trait("Req", "F5")]
    [Fact] // U-SW-05 (real ACL: deny file creation in the folder for the current user)
    public void U_SW_05_folder_without_write_permission_gives_AccessDenied()
    {
        var path = Original();
        var snap = Snapshot(path);
        var di = new DirectoryInfo(_dir.Path);
        var acl = di.GetAccessControl();
        acl.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.CreateFiles | FileSystemRights.AppendData, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny));
        di.SetAccessControl(acl);
        var bytes = NewPdf();
        var r = MakeWriter().Save(path, bytes, bytes.Length, snap);
        Assert.Equal(WriteOutcome.AccessDenied, r.Outcome);
        Assert.Equal(OldPdf, File.ReadAllBytes(path));
    }

    [Trait("Req", "F5")]
    [Theory] // U-SW-06: ERROR_DISK_FULL (112) then ERROR_HANDLE_DISK_FULL (39), on write and on flush
    [InlineData("Write", 0x70)]
    [InlineData("Write", 0x27)]
    [InlineData("Flush", 0x70)]
    [InlineData("Flush", 0x27)]
    public void U_SW_06_disk_full_is_reported_and_the_original_is_intact(string step, int win32)
    {
        var path = Original();
        var before = File.ReadAllBytes(path);
        _fs.Fault = (op, _) => op == step ? new IOException("disk full", unchecked((int)(0x80070000u | (uint)win32))) : null;
        var bytes = NewPdf();
        var r = MakeWriter().Save(path, bytes, bytes.Length, Snapshot(path));
        Assert.Equal(WriteOutcome.DiskFull, r.Outcome);
        Assert.Equal(before, File.ReadAllBytes(path));
        AssertNoLeftovers(_dir.Path);
    }

    [Trait("Req", "S6")]
    [Fact] // U-SW-07 (1176: both files keep their names)
    public void U_SW_07_replace_failure_1176_leaves_original_in_place_and_removes_the_temporary()
    {
        var path = Original();
        var before = File.ReadAllBytes(path);
        _fs.Fault = (op, _) => op == "Replace" ? new IOException("unable to move replacement", unchecked((int)0x80070498)) : null; // 1176
        var bytes = NewPdf();
        var r = MakeWriter().Save(path, bytes, bytes.Length, Snapshot(path));
        Assert.NotEqual(WriteOutcome.Success, r.Outcome);
        Assert.Equal(before, File.ReadAllBytes(path));
        AssertNoLeftovers(_dir.Path);
    }

    [Trait("Req", "S6")]
    [Fact] // U-SW-07 (1177: the original sits under the backup name and is put back)
    public void U_SW_07_replace_failure_1177_puts_the_original_back_under_its_name()
    {
        var path = Original();
        var before = File.ReadAllBytes(path);
        _fs.Fault = (op, _) => op == "Replace" ? new IOException("unable to move replacement 2", unchecked((int)0x80070499)) : null; // 1177
        var bytes = NewPdf();
        var r = MakeWriter().Save(path, bytes, bytes.Length, Snapshot(path));
        Assert.NotEqual(WriteOutcome.Success, r.Outcome);
        Assert.True(File.Exists(path), "original lost");
        Assert.Equal(before, File.ReadAllBytes(path));
        AssertNoLeftovers(_dir.Path);
    }

    [Trait("Req", "S6")]
    [Fact] // U-SW-07: if the put-back fails too, the message names both files
    public void U_SW_07_when_the_put_back_fails_the_message_contains_both_paths()
    {
        var path = Original();
        _fs.Fault = (op, _) => op switch
        {
            "Replace" => new IOException("unable to move replacement 2", unchecked((int)0x80070499)),
            "Move" => new IOException("cannot move back"),
            _ => null,
        };
        var bytes = NewPdf();
        var r = MakeWriter().Save(path, bytes, bytes.Length, Snapshot(path));
        Assert.NotEqual(WriteOutcome.Success, r.Outcome);
        var backup = Directory.GetFileSystemEntries(_dir.Path).Single(e => e.EndsWith(".versopdf-bak", StringComparison.Ordinal));
        Assert.Contains(path, r.Message);
        Assert.Contains(backup, r.Message);
        Assert.Equal(OldPdf, File.ReadAllBytes(backup)); // the user's data still exists
    }

    [Trait("Req", "F5")]
    [Fact] // U-SW-08
    public void U_SW_08_external_change_is_detected_and_only_overwritten_with_confirmation()
    {
        var path = Original();
        var snap = Snapshot(path);
        var theirs = Encoding.ASCII.GetBytes("%PDF-1.4\nsomeone else edited this file, longer\n%%EOF\n");
        File.WriteAllBytes(path, theirs);
        var bytes = NewPdf();
        var r = MakeWriter().Save(path, bytes, bytes.Length, snap);
        Assert.Equal(WriteOutcome.ExternalChange, r.Outcome);
        Assert.Equal(theirs, File.ReadAllBytes(path));
        AssertNoLeftovers(_dir.Path);
        r = MakeWriter().Save(path, bytes, bytes.Length, snap, allowExternalChange: true);
        Assert.Equal(WriteOutcome.Success, r.Outcome);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Trait("Req", "F5")]
    [Fact] // U-SW-08: same size, different content, date restored -> only the hash can tell
    public void U_SW_08_same_size_and_date_with_other_content_is_not_detected_documented_limit()
    {
        var path = Original();
        var snap = Snapshot(path);
        var other = (byte[])OldPdf.Clone();
        other[12] ^= 1;                                   // same length
        File.WriteAllBytes(path, other);
        File.SetLastWriteTimeUtc(path, snap.LastWriteTimeUtc);
        var bytes = NewPdf();
        Assert.Equal(WriteOutcome.Success, MakeWriter().Save(path, bytes, bytes.Length, snap).Outcome);
    }

    [Trait("Req", "F5")]
    [Fact] // U-SW-08: touched (date changed) but identical content -> no alert
    public void U_SW_08_date_change_with_identical_content_does_not_alert()
    {
        var path = Original();
        var snap = Snapshot(path);
        File.SetLastWriteTimeUtc(path, snap.LastWriteTimeUtc.AddMinutes(5));
        var bytes = NewPdf();
        Assert.Equal(WriteOutcome.Success, MakeWriter().Save(path, bytes, bytes.Length, snap).Outcome);
    }

    [Trait("Req", "S6")]
    [Theory] // U-SW-09
    [InlineData("no signature")]
    [InlineData("no eof")]
    [InlineData("size mismatch")]
    public void U_SW_09_malformed_bytes_give_Corrupt_and_touch_nothing(string kind)
    {
        var path = Original();
        var before = File.ReadAllBytes(path);
        var good = NewPdf(50);
        byte[] bytes = kind switch
        {
            "no signature" => Encoding.ASCII.GetBytes("Xnot a pdf\n%%EOF\n"),
            "no eof" => Encoding.ASCII.GetBytes("%PDF-1.4\ntruncated stream " + new string('z', 2000)),
            _ => good,
        };
        var announced = kind == "size mismatch" ? good.Length + 1 : bytes.Length;
        var r = MakeWriter().Save(path, bytes, announced, Snapshot(path));
        Assert.Equal(WriteOutcome.Corrupt, r.Outcome);
        Assert.Equal(before, File.ReadAllBytes(path));
        AssertNoLeftovers(_dir.Path);
        Assert.DoesNotContain("CreateNew", _fs.Calls);
    }

    [Trait("Req", "F5")]
    [Theory] // U-SW-10
    [InlineData("name with spaces.pdf")]
    [InlineData("\u00e9 \u6771\u4eac.pdf")]
    public void U_SW_10_unusual_names_are_saved(string name)
    {
        var path = Original(name);
        var bytes = NewPdf(10);
        Assert.Equal(WriteOutcome.Success, MakeWriter().Save(path, bytes, bytes.Length, Snapshot(path)).Outcome);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Trait("Req", "F5")]
    [Fact] // U-SW-10: more than 260 characters
    public void U_SW_10_path_over_260_characters_is_saved()
    {
        var path = Path.Combine(_dir.Path, new string('d', 120), new string('e', 120), "long.pdf");
        Assert.True(path.Length > 260);
        Directory.CreateDirectory(@"\\?\" + Path.GetDirectoryName(path));
        File.WriteAllBytes(@"\\?\" + path, OldPdf);
        var bytes = NewPdf(10);
        Assert.Equal(WriteOutcome.Success, MakeWriter().Save(path, bytes, bytes.Length, Snapshot(path)).Outcome);
        Assert.Equal(bytes, File.ReadAllBytes(@"\\?\" + path));
    }

    [Trait("Req", "F5")]
    [Fact] // U-SW-11: Save As to a new file, then to an existing one
    public void U_SW_11_save_as_to_a_new_file_and_to_an_existing_one()
    {
        var target = _dir.File("copy.pdf");
        var bytes = NewPdf(5);
        Assert.Equal(WriteOutcome.Success, MakeWriter().Save(target, bytes, bytes.Length, null).Outcome);
        Assert.Equal(bytes, File.ReadAllBytes(target));
        AssertNoLeftovers(_dir.Path);
        var again = NewPdf(77);
        Assert.Equal(WriteOutcome.Success, MakeWriter().Save(target, again, again.Length, null).Outcome);
        Assert.Equal(again, File.ReadAllBytes(target));
        AssertNoLeftovers(_dir.Path);
    }

    [Trait("Req", "F5")]
    [Fact] // U-SW-12: the written bytes become the reference
    public void U_SW_12_success_returns_the_new_reference_snapshot()
    {
        var path = Original();
        var old = Snapshot(path);
        var bytes = NewPdf(300);
        var r = MakeWriter().Save(path, bytes, bytes.Length, old);
        Assert.Equal(WriteOutcome.Success, r.Outcome);
        var n = r.NewReference!;
        Assert.Equal(old.DocId, n.DocId);
        Assert.Equal(old.Path, n.Path);
        Assert.Equal(bytes, n.Bytes);
        Assert.Equal(bytes.Length, n.Size);
        Assert.Equal(Sha(bytes), n.Sha256);
        Assert.Equal(File.GetLastWriteTimeUtc(path), n.LastWriteTimeUtc);
    }

    [Trait("Req", "F5")]
    [Fact] // saved files (replaced in place or created by Save As) must never carry the temp file's Hidden attribute
    public void Saved_files_are_not_hidden()
    {
        var path = Original();
        var bytes = NewPdf();
        MakeWriter().Save(path, bytes, bytes.Length, Snapshot(path));
        var target = _dir.File("new.pdf");
        MakeWriter().Save(target, bytes, bytes.Length, null);
        Assert.False(File.GetAttributes(path).HasFlag(FileAttributes.Hidden));
        Assert.False(File.GetAttributes(target).HasFlag(FileAttributes.Hidden));
    }

    [Trait("Req", "F5")]
    [Theory] // %PDF- may sit anywhere in the first 1024 bytes (leading junk is legal)
    [InlineData(10, WriteOutcome.Success)]
    [InlineData(1019, WriteOutcome.Success)]
    [InlineData(1100, WriteOutcome.Corrupt)]
    [InlineData(-1, WriteOutcome.Corrupt)]
    public void Signature_is_accepted_within_the_first_1024_bytes(int offset, WriteOutcome expected)
    {
        var path = Original();
        var body = new byte[2000];
        Array.Fill(body, (byte)'x');
        if (offset >= 0) Encoding.ASCII.GetBytes("%PDF-1.4").CopyTo(body, offset);
        Encoding.ASCII.GetBytes("\n%%EOF\n").CopyTo(body, body.Length - 7);
        Assert.Equal(expected, MakeWriter().Save(path, body, body.Length, Snapshot(path)).Outcome);
    }

    [Trait("Req", "F5")]
    [Theory] // a sharing violation (32) on Replace is retried briefly; persistent -> Locked
    [InlineData(2, WriteOutcome.Success)]
    [InlineData(int.MaxValue, WriteOutcome.Locked)]
    public void Transient_sharing_violation_on_replace_is_retried(int failures, WriteOutcome expected)
    {
        var path = Original();
        var left = failures;
        _fs.Fault = (op, _) => op == "Replace" && left-- > 0 ? new IOException("sharing violation", unchecked((int)0x80070020)) : null;
        var bytes = NewPdf();
        Assert.Equal(expected, MakeWriter().Save(path, bytes, bytes.Length, Snapshot(path)).Outcome);
        Assert.Equal(expected == WriteOutcome.Success ? bytes : OldPdf, File.ReadAllBytes(path));
        AssertNoLeftovers(_dir.Path);
    }

    [Trait("Req", "F5")]
    [Fact] // the safe-write order of S6: temp in the same folder, flushed before the replace
    public void Order_of_operations_is_create_write_flush_replace()
    {
        var path = Original();
        var bytes = NewPdf();
        MakeWriter().Save(path, bytes, bytes.Length, Snapshot(path));
        var calls = _fs.Calls.Where(c => c is "CreateNew" or "Flush" or "Replace").ToList();
        Assert.Equal(["CreateNew", "Flush", "Replace"], calls);
    }
}

// The host owns the dirty flag because pdf.js resets its own even when saving fails.
public class DirtyTrackerTests
{
    [Trait("Req", "F5")]
    [Fact] // U-DIRTY-01
    public void U_DIRTY_01_dirty_semantics()
    {
        var t = new DirtyTracker();
        Assert.False(t.Dirty);
        t.Modified(1);
        Assert.True(t.Dirty);
        var ok = t.BeginSave();
        t.CompleteSave(ok, success: true);
        Assert.False(t.Dirty);                                   // false after a successful write

        t.Modified(2);
        var failed = t.BeginSave();
        t.CompleteSave(failed, success: false);
        Assert.True(t.Dirty);                                    // still true after a failed write

        var during = t.BeginSave();
        t.Modified(3);                                           // arrives while saving
        t.CompleteSave(during, success: true);
        Assert.True(t.Dirty);                                    // the newer modification is not saved yet

        var last = t.BeginSave();
        t.CompleteSave(last, success: true);
        Assert.False(t.Dirty);
    }
}
