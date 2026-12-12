using System.Globalization;
using System.Text;
using VersoPdf.Flatten;

namespace VersoPdf.Documents;

public enum CleanKind { KeepIncremental, Rewrite }

public enum CleanOutcome { Cleaned, KeptIncremental, NotCleaned }

// Bytes: what to write (the rewritten file, or the input unchanged). Reason: why it was not cleaned, for the log.
// GaveUp: qpdf hit its time, memory, crash or output size limit, so the caller stops cleaning that document (F14).
public sealed record CleanResult(CleanOutcome Outcome, byte[] Bytes, string? Reason)
{
    public bool GaveUp { get; init; }
}

// F14: every save is rewritten by qpdf without its old revisions, so a deleted annotation leaves nothing in the file.
// Signed or encrypted files keep pdf.js's incremental update. Cleaning never fails a save: the input comes back instead.
public sealed class DocumentCleaner(QpdfRunner qpdf, string tempRoot)
{
    // Deadline of the whole cleaning (both qpdf runs): 15 s, plus 1 s per whole 20 MiB of input, at most qpdf's own 30 s.
    static readonly TimeSpan BaseDeadline = TimeSpan.FromSeconds(15);
    static readonly TimeSpan MaxDeadline = TimeSpan.FromSeconds(30);
    const long BytesPerExtraSecond = 20 << 20;
    static readonly byte[] s_byteRange = Encoding.ASCII.GetBytes("/ByteRange");
    static readonly byte[] s_encrypt = Encoding.ASCII.GetBytes("/Encrypt");

    // A byte search, not a PDF parser: a signature dictionary is never inside an object stream (its offsets point into the file),
    // and /Encrypt sits in the trailer or the xref stream dictionary, never compressed. /ByteRange anywhere is enough
    // (a false positive keeps the old behaviour); /Encrypt must be a whole name (/EncryptMetadata only exists with /Encrypt).
    public static CleanKind Classify(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return bytes.AsSpan().IndexOf(s_byteRange) >= 0 || ContainsName(bytes, s_encrypt) ? CleanKind.KeepIncremental : CleanKind.Rewrite;
    }

    // F21: a digitally signed document (same byte search as Classify): changing its pages invalidates the signature.
    public static bool IsSigned(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return bytes.AsSpan().IndexOf(s_byteRange) >= 0;
    }

    // qpdf exit 0 only (3 = it repaired a damaged file, content may be lost), a whole PDF, and the page count the tab reported.
    public static bool Accept(int exitCode, byte[]? output, string? npagesText, int expectedPages) =>
        exitCode == 0 && output is not null && SafeFileWriter.LooksComplete(output)
        && int.TryParse(npagesText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var pages) && pages == expectedPages;

    public static TimeSpan DeadlineFor(long bytes)
    {
        var deadline = BaseDeadline + TimeSpan.FromSeconds(Math.Max(0, bytes) / BytesPerExtraSecond);
        return deadline < MaxDeadline ? deadline : MaxDeadline;
    }

    public async Task<CleanResult> CleanAsync(byte[] bytes, int expectedPages, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (Classify(bytes) == CleanKind.KeepIncremental) return new CleanResult(CleanOutcome.KeptIncremental, bytes, null);
        var dir = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"));
        // One deadline for the whole cleaning (both qpdf runs): a save never waits long for it (DeadlineFor).
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(DeadlineFor(bytes.LongLength));
        try
        {
            Directory.CreateDirectory(dir);
            var input = Path.Combine(dir, "in.pdf");
            var output = Path.Combine(dir, "out.pdf");
            await File.WriteAllBytesAsync(input, bytes, deadline.Token).ConfigureAwait(false);
            // A full rewrite with the streams copied as they are: only referenced objects are written, in one revision.
            var rewrite = await qpdf.RunAsync(["--decode-level=none", "--compress-streams=n", input, output], dir, deadline.Token).ConfigureAwait(false);
            if (rewrite.Outcome != QpdfOutcome.Success || !File.Exists(output))
                return NotCleaned(bytes, $"rewrite {rewrite.Outcome} {rewrite.ExitCode} {Private(rewrite.Stderr, dir)}", GaveUp(rewrite.Outcome));
            // Never read: a file larger than a document that can be opened. A limit like time or memory: the tab stops cleaning.
            if (new FileInfo(output).Length > DocumentRegistry.MaxDocumentBytes) return NotCleaned(bytes, "rewritten file over the size limit", gaveUp: true);
            var pages = await qpdf.RunAsync(["--show-npages", output], dir, deadline.Token).ConfigureAwait(false);
            if (pages.Outcome != QpdfOutcome.Success)
                return NotCleaned(bytes, $"page count {pages.Outcome} {pages.ExitCode} {Private(pages.Stderr, dir)}", GaveUp(pages.Outcome));
            var cleaned = await File.ReadAllBytesAsync(output, deadline.Token).ConfigureAwait(false);
            if (!SafeFileWriter.LooksComplete(cleaned)) return NotCleaned(bytes, "rewritten file is not a whole PDF");
            if (!Accept(rewrite.ExitCode, cleaned, pages.Stdout, expectedPages))
                return NotCleaned(bytes, $"page count \"{Private(pages.Stdout.Trim(), dir)}\", expected {expectedPages}");
            return new CleanResult(CleanOutcome.Cleaned, cleaned, null);
        }
        catch (OperationCanceledException)
        {
            return NotCleaned(bytes, "deadline", gaveUp: !cancellation.IsCancellationRequested);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return NotCleaned(bytes, e.GetType().Name + ": " + Private(e.Message, dir));
        }
        finally
        {
            FlattenService.DeleteFolder(dir);
        }
    }

    static CleanResult NotCleaned(byte[] bytes, string reason, bool gaveUp = false) => new(CleanOutcome.NotCleaned, bytes, reason) { GaveUp = gaveUp };

    // A qpdf limit was reached: the same document would most likely reach it again.
    static bool GaveUp(QpdfOutcome outcome) => outcome is QpdfOutcome.Timeout or QpdfOutcome.MemoryLimit or QpdfOutcome.Crashed;

    // qpdf names the private folder in its messages: no full path in the log.
    static string Private(string text, string dir) => text.Replace(dir, "<tmp>", StringComparison.OrdinalIgnoreCase);

    // name followed by the end, white space or a delimiter (PDF 7.2.3): /Encryption is not /Encrypt.
    static bool ContainsName(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> name)
    {
        var from = 0;
        while (from < bytes.Length && bytes[from..].IndexOf(name) is var i and >= 0)
        {
            var end = from + i + name.Length;
            if (end == bytes.Length || IsDelimiterOrSpace(bytes[end])) return true;
            from = end;
        }
        return false;
    }

    static bool IsDelimiterOrSpace(byte b) => b is 0 or 9 or 10 or 12 or 13 or 32 or (byte)'(' or (byte)')' or (byte)'<' or (byte)'>'
        or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';
}
