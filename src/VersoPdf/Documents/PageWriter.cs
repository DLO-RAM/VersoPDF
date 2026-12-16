using System.Text;
using VersoPdf.Bridge;
using VersoPdf.Flatten;

namespace VersoPdf.Documents;

public enum PagesStatus
{
    Ok,
    Failed,
    Timeout,
    PasswordProtected,
    Annotated,
    CheckFailed,
    TooLarge,
}

// Bytes: the written document (Ok only). Detail: for the log (no user path).
// Repaired: qpdf exited with 3 (it repaired a damaged file); the output passed the same checks (F21).
public sealed record PagesResult(PagesStatus Status, byte[]? Bytes, string? Detail = null)
{
    public bool Repaired { get; init; }
}

// F21: the pages of a saved document rewritten by qpdf --pages; pdf.js only gives the order. Private folder
// <data root>\tmp\<guid> (purged after 24 h by FlattenService), copies of the inputs, arguments in a file (@pages.args, no command
// line length limit), QpdfRunner (Job Object, 30 s, 1 GiB). Accepted on exit 0, or 3 (warnings, logged: F21), with a whole PDF and the expected page count.
public sealed class PageWriter(QpdfRunner qpdf, string tempRoot)
{
    const string ArgsFile = "pages.args";

    public Task<PagesResult> Reorder(byte[] source, IReadOnlyList<int> pages, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(pages);
        return RunAsync(source, null, PageOrder.ReorderArgs(pages), pages.Count, cancellation);
    }

    public Task<PagesResult> Extract(byte[] source, IReadOnlyList<int> pages, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(pages);
        return RunAsync(source, null, PageOrder.ExtractArgs(pages), pages.Count, cancellation);
    }

    // turned: positions in pages; quarterTurns: PageOrder.RotateArgs.
    public Task<PagesResult> Rotate(byte[] source, IReadOnlyList<int> pages, IReadOnlyList<int> turned, int quarterTurns, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(pages);
        return RunAsync(source, null, PageOrder.RotateArgs(pages, turned, quarterTurns), pages.Count, cancellation);
    }

    // other: refused before --pages when it needs an open password or has markup annotations (F21).
    public Task<PagesResult> Insert(byte[] source, IReadOnlyList<int> pages, byte[] other, int after, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(other);
        return RunAsync(source, other, PageOrder.InsertArgs(pages, after, PageOrder.Other), pages.Count, cancellation);
    }

    async Task<PagesResult> RunAsync(byte[] source, byte[]? other, IReadOnlyList<string> args, int expectedPages, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(source);
        var dir = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(Path.Combine(dir, PageOrder.Input), source, cancellation).ConfigureAwait(false);
            if (other is not null)
            {
                await File.WriteAllBytesAsync(Path.Combine(dir, PageOrder.Other), other, cancellation).ConfigureAwait(false);
                var password = await qpdf.RunAsync(["--requires-password", PageOrder.Other], dir, cancellation).ConfigureAwait(false);
                if (password.Outcome == QpdfOutcome.Timeout) return new(PagesStatus.Timeout, null, "requires-password");
                var state = QpdfRunner.InterpretRequiresPassword(password.ExitCode);
                if (state == PasswordState.PasswordProtected) return new(PagesStatus.PasswordProtected, null);
                if (state == PasswordState.Unknown) return new(PagesStatus.CheckFailed, null, $"requires-password {password.Outcome} {password.ExitCode}");
                var markup = await MarkupScan.ScanAsync(qpdf, PageOrder.Other, dir, cancellation).ConfigureAwait(false);
                if (markup.CheckFailed) return new(PagesStatus.CheckFailed, null, "markup scan");
                if (markup.Count > 0) return new(PagesStatus.Annotated, null, string.Join(',', markup.Subtypes));
                var otherPages = await PageCountAsync(PageOrder.Other, dir, cancellation).ConfigureAwait(false);
                if (otherPages is null) return new(PagesStatus.CheckFailed, null, "page count of the inserted file");
                expectedPages += otherPages.Value;
                // The page accepts at most MaxPages pages: a larger result could never be loaded, so it is not written.
                if (expectedPages > BridgeValidator.MaxPages) return new(PagesStatus.TooLarge, null, $"{expectedPages} pages");
            }
            // One argument per line, UTF-8 without BOM, names relative to the private folder (the working directory).
            await File.WriteAllTextAsync(Path.Combine(dir, ArgsFile), string.Join('\n', args) + "\n", new UTF8Encoding(false), cancellation).ConfigureAwait(false);
            var run = await qpdf.RunAsync(["@" + ArgsFile], dir, cancellation).ConfigureAwait(false);
            var output = Path.Combine(dir, PageOrder.Output);
            if (run.Outcome == QpdfOutcome.Timeout) return new(PagesStatus.Timeout, null, "pages");
            if (run.ExitCode is not (0 or 3) || !File.Exists(output)) return new(PagesStatus.Failed, null, $"pages {run.Outcome} {run.ExitCode} {Private(run.Stderr, dir)}");
            var warnings = run.ExitCode == 3 ? "qpdf warnings: " + Private(run.Stderr, dir) : null;
            var count = await qpdf.RunAsync(["--show-npages", PageOrder.Output], dir, cancellation).ConfigureAwait(false);
            if (new FileInfo(output).Length > DocumentRegistry.MaxDocumentBytes) return new(PagesStatus.TooLarge, null);
            var bytes = await File.ReadAllBytesAsync(output, cancellation).ConfigureAwait(false);
            // Exit 3 passes the same checks as exit 0: a whole PDF and the expected page count.
            if (!DocumentCleaner.Accept(0, bytes, count.Outcome == QpdfOutcome.Success ? count.Stdout : null, expectedPages))
                return new(PagesStatus.Failed, null, $"output refused: page count \"{Private(count.Stdout.Trim(), dir)}\", expected {expectedPages}");
            return new(PagesStatus.Ok, bytes, warnings) { Repaired = run.ExitCode == 3 };
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return new(PagesStatus.Timeout, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(PagesStatus.Failed, null, e.GetType().Name + ": " + Private(e.Message, dir));
        }
        finally
        {
            FlattenService.DeleteFolder(dir);
        }
    }

    async Task<int?> PageCountAsync(string file, string dir, CancellationToken cancellation)
    {
        var r = await qpdf.RunAsync(["--show-npages", file], dir, cancellation).ConfigureAwait(false);
        return r.Outcome == QpdfOutcome.Success
            && int.TryParse(r.Stdout.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
    }

    // qpdf names the private folder in its messages: no full path in the log.
    static string Private(string text, string dir) => text.Replace(dir, "<tmp>", StringComparison.OrdinalIgnoreCase);
}
