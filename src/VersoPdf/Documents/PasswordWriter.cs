using System.Globalization;
using System.Text;
using VersoPdf.Flatten;

namespace VersoPdf.Documents;

// F26: what the user typed. Current: the password the document has (null: it has none); New: the one of the copy (null: none).
// Never written to a log, an argument list or a file: no generated ToString.
public sealed record PasswordChange(string? Current, string? New)
{
    public override string ToString() => nameof(PasswordChange);
}

public enum PasswordStatus
{
    Ok,
    WrongPassword,
    NotOwner,
    Failed,
    Timeout,
}

// Detail: for the log (no path, no qpdf text).
public sealed record PasswordResult(PasswordStatus Status, byte[]? Bytes, string? Detail = null);

// F26: a copy of a document with another password, or none, written by qpdf (AES-256). The arguments that hold a password reach qpdf
// through its standard input (S5). A copy is accepted only once qpdf has opened it with the new password: one that nobody could open
// would be a lost document.
public sealed class PasswordWriter(QpdfRunner qpdf, string tempRoot)
{
    // PDF 2.0 uses the first 127 bytes of the UTF-8 password; with more, qpdf writes a file the same password does not open.
    public const int MaxPasswordBytes = 127;
    const string Input = "in.pdf";
    const string Output = "out.pdf";

    // The password as every reader prepares it (SASLprep, ISO 32000-2 7.6.4.3.2: compatibility forms unified), or null when it is empty,
    // too long, or has a character that cannot be typed again the same way (control, format, unassigned).
    public static string? Prepare(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        string prepared;
        try
        {
            prepared = password.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException) // a lone surrogate
        {
            return null;
        }
        return prepared.Length == 0 || Encoding.UTF8.GetByteCount(prepared) > MaxPasswordBytes || prepared.EnumerateRunes().Any(Refused) ? null : prepared;
    }

    static bool Refused(Rune r) => Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate
        or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    public Task<PasswordState> StateAsync(byte[] source, CancellationToken cancellation = default) =>
        InFolderAsync(source, dir => StateOfAsync(Input, dir, cancellation), _ => PasswordState.Unknown, cancellation);

    // Ok, WrongPassword, NotOwner, or Timeout.
    public Task<PasswordStatus> CheckAsync(byte[] source, string current, CancellationToken cancellation = default) =>
        InFolderAsync(source, dir => CheckAsync(current, dir, cancellation), _ => PasswordStatus.Failed, cancellation);

    public Task<PasswordResult> WriteAsync(byte[] source, PasswordChange change, int expectedPages, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        return InFolderAsync(source, dir => WriteAsync(change, expectedPages, dir, cancellation), e => new PasswordResult(PasswordStatus.Failed, null, e.GetType().Name), cancellation);
    }

    async Task<PasswordResult> WriteAsync(PasswordChange change, int expectedPages, string dir, CancellationToken cancellation)
    {
        var current = change.Current;
        if (current is not null && await CheckAsync(current, dir, cancellation).ConfigureAwait(false) is var check and not PasswordStatus.Ok) return new(check, null);
        string[] target = change.New is { } password
            ? ["--encrypt", "--user-password=" + password, "--owner-password=" + password, "--bits=256", "--"]
            : ["--decrypt"];
        var run = await WithPasswordAsync(current, [Input, .. target, Output], dir, cancellation).ConfigureAwait(false);
        if (run.Outcome == QpdfOutcome.Timeout) return new(PasswordStatus.Timeout, null, "write");
        var output = Path.Combine(dir, Output);
        if (run.ExitCode is not (0 or 3) || !File.Exists(output)) return new(PasswordStatus.Failed, null, $"write {run.Outcome} {run.ExitCode}");
        var state = await StateOfAsync(Output, dir, cancellation).ConfigureAwait(false);
        if (state != (change.New is null ? PasswordState.NotEncrypted : PasswordState.PasswordProtected)) return new(PasswordStatus.Failed, null, $"the copy is {state}");
        var count = await WithPasswordAsync(change.New, ["--show-npages", Output], dir, cancellation).ConfigureAwait(false);
        if (new FileInfo(output).Length > DocumentRegistry.MaxDocumentBytes) return new(PasswordStatus.Failed, null, "too large");
        var bytes = await File.ReadAllBytesAsync(output, cancellation).ConfigureAwait(false);
        return DocumentCleaner.Accept(0, bytes, count.Outcome == QpdfOutcome.Success ? count.Stdout : null, expectedPages)
            ? new(PasswordStatus.Ok, bytes)
            : new(PasswordStatus.Failed, null, $"the copy does not open as expected: {count.Outcome} {count.ExitCode}");
    }

    async Task<PasswordStatus> CheckAsync(string current, string dir, CancellationToken cancellation)
    {
        var known = await WithPasswordAsync(current, ["--show-encryption", Input], dir, cancellation).ConfigureAwait(false);
        if (known.Outcome == QpdfOutcome.Timeout) return PasswordStatus.Timeout;
        // qpdf answers with exit code 0 even to a wrong password ("Incorrect password supplied"): its text tells which one it is. One that
        // only opens the document does not give the right to change its protection.
        bool Is(string kind) => known.ExitCode is 0 or 3 && known.Stdout.Contains($"Supplied password is {kind} password", StringComparison.Ordinal);
        return Is("owner") ? PasswordStatus.Ok : Is("user") ? PasswordStatus.NotOwner : PasswordStatus.WrongPassword;
    }

    async Task<PasswordState> StateOfAsync(string file, string dir, CancellationToken cancellation) =>
        QpdfRunner.InterpretRequiresPassword((await qpdf.RunAsync(["--requires-password", file], dir, cancellation).ConfigureAwait(false)).ExitCode);

    // The whole argument list through standard input (qpdf @-), one argument per line: the names and options hold no line break, and a
    // prepared password neither.
    Task<QpdfResult> WithPasswordAsync(string? password, string[] args, string dir, CancellationToken cancellation)
    {
        IEnumerable<string> all = password is null ? args : args.Prepend("--password=" + password);
        return qpdf.RunWithInputAsync(["@-"], Encoding.UTF8.GetBytes(string.Concat(all.Select(a => a + "\n"))), dir, cancellation);
    }

    async Task<T> InFolderAsync<T>(byte[] source, Func<string, Task<T>> work, Func<Exception, T> failed, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(source);
        var dir = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(Path.Combine(dir, Input), source, cancellation).ConfigureAwait(false);
            return await work(dir).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return failed(e);
        }
        finally
        {
            FlattenService.DeleteFolder(dir);
        }
    }
}
