using System.Diagnostics;
using System.Text;
using Xunit;

namespace VersoPdf.Tests;

// D2: build.ps1 package refuses a release while pdf.js, qpdf or the bundled .NET runtime has a known vulnerability.
// The decision functions of eng/DependencyCheck.ps1 run in Windows PowerShell 5.1 without the network: every request goes
// through a fake -Get that answers from files written by the test, or fails as the network would.
// Advisory data "recorded" below is GitHub's (2026-12-12), cut down to the fields the check reads; summaries are placeholders.
public sealed class DependencyCheckTests : IDisposable
{
    static readonly string Script = RepoPaths.Combine("eng", "DependencyCheck.ps1");
    static readonly string PowerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    const string QpdfUrl = "https://github.com/qpdf/qpdf/releases/download/v12.4.3/qpdf-12.4.3-msvc64.zip";
    const string PdfjsUrl = "https://github.com/mozilla/pdf.js/releases/download/v6.5.438/pdfjs-6.5.438-dist.zip";

    // GET /repos/qpdf/qpdf/security-advisories, recorded (GHSA-32m2 has an empty ecosystem in the original too).
    const string RecordedQpdfAdvisories = """
        [
          {"ghsa_id": "GHSA-xx67-gh88-599v", "cve_id": null, "html_url": "https://github.com/qpdf/qpdf/security/advisories/GHSA-xx67-gh88-599v",
           "summary": "recorded qpdf advisory 1", "severity": "medium", "state": "published", "withdrawn_at": null,
           "vulnerabilities": [{"package": {"ecosystem": "other", "name": "qpdf"}, "vulnerable_version_range": ">= 12.4.0, < 12.4.3", "patched_versions": "12.4.3", "vulnerable_functions": []}]},
          {"ghsa_id": "GHSA-32m2-2vwh-qvhw", "cve_id": null, "html_url": "https://github.com/qpdf/qpdf/security/advisories/GHSA-32m2-2vwh-qvhw",
           "summary": "recorded qpdf advisory 2", "severity": "medium", "state": "published", "withdrawn_at": null,
           "vulnerabilities": [{"package": {"ecosystem": "", "name": "qpdf"}, "vulnerable_version_range": "< 12.4.1", "patched_versions": "12.4.1", "vulnerable_functions": []}]},
          {"ghsa_id": "GHSA-248r-xqc3-9538", "cve_id": null, "html_url": "https://github.com/qpdf/qpdf/security/advisories/GHSA-248r-xqc3-9538",
           "summary": "recorded qpdf advisory 3", "severity": "medium", "state": "published", "withdrawn_at": null,
           "vulnerabilities": [{"package": {"ecosystem": "other", "name": "qpdf"}, "vulnerable_version_range": "< 12.4.3", "patched_versions": "12.4.3", "vulnerable_functions": []}]}
        ]
        """;

    // GET /repos/mozilla/pdf.js/security-advisories, recorded. GHSA-hq66 has an open range; GitHub's reviewed record of the
    // same advisory reads ">= 5.6.83, < 6.2.108".
    const string RecordedPdfjsAdvisories = """
        [
          {"ghsa_id": "GHSA-hq66-cqwq-w95j", "cve_id": "CVE-2026-16633", "html_url": "https://github.com/mozilla/pdf.js/security/advisories/GHSA-hq66-cqwq-w95j",
           "summary": "recorded pdf.js advisory 1", "severity": "high", "state": "published", "withdrawn_at": null,
           "vulnerabilities": [{"package": {"ecosystem": "npm", "name": "pdfjs-dist"}, "vulnerable_version_range": ">= 5.6.83", "patched_versions": "6.2.108", "vulnerable_functions": []}]},
          {"ghsa_id": "GHSA-wgrm-67xf-hhpq", "cve_id": "CVE-2024-4367", "html_url": "https://github.com/mozilla/pdf.js/security/advisories/GHSA-wgrm-67xf-hhpq",
           "summary": "recorded pdf.js advisory 2", "severity": "high", "state": "published", "withdrawn_at": null,
           "vulnerabilities": [{"package": {"ecosystem": "npm", "name": "pdfjs-dist"}, "vulnerable_version_range": "<= 4.1.392", "patched_versions": "4.2.67", "vulnerable_functions": []}]}
        ]
        """;

