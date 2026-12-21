using VersoPdf.Documents;
using VersoPdf.Localization;

namespace VersoPdf.Flatten;

public enum FlattenStatus { Done, Cancelled, PasswordProtected, Failed }

// "Flatten and Save As" (F6) on a copy of the page's current bytes, in a private temporary folder; returns the
// flattened bytes, written by the caller like any save. confirm: shows a notice, true = continue.
// maxOutputBytes: the flattened file is read only up to the size of a document that can be opened.
public sealed class FlattenService(IQpdfRunner qpdf, string tempRoot, long maxOutputBytes = DocumentRegistry.MaxDocumentBytes)
{
    public FlattenService(string qpdfExe, string tempRoot)
        : this(new QpdfRunner(qpdfExe, QpdfRunner.DefaultTimeout, QpdfRunner.DefaultMemoryLimit), tempRoot) { }

    public async Task<(FlattenStatus Status, byte[]? Bytes, string? Detail)> RunAsync(byte[] input, Func<string, bool> confirm, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(confirm);
        var dir = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string inPdf = Path.Combine(dir, "in.pdf"), outPdf = Path.Combine(dir, "out.pdf");
            await File.WriteAllBytesAsync(inPdf, input, cancellation).ConfigureAwait(true);
            var password = await qpdf.RunAsync(["--requires-password", inPdf], dir, cancellation).ConfigureAwait(true);
            // Only an exit code of qpdf itself answers; no answer (qpdf missing, time or memory limit, crash) fails at once, without a question.
            var state = password.Outcome is QpdfOutcome.Success or QpdfOutcome.SuccessWithWarnings or QpdfOutcome.Failed
                ? QpdfRunner.InterpretRequiresPassword(password.ExitCode)
                : PasswordState.Unknown;
            if (state == PasswordState.PasswordProtected) return (FlattenStatus.PasswordProtected, null, null);
            if (state == PasswordState.Unknown) return (FlattenStatus.Failed, null, $"requires-password {password.Outcome} {password.ExitCode}");
            var (before, _) = await AnalyzeAsync(qpdf, inPdf, dir, remaining: false, cancellation).ConfigureAwait(true);
            var notice = (before.NeedAppearances ? Strings.FlattenFormsNotice + "\n\n" : "")
                + (before.Comments > 0 ? Strings.Format(Strings.FlattenCommentsNotice, before.Comments) + "\n\n" : "")
                + (!before.Possible ? Strings.FlattenPrecheckImpossible : before.Items.Count > 0 ? FlattenVerifier.FormatNotice(before.Items, before.More) : "");
            if (notice.Length > 0 && !confirm(notice.TrimEnd())) return (FlattenStatus.Cancelled, null, null);
            var run = await qpdf.RunAsync(["--flatten-annotations=all", "--generate-appearances", inPdf, outPdf], dir, cancellation).ConfigureAwait(true);
            if (run.Outcome is not (QpdfOutcome.Success or QpdfOutcome.SuccessWithWarnings) || !File.Exists(outPdf))
                return (FlattenStatus.Failed, null, $"{run.Outcome} {run.ExitCode} {run.Stderr.Replace(dir, "<tmp>", StringComparison.OrdinalIgnoreCase)}");
            var size = new FileInfo(outPdf).Length;
            if (size > maxOutputBytes) return (FlattenStatus.Failed, null, $"output too large: {size} bytes");
            // Safety net: every annotation still there (links, popups, form fields aside) beyond those announced is shown before writing.
            var (after, json) = await AnalyzeAsync(qpdf, outPdf, dir, remaining: true, cancellation).ConfigureAwait(true);
            if (after.Possible && HiddenComments.Update(new MemoryStream(json, writable: false)) is { } update)
            {
                string updatePath = Path.Combine(dir, "comments.json"), cleanPdf = Path.Combine(dir, "clean.pdf");
                await File.WriteAllBytesAsync(updatePath, update, cancellation).ConfigureAwait(true);
                var clean = await qpdf.RunAsync([outPdf, "--update-from-json=" + updatePath, cleanPdf], dir, cancellation).ConfigureAwait(true);
                if (clean.Outcome is not (QpdfOutcome.Success or QpdfOutcome.SuccessWithWarnings) || !File.Exists(cleanPdf)) return (FlattenStatus.Failed, null, $"comments {clean.Outcome} {clean.ExitCode}");
                outPdf = cleanPdf;
                (after, json) = await AnalyzeAsync(qpdf, outPdf, dir, remaining: true, cancellation).ConfigureAwait(true);
                // The comments are not left in the copy without a word: no copy rather than one that hides them.
                if (!after.Possible || HiddenComments.Update(new MemoryStream(json, writable: false)) is not null) return (FlattenStatus.Failed, null, "comments left");
            }
            if (!after.Possible && before.Comments > 0) return (FlattenStatus.Failed, null, "comments not checked");
            if (!after.Possible && !confirm(Strings.FlattenPostcheckImpossible)
                || after.Possible && (after.Items.Count > before.Items.Count || after.More) && !confirm(FlattenVerifier.FormatNotice(after.Items, after.More)))
                return (FlattenStatus.Cancelled, null, null);
            var check = await qpdf.RunAsync(["--check", outPdf], dir, cancellation).ConfigureAwait(true);
            if (check.Outcome is not (QpdfOutcome.Success or QpdfOutcome.SuccessWithWarnings)) return (FlattenStatus.Failed, null, $"check {check.Outcome}");
            return (FlattenStatus.Done, await File.ReadAllBytesAsync(outPdf, cancellation).ConfigureAwait(true), null);
        }
        finally
        {
            DeleteFolder(dir);
        }
    }

    // Json: what the result was read from (empty when it could not be).
    static async Task<(VerifierResult Result, byte[] Json)> AnalyzeAsync(IQpdfRunner qpdf, string pdf, string dir, bool remaining, CancellationToken cancellation)
    {
        var r = await qpdf.RunAsync(["--json=2", "--json-key=pages", "--json-key=qpdf", "--json-key=acroform", "--json-stream-data=none", pdf],
            dir, cancellation, FlattenVerifier.MaxJsonBytes + 1).ConfigureAwait(false);
        if (r.Outcome is not (QpdfOutcome.Success or QpdfOutcome.SuccessWithWarnings) || r.Truncated) return (new VerifierResult(false, []), []);
        return (await Task.Run(() => FlattenVerifier.Analyze(new MemoryStream(r.StdoutBytes, writable: false), remaining), cancellation).ConfigureAwait(false), r.StdoutBytes);
    }

    // Folders left by a crash are removed after 24 h (at startup and before each flatten).
    public static void DeleteOldFolders(string tempRoot)
    {
        if (!Directory.Exists(tempRoot)) return;
        foreach (var d in new DirectoryInfo(tempRoot).EnumerateDirectories())
            if (d.CreationTimeUtc < DateTime.UtcNow.AddHours(-24)) DeleteFolder(d.FullName);
    }

    // Best effort: a folder still in use is left for the 24 h purge.
    public static void DeleteFolder(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
