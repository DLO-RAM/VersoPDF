using System.Text;
using VersoPdf.Documents;
using VersoPdf.Facts;
using VersoPdf.Flatten;
using VersoPdf.Testing;
using Xunit;

namespace VersoPdf.IntegrationTests;

// F26 with the real qpdf.
public sealed class PasswordIntegrationTests : IDisposable
{
    const string Secret = "Été à Genève <&\"'| 日本";
    readonly string _dir = Path.Combine(Path.GetTempPath(), "versopdf-int-password-" + Guid.NewGuid().ToString("N"));
    readonly string _tempRoot;
    readonly List<string> _arguments = [];
    readonly List<string> _files = []; // every file of the private folder at each run, as text

    public PasswordIntegrationTests()
    {
        _tempRoot = Path.Combine(_dir, "tmp");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException) { }
    }

    static string FixturePath(string name) => Path.Combine(Repo.Root, "tests", "fixtures", name);
    static byte[] Fixture(string name) => File.ReadAllBytes(FixturePath(name));

    PasswordWriter Writer() => new(new QpdfRunner(PdfFacts.QpdfExe, QpdfRunner.DefaultTimeout, QpdfRunner.DefaultMemoryLimit)
    {
        ArgumentsForTests = (args, dir) =>
        {
            _arguments.AddRange(args);
            foreach (var file in Directory.GetFiles(dir)) _files.Add(Encoding.UTF8.GetString(File.ReadAllBytes(file)));
        },
    }, _tempRoot);

    Task<PasswordResult> WriteAsync(byte[] source, string? current, string? password, int pages = 5) =>
        Writer().WriteAsync(source, new PasswordChange(current, password), pages, TestContext.Current.CancellationToken);

    // What qpdf says of the bytes, opened with the password.
    (int Code, string Out) Ask(byte[] bytes, string password, params string[] args)
    {
        var path = Path.Combine(_dir, "asked.pdf");
        File.WriteAllBytes(path, bytes);
        var run = PdfFacts.Run(PdfFacts.QpdfExe, ["--password=" + password, .. args, path]);
        return (run.Code, run.Out);
    }

    [Trait("Req", "F26")]
    [Fact] // I-F26-01: AES-256, opened by the password only, the content as it was
    public async Task I_F26_01_the_copy_opens_with_the_password_only()
    {
        var source = Fixture("pages-plain.pdf");
        var result = await WriteAsync(source, null, Secret);
        Assert.Equal(PasswordStatus.Ok, result.Status);
        Assert.Equal(PasswordState.PasswordProtected, await Writer().StateAsync(result.Bytes!, TestContext.Current.CancellationToken));
        Assert.Equal((0, "5"), (Ask(result.Bytes!, Secret, "--show-npages").Code, Ask(result.Bytes!, Secret, "--show-npages").Out.Trim()));
        Assert.Equal(2, Ask(result.Bytes!, "", "--show-npages").Code);
        Assert.Equal(2, Ask(result.Bytes!, "wrong", "--show-npages").Code);
        var encryption = Ask(result.Bytes!, Secret, "--show-encryption").Out;
        Assert.Contains("R = 6", encryption);
        Assert.Contains("AESv3", encryption);

        var back = await WriteAsync(result.Bytes!, Secret, null);
        Assert.Equal(PasswordStatus.Ok, back.Status);
        var (before, after) = (PdfFacts.Of(source), PdfFacts.Of(back.Bytes!));
        Assert.Equal(before.PageTexts, after.PageTexts);
        Assert.Equal(before.Fields, after.Fields);
        Assert.Equal(before.Labels, after.Labels);
        Assert.Contains("not encrypted", after.Encryption);
        Assert.Empty(Directory.GetDirectories(_tempRoot));
    }

    [Trait("Req", "F26")]
    [Fact] // I-F26-02: the old password no longer opens it
    public async Task I_F26_02_a_password_is_changed_with_the_current_one()
    {
        var first = (await WriteAsync(Fixture("pages-plain.pdf"), null, "old")).Bytes!;
        Assert.Equal(PasswordStatus.Ok, await Writer().CheckAsync(first, "old", TestContext.Current.CancellationToken));
        var changed = await WriteAsync(first, "old", Secret);
        Assert.Equal(PasswordStatus.Ok, changed.Status);
        Assert.Equal(0, Ask(changed.Bytes!, Secret, "--show-npages").Code);
        Assert.Equal(2, Ask(changed.Bytes!, "old", "--show-npages").Code);
    }

    [Trait("Req", "F26")]
    [Fact] // I-F26-03: a wrong password, a password that only opens, restrictions without a password
    public async Task I_F26_03_protection_changes_only_with_the_password_that_allows_it()
    {
        var path = Path.Combine(_dir, "two.pdf");
        Assert.Equal(0, PdfFacts.Run(PdfFacts.QpdfExe, "--encrypt", "reader", "author", "256", "--print=none", "--", FixturePath("pages-plain.pdf"), path).Code);
        var two = File.ReadAllBytes(path);
        Assert.Equal(PasswordStatus.WrongPassword, (await WriteAsync(two, "nope", null)).Status);
        Assert.Equal(PasswordStatus.WrongPassword, (await WriteAsync(two, "nope", "new")).Status);
        Assert.Equal(PasswordStatus.NotOwner, (await WriteAsync(two, "reader", null)).Status);
        Assert.Equal(PasswordStatus.NotOwner, await Writer().CheckAsync(two, "reader", TestContext.Current.CancellationToken));
        Assert.Equal(PasswordStatus.Ok, (await WriteAsync(two, "author", null)).Status);
        Assert.Equal(0, PdfFacts.Run(PdfFacts.QpdfExe, "--encrypt", "", "author", "256", "--print=none", "--", FixturePath("pages-plain.pdf"), path).Code);
        Assert.Equal(PasswordState.RestrictionsOnly, await Writer().StateAsync(File.ReadAllBytes(path), TestContext.Current.CancellationToken));
    }

    [Trait("Req", "S5")]
    [Trait("Req", "F26")]
    [Fact] // I-F26-04: on success and on failure, a password is in no argument, no file and no message
    public async Task I_F26_04_a_password_reaches_qpdf_through_its_input_only()
    {
        const string old = "OLDSECRET";
        const string fresh = "NEWSECRET";
        var first = (await WriteAsync(Fixture("pages-plain.pdf"), null, old)).Bytes!;
        Assert.Equal(PasswordStatus.Ok, (await WriteAsync(first, old, fresh)).Status);
        var wrong = await WriteAsync(first, fresh, old);
        var failed = await WriteAsync(first, old, fresh, pages: 4); // not the page count asked for: refused after it was written
        Assert.Equal(PasswordStatus.Failed, failed.Status);
        Assert.Null(failed.Bytes);
        Assert.NotEmpty(_arguments);
        Assert.NotEmpty(_files);
        foreach (var text in _arguments.Concat(_files).Append(wrong.Detail ?? "").Append(failed.Detail!))
        {
            Assert.DoesNotContain(old, text, StringComparison.Ordinal);
            Assert.DoesNotContain(fresh, text, StringComparison.Ordinal);
        }
        Assert.Empty(Directory.GetDirectories(_tempRoot));
    }

    [Trait("Req", "F26")]
    [Fact] // I-F26-05: what qpdf would write for 128 bytes opens with nothing: never given as a copy
    public async Task I_F26_05_a_copy_that_its_password_does_not_open_is_refused()
    {
        var result = await WriteAsync(Fixture("pages-plain.pdf"), null, new string('x', 128));
        Assert.Equal(PasswordStatus.Failed, result.Status);
        Assert.Null(result.Bytes);
    }

    [Trait("Req", "S5")]
    [Fact] // I-F26-06: the input arrives whole up to the bound, and no further
    public async Task I_F26_06_the_input_is_bounded()
    {
        var qpdf = new QpdfRunner(PdfFacts.QpdfExe, QpdfRunner.DefaultTimeout, QpdfRunner.DefaultMemoryLimit);
        var path = Path.Combine(_dir, "p.pdf");
        File.WriteAllBytes(path, Fixture("pages-plain.pdf"));
        var padding = string.Concat(Enumerable.Repeat("--warning-exit-0\n", 200));
        var run = await qpdf.RunWithInputAsync(["@-"], Encoding.UTF8.GetBytes(padding + "--show-npages\np.pdf\n"), _dir, TestContext.Current.CancellationToken);
        Assert.Equal((0, "5"), (run.ExitCode, run.Stdout.Trim()));
        await Assert.ThrowsAsync<ArgumentException>(() => qpdf.RunWithInputAsync(["@-"], new byte[4097], _dir, TestContext.Current.CancellationToken));
    }
}