    // releases.json of .NET 11, recorded and cut down to the fields the check reads (CVE lists shortened).
    const string RecordedDotnet11 = """
        {"channel-version": "11.0", "latest-release": "11.0.1", "latest-runtime": "11.0.1", "latest-sdk": "11.0.101", "support-phase": "active",
         "releases": [
           {"release-date": "2026-12-08", "release-version": "11.0.1", "security": true, "runtime": {"version": "11.0.1"},
            "cve-list": [{"cve-id": "CVE-2026-133284"}, {"cve-id": "CVE-2026-133298"}]},
           {"release-date": "2026-11-10", "release-version": "11.0.0", "security": true, "runtime": {"version": "11.0.0"},
            "cve-list": [{"cve-id": "CVE-2026-114146"}]},
           {"release-date": "2026-10-25", "release-version": "11.0.0-rc.3", "security": true, "runtime": {"version": "11.0.0-rc.3.26522.148"},
            "cve-list": [{"cve-id": "CVE-2026-111497"}]}
         ]}
        """;

    static string Release(string tag) => $$"""{"tag_name": "{{tag}}", "draft": false, "prerelease": false}""";

    static string Advisory(string id, string range, string? patched, string? withdrawn = null) => $$"""
        [{"ghsa_id": "{{id}}", "cve_id": null, "html_url": "https://github.com/o/r/security/advisories/{{id}}", "summary": "fabricated",
          "severity": "high", "state": "published", "withdrawn_at": {{(withdrawn is null ? "null" : "\"" + withdrawn + "\"")}},
          "vulnerabilities": [{"package": {"ecosystem": "other", "name": "x"}, "vulnerable_version_range": "{{range}}",
          "patched_versions": {{(patched is null ? "null" : "\"" + patched + "\"")}}, "vulnerable_functions": []}]}]
        """;

    sealed record Run(int ExitCode, string Output);

    static string Quote(string s) => "'" + s.Replace("'", "''", StringComparison.Ordinal) + "'";

    // Responses: URL pattern (PowerShell -like) -> body; a missing pattern fails like an unreachable network.
    // failWith: every request throws this message instead (no network, rate limit).
    Run RunCheck(string body, Dictionary<string, string>? responses = null, string? failWith = null)
    {
        var map = new StringBuilder().AppendLine("$responses = [ordered]@{}");
        var i = 0;
        foreach (var (pattern, content) in responses ?? [])
        {
            var file = _dir.File($"response-{i}.json");
            i++;
            File.WriteAllText(file, content);
            map.AppendLine($"$responses[{Quote(pattern)}] = {Quote(file)}");
        }
        var get = failWith is null
            ? "$get = { param($u) foreach ($k in $responses.Keys) { if ($u -like $k) { return [pscustomobject]@{ Content = [IO.File]::ReadAllText($responses[$k]); Link = '' } } }; throw \"GET $u failed: unable to connect to the remote server\" }"
            : "$get = { param($u) throw " + Quote(failWith) + " }";
        var command = new StringBuilder()
            .AppendLine("$ErrorActionPreference = 'Stop'")
            .AppendLine($". {Quote(Script)}")
            .Append(map)
            .AppendLine(get)
            .AppendLine($"$qpdf = [pscustomobject]@{{ Name = 'qpdf'; Version = '12.4.3'; Url = {Quote(QpdfUrl)} }}")
            .AppendLine($"$pdfjs = [pscustomobject]@{{ Name = 'pdf.js'; Version = '6.5.438'; Url = {Quote(PdfjsUrl)} }}")
            .AppendLine("try {")
            .AppendLine("  & {")
            .AppendLine(body)
            .AppendLine("  } *>&1 | ForEach-Object {")
            .AppendLine("    if ($_ -is [System.Management.Automation.WarningRecord]) { 'WARNING: ' + $_.Message }")
            .AppendLine("    elseif ($_ -is [System.Management.Automation.ErrorRecord]) { 'ERROR: ' + $_.Exception.Message }")
            .AppendLine("    else { \"$_\" }")
            .AppendLine("  }")
            .AppendLine("  exit 0")
            .AppendLine("} catch {")
            .AppendLine("  'THROWN: ' + $_.Exception.Message")
            .AppendLine("  exit 1")
            .AppendLine("}")
            .ToString();
        var psi = new ProcessStartInfo(PowerShell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _dir.Path,
        };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(command)) })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = p.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        if (!p.WaitForExit(60_000))
        {
            p.Kill();
            Assert.Fail("PowerShell did not finish in 60 s");
        }
        return new Run(p.ExitCode, stdout.Result + stderr.Result);
    }

    // Full check (pdf.js, qpdf, .NET) through the fake network, then the package's verdict.
    Run RunPackageCheck(string qpdfVersion, string pdfjsVersion, string dotnet, Dictionary<string, string>? responses = null, string? failWith = null, bool allowUnchecked = false)
    {
        var body = $"$qpdf.Version = {Quote(qpdfVersion)}\n"
                   + $"$pdfjs.Version = {Quote(pdfjsVersion)}\n"
                   + $"$r = Invoke-DependencySecurityCheck -Dependencies @($pdfjs, $qpdf) -Dotnet {Quote(dotnet)} -Get $get\n"
                   + (allowUnchecked ? "Assert-DependencySecurity $r -AllowUnchecked\n" : "Assert-DependencySecurity $r\n")
                   + "'VERDICT: package allowed'";
        return RunCheck(body, responses, failWith);
    }

    static Dictionary<string, string> Recorded(string qpdfLatest = "v12.4.3", string pdfjsLatest = "v6.5.438", string dotnet = RecordedDotnet11) => new()
    {
        ["https://api.github.com/repos/qpdf/qpdf/security-advisories*"] = RecordedQpdfAdvisories,
        ["https://api.github.com/repos/qpdf/qpdf/releases/latest"] = Release(qpdfLatest),
        ["https://api.github.com/repos/mozilla/pdf.js/security-advisories*"] = RecordedPdfjsAdvisories,
        ["https://api.github.com/repos/mozilla/pdf.js/releases/latest"] = Release(pdfjsLatest),
        ["https://builds.dotnet.microsoft.com/dotnet/release-metadata/11.0/releases.json"] = dotnet,
    };

    // One advisory entry against one version: Affected, NotAffected or Unknown.
    string EntryState(string version, string range, string? patched)
    {
        var p = patched is null ? "$null" : Quote(patched);
        var r = RunCheck($"(Test-AdvisoryEntry (ConvertTo-DependencyVersion {Quote(version)}) {Quote(range)} {p}).State");
        Assert.True(r.ExitCode == 0, r.Output);
        return r.Output.Trim();
    }

    [Trait("Req", "D2")]
    [Fact] // U-D2-01: the recorded qpdf advisories make 12.4.2 fail with both advisories and the fixed version; 12.4.3 passes
    public void U_D2_01_recorded_qpdf_advisories_fail_12_4_2_and_pass_12_4_3()
    {
        var old = RunPackageCheck("12.4.2", "6.5.438", "11.0.1", Recorded());
        Assert.Equal(1, old.ExitCode);
        Assert.Contains("THROWN: Known vulnerabilities", old.Output, StringComparison.Ordinal);
        Assert.Contains("qpdf 12.4.2: GHSA-xx67-gh88-599v affects this version", old.Output, StringComparison.Ordinal);
        Assert.Contains("qpdf 12.4.2: GHSA-248r-xqc3-9538 affects this version", old.Output, StringComparison.Ordinal);
        Assert.Contains("fixed in: 12.4.3", old.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("GHSA-32m2-2vwh-qvhw affects", old.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("pdf.js 6.5.438: GHSA", old.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("VERDICT", old.Output, StringComparison.Ordinal);

        var current = RunPackageCheck("12.4.3", "6.5.438", "11.0.1", Recorded());
        Assert.True(current.ExitCode == 0, current.Output);
        Assert.Contains("VERDICT: package allowed", current.Output, StringComparison.Ordinal);
        Assert.Contains("no known vulnerability", current.Output, StringComparison.Ordinal);
    }

    [Trait("Req", "D2")]
    [Theory] // U-D2-02: recorded pdf.js advisories: an open range is closed by the patched version inside it
    [InlineData("6.5.438", "")]
    [InlineData("6.2.108", "")]
    [InlineData("6.2.107", "GHSA-hq66-cqwq-w95j (CVE-2026-16633)")]
    [InlineData("5.6.83", "GHSA-hq66-cqwq-w95j (CVE-2026-16633)")]
    [InlineData("5.6.82", "")]
    [InlineData("4.1.392", "GHSA-wgrm-67xf-hhpq (CVE-2024-4367)")]
    [InlineData("4.2.67", "")]
    public void U_D2_02_recorded_pdfjs_advisories_are_applied_to_the_right_versions(string version, string expected)
    {
        var r = RunPackageCheck("12.4.3", version, "11.0.1", Recorded());
        if (expected.Length == 0)
        {
            Assert.True(r.ExitCode == 0, r.Output);
            Assert.Contains("VERDICT: package allowed", r.Output, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(1, r.ExitCode);
            Assert.Contains($"pdf.js {version}: {expected} affects this version", r.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("VERDICT", r.Output, StringComparison.Ordinal);
        }
    }

    [Trait("Req", "D2")]
    [Theory] // U-D2-03: an advisory the check cannot evaluate is treated as affecting the shipped version
    [InlineData("~> 12.0", "12.5.0")]
    [InlineData("< 13.0.0-beta.1", "13.0.0")]
    [InlineData("before 12.5", "12.5")]
    [InlineData("", "12.5.0")]
    [InlineData(">= 12.0.0", "the next one")]
    public void U_D2_03_an_unparseable_advisory_fails_the_package_as_affecting(string range, string patched)
    {
        var responses = Recorded();
        responses["https://api.github.com/repos/qpdf/qpdf/security-advisories*"] = Advisory("GHSA-unpa-rsea-ble1", range, patched);
        var r = RunPackageCheck("12.4.3", "6.5.438", "11.0.1", responses);
        Assert.Equal(1, r.ExitCode);
        Assert.Contains("qpdf 12.4.3: GHSA-unpa-rsea-ble1 cannot be evaluated, treated as affecting this version", r.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("VERDICT", r.Output, StringComparison.Ordinal);
    }

    [Trait("Req", "D2")]
    [Fact] // U-D2-04: an advisory that lists no affected versions cannot be evaluated: it fails the package
    public void U_D2_04_an_advisory_without_vulnerability_entries_fails_the_package()
    {
        var responses = Recorded();
        responses["https://api.github.com/repos/qpdf/qpdf/security-advisories*"] = """
            [{"ghsa_id": "GHSA-noen-trie-s001", "cve_id": null, "html_url": "https://github.com/qpdf/qpdf/security/advisories/GHSA-noen-trie-s001",
              "summary": "fabricated", "severity": "low", "state": "published", "withdrawn_at": null, "vulnerabilities": []}]
            """;
        var r = RunPackageCheck("12.4.3", "6.5.438", "11.0.1", responses);
        Assert.Equal(1, r.ExitCode);
        Assert.Contains("GHSA-noen-trie-s001 cannot be evaluated", r.Output, StringComparison.Ordinal);
        Assert.Contains("no affected versions listed", r.Output, StringComparison.Ordinal);
    }

    [Trait("Req", "D2")]
    [Theory] // U-D2-05: no network or an API refusal fails the package, naming what was not checked
    [InlineData("GET https://api.github.com/... failed: The remote name could not be resolved: 'api.github.com'")]
    [InlineData("GET https://api.github.com/... failed: The remote server returned an error: (403) Forbidden.: {\"message\":\"API rate limit exceeded\"}")]
    public void U_D2_05_a_check_that_cannot_be_done_fails_the_package(string failure)
    {
        var r = RunPackageCheck("12.4.3", "6.5.438", "11.0.1", failWith: failure);
        Assert.Equal(1, r.ExitCode);
        Assert.Contains("THROWN: Security check not done for:", r.Output, StringComparison.Ordinal);
        Assert.Contains("pdf.js 6.5.438: advisories of mozilla/pdf.js not available", r.Output, StringComparison.Ordinal);
        Assert.Contains("qpdf 12.4.3: advisories of qpdf/qpdf not available", r.Output, StringComparison.Ordinal);
        Assert.Contains(".NET runtime 11.0.1: release metadata not available", r.Output, StringComparison.Ordinal);
        Assert.Contains(failure, r.Output, StringComparison.Ordinal);
        Assert.Contains("-AllowUncheckedDependencies", r.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("VERDICT", r.Output, StringComparison.Ordinal);
    }

    [Trait("Req", "D2")]
    [Fact] // U-D2-06: with the explicit switch, a check that cannot be done is a visible warning and the package goes on
    public void U_D2_06_the_explicit_switch_turns_an_unavailable_check_into_a_warning()
    {
        var r = RunPackageCheck("12.4.3", "6.5.438", "11.0.1", failWith: "GET failed: The operation has timed out", allowUnchecked: true);
        Assert.True(r.ExitCode == 0, r.Output);
        Assert.Contains("WARNING: Security check not done for:", r.Output, StringComparison.Ordinal);
        Assert.Contains("NOT checked for known vulnerabilities", r.Output, StringComparison.Ordinal);
        Assert.Contains("VERDICT: package allowed", r.Output, StringComparison.Ordinal);
    }

    [Trait("Req", "D2")]
    [Fact] // U-D2-07: the switch never lets a known vulnerability through, even when another source is unavailable
    public void U_D2_07_the_switch_does_not_allow_a_known_vulnerability()
    {
        var responses = Recorded();
        responses.Remove("https://builds.dotnet.microsoft.com/dotnet/release-metadata/11.0/releases.json");
        var r = RunPackageCheck("12.4.2", "6.5.438", "11.0.1", responses, allowUnchecked: true);
        Assert.Equal(1, r.ExitCode);
        Assert.Contains("qpdf 12.4.2: GHSA-xx67-gh88-599v affects this version", r.Output, StringComparison.Ordinal);
        Assert.Contains(".NET runtime 11.0.1: release metadata not available", r.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("VERDICT", r.Output, StringComparison.Ordinal);
    }

    [Trait("Req", "D2")]
    [Fact] // U-D2-08: a newer pdf.js or qpdf release without an advisory against the shipped version is a message only
    public void U_D2_08_a_newer_release_without_a_security_fix_is_a_message_only()
    {
        var r = RunPackageCheck("12.4.3", "6.5.438", "11.0.1", Recorded(qpdfLatest: "v12.5.0", pdfjsLatest: "v6.6.100"));
        Assert.True(r.ExitCode == 0, r.Output);
        Assert.Contains("qpdf 12.4.3: a newer release exists (v12.5.0).", r.Output, StringComparison.Ordinal);
        Assert.Contains("pdf.js 6.5.438: a newer release exists (v6.6.100).", r.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("WARNING", r.Output, StringComparison.Ordinal);
        Assert.Contains("VERDICT: package allowed", r.Output, StringComparison.Ordinal);
    }

    [Trait("Req", "D2")]
    [Fact] // U-D2-09: a bundled .NET runtime older than a security release fails, naming the release, its CVEs and the SDK to install
    public void U_D2_09_a_newer_dotnet_security_release_fails_the_package()
    {
        var r = RunPackageCheck("12.4.3", "6.5.438", "11.0.0", Recorded());
        Assert.Equal(1, r.ExitCode);
        Assert.Contains(".NET runtime 11.0.0: security release 11.0.1 (2026-12-08) fixes CVE-2026-133284, CVE-2026-133298", r.Output, StringComparison.Ordinal);
        Assert.Contains("Update the .NET SDK to 11.0.101 (runtime 11.0.1)", r.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("VERDICT", r.Output, StringComparison.Ordinal);
    }

    [Trait("Req", "D2")]
    [Fact] // U-D2-10: a newer .NET runtime without security fixes is a message only; pre-releases are ignored
    public void U_D2_10_a_newer_dotnet_release_without_security_fixes_is_a_message_only()
    {
        var metadata = RecordedDotnet11.Replace("\"security\": true, \"runtime\": {\"version\": \"11.0.1\"}", "\"security\": false, \"runtime\": {\"version\": \"11.0.1\"}", StringComparison.Ordinal);
        Assert.NotEqual(RecordedDotnet11, metadata);
        var r = RunPackageCheck("12.4.3", "6.5.438", "11.0.0", Recorded(dotnet: metadata));
        Assert.True(r.ExitCode == 0, r.Output);
        Assert.Contains(".NET runtime 11.0.0: a newer runtime exists (11.0.1), with no security release since 11.0.0.", r.Output, StringComparison.Ordinal);
        Assert.Contains("VERDICT: package allowed", r.Output, StringComparison.Ordinal);
    }

    [Trait("Req", "D2")]
    [Fact] // U-D2-11: a .NET channel out of support fails the package
    public void U_D2_11_an_end_of_life_dotnet_channel_fails_the_package()
    {
        var metadata = RecordedDotnet11.Replace("\"support-phase\": \"active\"", "\"support-phase\": \"eol\"", StringComparison.Ordinal);
        Assert.NotEqual(RecordedDotnet11, metadata);
        var r = RunPackageCheck("12.4.3", "6.5.438", "11.0.1", Recorded(dotnet: metadata));
        Assert.Equal(1, r.ExitCode);
        Assert.Contains("channel is out of support", r.Output, StringComparison.Ordinal);
    }

    [Trait("Req", "D2")]
    [Fact] // U-D2-12: a withdrawn advisory does not apply
    public void U_D2_12_a_withdrawn_advisory_is_ignored()
    {
        var responses = Recorded();
        responses["https://api.github.com/repos/qpdf/qpdf/security-advisories*"] = Advisory("GHSA-with-draw-n001", "< 99.0.0", "99.0.0", withdrawn: "2026-12-01T00:00:00Z");
        var r = RunPackageCheck("12.4.3", "6.5.438", "11.0.1", responses);
        Assert.True(r.ExitCode == 0, r.Output);
        Assert.DoesNotContain("GHSA-with-draw-n001", r.Output, StringComparison.Ordinal);
    }

    [Trait("Req", "D2")]
    [Theory] // U-D2-13: version against range: bounds, missing parts, the range deciding when it has an upper bound
    [InlineData("12.4.3", "< 12.4.3", "12.4.3", "NotAffected")]
    [InlineData("12.4.2", "< 12.4.3", "12.4.3", "Affected")]
    [InlineData("12.4.3", "<= 12.4.3", "12.4.4", "Affected")]
    [InlineData("12.4", ">= 12.4.0, < 12.4.3", "12.4.3", "Affected")]
    [InlineData("12.3.9", ">= 12.4.0, < 12.4.3", "12.4.3", "NotAffected")]
    [InlineData("12.4.0", "= 12.4.0", null, "Affected")]
    [InlineData("12.4.0", "12.4.0", null, "Affected")]
    [InlineData("12.4.1", "= 12.4.0", null, "NotAffected")]
    [InlineData("v12.4.1", "> 12.4.0", "", "Affected")]
    [InlineData("12.4.1", "< 12.4.3", "12.4.0", "Affected")]
    [InlineData("12.4.4", ">= 12.4.0", "12.4.3", "NotAffected")]
    [InlineData("12.4.2", ">= 12.4.0", "12.4.3", "Affected")]
    [InlineData("12.4.4", ">= 12.4.0", "11.0.9", "Affected")]
    [InlineData("12.4.4", ">= 12.4.0", "12.4.3, 12.5.1", "Affected")]
    [InlineData("12.5.1", ">= 12.4.0", "12.4.3, 12.5.1", "NotAffected")]
    [InlineData("12.4.4", ">= 12.4.0", ">= 12.4.3", "NotAffected")]
    [InlineData("12.4.4", ">= 12.4.0", null, "Affected")]
    [InlineData("12.4.4", ">= 12.4.0", "soon", "Unknown")]
    [InlineData("12.4.4", "*", "12.4.3", "Unknown")]
    public void U_D2_13_a_version_is_matched_against_an_advisory_range(string version, string range, string? patched, string expected)
    {
        Assert.Equal(expected, EntryState(version, range, patched));
    }

    [Trait("Req", "D2")]
    [Fact] // U-D2-14: advisory pages are followed through the Link header
    public void U_D2_14_every_page_of_advisories_is_read()
    {
        var first = _dir.File("page1.json");
        var second = _dir.File("page2.json");
        File.WriteAllText(first, "[]");
        File.WriteAllText(second, Advisory("GHSA-page-twoo-0001", "< 13.0.0", "13.0.0"));
        var body = "$pages = @{ 'p1' = " + Quote(first) + "; 'p2' = " + Quote(second) + " }\n"
                   + "$get = { param($u) if ($u -like '*after=CURSOR*') { [pscustomobject]@{ Content = [IO.File]::ReadAllText($pages['p2']); Link = '' } } "
                   + "else { [pscustomobject]@{ Content = [IO.File]::ReadAllText($pages['p1']); Link = '<https://api.github.com/repos/qpdf/qpdf/security-advisories?after=CURSOR>; rel=\"next\"' } } }\n"
                   + "$a = Get-RepositoryAdvisories 'qpdf/qpdf' $get\n"
                   + "$f = Get-AdvisoryFindings 'qpdf' '12.4.3' $a\n"
                   + "'COUNT ' + $a.Count\n"
                   + "foreach ($x in $f) { 'FINDING ' + $x.Id + ' ' + $x.State }";
        var r = RunCheck(body);
        Assert.True(r.ExitCode == 0, r.Output);
        Assert.Contains("COUNT 1", r.Output, StringComparison.Ordinal);
        Assert.Contains("FINDING GHSA-page-twoo-0001 Affected", r.Output, StringComparison.Ordinal);
    }

    [Trait("Req", "D2")]
    [Theory] // U-D2-15: an advisories answer that is not a JSON array (empty body, null, an object) is a check not done, never zero advisories
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"message\": \"Not Found\"}")]
    public void U_D2_15_an_advisories_answer_that_is_not_an_array_fails_the_package(string body)
    {
        var responses = Recorded();
        responses["https://api.github.com/repos/qpdf/qpdf/security-advisories*"] = body;
        var r = RunPackageCheck("12.4.2", "6.5.438", "11.0.1", responses);
        Assert.Equal(1, r.ExitCode);
        Assert.Contains("qpdf 12.4.2: advisories of qpdf/qpdf not available", r.Output, StringComparison.Ordinal);
        Assert.Contains("not a JSON array", r.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("VERDICT", r.Output, StringComparison.Ordinal);
    }

    [Trait("Req", "D2")]
    [Fact] // U-D2-16: an empty array is a valid answer: no advisory
    public void U_D2_16_an_empty_advisories_array_is_valid()
    {
        var responses = Recorded();
        responses["https://api.github.com/repos/qpdf/qpdf/security-advisories*"] = " [ ] ";
        var r = RunPackageCheck("12.4.2", "6.5.438", "11.0.1", responses);
        Assert.True(r.ExitCode == 0, r.Output);
        Assert.Contains("qpdf 12.4.2: 0 published advisories in qpdf/qpdf checked.", r.Output, StringComparison.Ordinal);
        Assert.Contains("VERDICT: package allowed", r.Output, StringComparison.Ordinal);
    }

    [Trait("Req", "D2")]
    [Fact] // U-D2-17: an affecting advisory on a page read before a later page failed is still a failure, even with the switch
    public void U_D2_17_advisories_read_before_a_failed_page_are_evaluated()
    {
        var first = _dir.File("page1.json");
        File.WriteAllText(first, RecordedQpdfAdvisories);
        var body = "$page1 = " + Quote(first) + "\n"
                   + "$get = { param($u)\n"
                   + "  if ($u -like '*after=CURSOR*') { throw 'GET page 2 failed: The operation has timed out' }\n"
                   + "  if ($u -like '*/security-advisories*') { return [pscustomobject]@{ Content = [IO.File]::ReadAllText($page1); Link = '<https://api.github.com/repos/qpdf/qpdf/security-advisories?after=CURSOR>; rel=\"next\"' } }\n"
                   + "  return [pscustomobject]@{ Content = '{\"tag_name\": \"v12.4.3\"}'; Link = '' }\n"
                   + "}\n"
                   + "$qpdf.Version = '12.4.2'\n"
                   + "$r = Invoke-DependencySecurityCheck -Dependencies @($qpdf) -Get $get\n"
                   + "Assert-DependencySecurity $r -AllowUnchecked\n"
                   + "'VERDICT: package allowed'";
        var r = RunCheck(body);
        Assert.Equal(1, r.ExitCode);
        Assert.Contains("qpdf 12.4.2: GHSA-xx67-gh88-599v affects this version", r.Output, StringComparison.Ordinal);
        Assert.Contains("qpdf 12.4.2: advisories of qpdf/qpdf not available", r.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("VERDICT", r.Output, StringComparison.Ordinal);
    }

    [Trait("Req", "D2")]
    [Theory] // U-D2-18: a shipped version that is not a dotted numeric version stops the check, whatever the switch
    [InlineData("12.4.3-custom", "11.0.1", "qpdf version '12.4.3-custom' is not a dotted numeric version")]
    [InlineData("12.4.3", "eleven", ".NET runtime version 'eleven' is not a dotted numeric version")]
    public void U_D2_18_an_unparseable_shipped_version_fails_even_with_the_switch(string qpdf, string dotnet, string expected)
    {
        var r = RunPackageCheck(qpdf, "6.5.438", dotnet, Recorded(), allowUnchecked: true);
        Assert.Equal(1, r.ExitCode);
        Assert.Contains("THROWN: " + expected, r.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("VERDICT", r.Output, StringComparison.Ordinal);
    }

    [Trait("Req", "D2")]
    [Fact] // U-D2-19: the latest-release lookup is informational: its failure is a message, not a refusal
    public void U_D2_19_a_failed_latest_release_lookup_is_a_message_only()
    {
        var responses = Recorded();
        responses.Remove("https://api.github.com/repos/qpdf/qpdf/releases/latest");
        responses.Remove("https://api.github.com/repos/mozilla/pdf.js/releases/latest");
        var r = RunPackageCheck("12.4.3", "6.5.438", "11.0.1", responses);
        Assert.True(r.ExitCode == 0, r.Output);
        Assert.Contains("qpdf 12.4.3: latest release of qpdf/qpdf not available", r.Output, StringComparison.Ordinal);
        Assert.Contains("pdf.js 6.5.438: latest release of mozilla/pdf.js not available", r.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("WARNING", r.Output, StringComparison.Ordinal);
        Assert.Contains("VERDICT: package allowed", r.Output, StringComparison.Ordinal);
    }

    [Trait("Req", "D2")]
    [Fact] // U-D2-20: the request timeout bounds the whole request: a server that stalls in the middle of the body does not hold the build
    public async Task U_D2_20_a_body_that_stalls_ends_the_request_within_its_timeout()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(cts.Token);
            var stream = client.GetStream();
            var buffer = new byte[4096];
            var request = new StringBuilder();
            while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var n = await stream.ReadAsync(buffer, cts.Token);
                if (n == 0) return;
                request.Append(Encoding.ASCII.GetString(buffer, 0, n));
            }
            var head = "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 100000\r\n\r\n[";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), cts.Token);
            await stream.FlushAsync(cts.Token);
            await Task.Delay(TimeSpan.FromSeconds(90), cts.Token);
        }, cts.Token);
        try
        {
            var watch = Stopwatch.StartNew();
            var r = RunCheck($"try {{ Invoke-DependencyRequest 'http://127.0.0.1:{port}/stall' | Out-Null; 'COMPLETED' }} catch {{ 'FAILED: ' + $_.Exception.Message }}");
            watch.Stop();
            Assert.Contains("FAILED: ", r.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("COMPLETED", r.Output, StringComparison.Ordinal);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"the request took {watch.Elapsed}: {r.Output}");
        }
        finally
        {
            await cts.CancelAsync();
            listener.Stop();
            try
            {
                await server;
            }
            catch (OperationCanceledException) { }
            catch (System.Net.Sockets.SocketException) { }
            catch (IOException) { }
        }
    }
}
