using System.Text.Json;
using VersoPdf.Bridge;
using Xunit;

namespace VersoPdf.Tests;

// Step-2 subset of the bridge messages: ready / loaded / loadFailed only. Requirement: S1.
public class BridgeValidatorTests
{
    const string Origin = "https://versopdf-1.invalid";
    const string Source = Origin + "/pdfjs/web/viewer.html?file=/doc/1";
    const string Fp = "0123456789abcdef0123456789abcdef";
    const string Ready = "{\"v\":1,\"type\":\"ready\",\"pdfjsVersion\":\"6.5.438\"}";
    const string Failed = "{\"v\":1,\"type\":\"loadFailed\",\"reason\":\"invalid\"}";

    static BridgeValidator New() => new(Origin);

    static BridgeValidator Readied()
    {
        var v = New();
        Assert.True(v.Validate(Ready, Source).Accepted);
        return v;
    }

    static string Loaded(string numPages = "3", string fp = "\"" + Fp + "\"") => $"{{\"v\":1,\"type\":\"loaded\",\"numPages\":{numPages},\"fingerprint\":{fp}}}";

    [Trait("Req", "S1")]
    [Fact] // U-BR-01
    public void U_BR_01_valid_message_of_each_type_is_accepted_with_right_object()
    {
        var v = New();
        var r = v.Validate(Ready, Source);
        Assert.True(r.Accepted);
        Assert.Equal(new ReadyMessage("6.5.438"), r.Message);
        r = v.Validate(Loaded(), Source);
        Assert.True(r.Accepted);
        Assert.Equal(new LoadedMessage(3, Fp), r.Message);
        r = v.Validate("{\"v\":1,\"type\":\"loadFailed\",\"reason\":\"password\"}", Source);
        Assert.True(r.Accepted);
        Assert.Equal(new LoadFailedMessage("password"), r.Message);
    }

    [Trait("Req", "S1")]
    [Theory] // U-BR-02
    [InlineData("openFile")]
    [InlineData("save")]
    [InlineData("")]
    [InlineData("READY")]
    [InlineData("Ready")]
    public void U_BR_02_unknown_type_is_refused(string type)
    {
        var json = $"{{\"v\":1,\"type\":\"{type}\",\"pdfjsVersion\":\"6.5.438\"}}";
        Assert.False(New().Validate(json, Source).Accepted);
    }

    [Trait("Req", "S1")]
    [Theory] // U-BR-03
    [InlineData("")]
    [InlineData("\"v\":0,")]
    [InlineData("\"v\":2,")]
    [InlineData("\"v\":\"1\",")]
    public void U_BR_03_bad_or_missing_version_is_refused(string vProp)
    {
        var json = "{" + vProp + "\"type\":\"ready\",\"pdfjsVersion\":\"6.5.438\"}";
        Assert.False(New().Validate(json, Source).Accepted);
    }

    [Trait("Req", "S1")]
    [Theory] // U-BR-04: extra property on each type
    [InlineData("\"path\":\"C:\\\\Windows\\\\win.ini\"")]
    [InlineData("\"docId\":1")]
    [InlineData("\"file\":\"..\\\\x.pdf\"")]
    public void U_BR_04_extra_property_is_refused_for_every_type(string extra)
    {
        var v = Readied();
        Assert.False(New().Validate(Ready.TrimEnd('}') + "," + extra + "}", Source).Accepted);
        Assert.False(v.Validate(Loaded().TrimEnd('}') + "," + extra + "}", Source).Accepted);
        Assert.False(v.Validate(Failed.TrimEnd('}') + "," + extra + "}", Source).Accepted);
    }

    [Trait("Req", "S1")]
    [Theory] // U-BR-05: path/URL smuggled in constrained fields
    [InlineData("loadFailed", "C:\\\\x")]
    [InlineData("loadFailed", "INVALID")]
    [InlineData("loadFailed", "other")]
    [InlineData("loaded", "\\\\\\\\srv\\\\share")]
    [InlineData("loaded", "0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("loaded", "0123456789abcdef0123456789abcde")]
    [InlineData("loaded", "0123456789abcdef0123456789abcdef\\n")]
    [InlineData("ready", "file:///C:/")]
    [InlineData("ready", "6.5.438 ")]
    public void U_BR_05_constrained_fields_refuse_paths_and_bad_values(string type, string value)
    {
        var json = type switch
        {
            "loadFailed" => $"{{\"v\":1,\"type\":\"loadFailed\",\"reason\":\"{value}\"}}",
            "loaded" => $"{{\"v\":1,\"type\":\"loaded\",\"numPages\":1,\"fingerprint\":\"{value}\"}}",
            _ => $"{{\"v\":1,\"type\":\"ready\",\"pdfjsVersion\":\"{value}\"}}",
        };
        var v = type == "ready" ? New() : Readied();
        Assert.False(v.Validate(json, Source).Accepted);
    }

    [Trait("Req", "S1")]
    [Fact] // U-BR-07
    public void U_BR_07_message_over_4096_bytes_is_refused_without_parsing()
    {
        var v = New();
        var big = "{\"v\":1,\"type\":\"ready\",\"pdfjsVersion\":\"" + new string('a', 4100) + "\"}";
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(big) > 4096);
        var before = v.ParseCount;
        Assert.False(v.Validate(big, Source).Accepted);
        Assert.Equal(before, v.ParseCount);
        // multi-byte characters count as bytes, not chars
        var wide = "{\"v\":1,\"type\":\"ready\",\"pdfjsVersion\":\"" + new string('\u00e9', 2100) + "\"}";
        Assert.True(wide.Length < 4096 && System.Text.Encoding.UTF8.GetByteCount(wide) > 4096);
        Assert.False(v.Validate(wide, Source).Accepted);
        Assert.Equal(before, v.ParseCount);
    }

    [Trait("Req", "S1")]
    [Theory] // U-BR-08
    [InlineData("[]")]
    [InlineData("\"ready\"")]
    [InlineData("1")]
    [InlineData("null")]
    [InlineData("{")]
    [InlineData("")]
    [InlineData("{\"v\":1,\"type\":\"ready\",\"pdfjsVersion\":\"6.5.438\",\"x\":[[[[[1]]]]]}")]
    public void U_BR_08_non_object_root_invalid_json_or_deep_nesting_is_refused(string json)
    {
        Assert.False(New().Validate(json, Source).Accepted);
    }

    [Trait("Req", "S1")]
    [Theory] // U-BR-09
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("1.0")]
    [InlineData("2147483648")]
    [InlineData("\"3\"")]
    [InlineData("0")]
    [InlineData("100001")]
    [InlineData("1e2")]
    public void U_BR_09_numbers_must_be_integers_in_range(string numPages)
    {
        Assert.False(Readied().Validate(Loaded(numPages), Source).Accepted);
    }

    [Trait("Req", "S1")]
    [Theory]
    [InlineData("1")]
    [InlineData("100000")]
    public void U_BR_09_number_boundaries_are_accepted(string numPages)
    {
        Assert.True(Readied().Validate(Loaded(numPages), Source).Accepted);
    }

    [Trait("Req", "S1")]
    [Fact] // U-BR-10
    public void U_BR_10_duplicate_property_is_refused()
    {
        Assert.False(New().Validate("{\"v\":1,\"type\":\"ready\",\"pdfjsVersion\":\"6.5.438\",\"pdfjsVersion\":\"6.5.438\"}", Source).Accepted);
        Assert.False(Readied().Validate("{\"v\":1,\"type\":\"loaded\",\"numPages\":1,\"numPages\":2,\"fingerprint\":\"" + Fp + "\"}", Source).Accepted);
    }

    [Trait("Req", "S1")]
    [Theory] // U-BR-11
    [InlineData("https://versopdf-2.invalid/pdfjs/web/viewer.html")]
    [InlineData("about:blank")]
    [InlineData("https://versopdf-1.invalid/pdfjs/web/other.html")]
    [InlineData("https://versopdf-1.invalid/")]
    [InlineData("http://versopdf-1.invalid/pdfjs/web/viewer.html")]
    [InlineData("https://example.com/pdfjs/web/viewer.html")]
    [InlineData("")]
    public void U_BR_11_wrong_source_is_refused(string source)
    {
        Assert.False(New().Validate(Ready, source).Accepted);
    }

    [Trait("Req", "S1")]
    [Theory]
    [InlineData("https://versopdf-1.invalid/pdfjs/web/viewer.html")]
    [InlineData("https://versopdf-1.invalid/pdfjs/web/viewer.html?file=/doc/7")]
    public void U_BR_11_source_with_or_without_query_is_accepted(string source)
    {
        Assert.True(New().Validate(Ready, source).Accepted);
    }

    [Trait("Req", "S1")]
    [Fact] // U-BR-12
    public void U_BR_12_ready_must_come_first_second_ready_ignored_version_mismatch_flagged()
    {
        var v = New();
        Assert.False(v.Validate(Loaded(), Source).Accepted);
        Assert.False(v.Validate(Failed, Source).Accepted);
        Assert.True(v.Validate(Ready, Source).Accepted);
        Assert.False(v.Validate(Ready, Source).Accepted);
        Assert.True(v.Validate(Loaded(), Source).Accepted);

        var wrong = New();
        var r = wrong.Validate("{\"v\":1,\"type\":\"ready\",\"pdfjsVersion\":\"6.5.439\"}", Source);
        Assert.False(r.Accepted);
        Assert.True(wrong.VersionMismatch);
        Assert.False(New().VersionMismatch);
    }

    [Trait("Req", "S1")]
    [Fact] // U-BR-13
    public void U_BR_13_random_mutations_never_throw_and_accepted_results_conform_to_schema()
    {
        var seeds = new[] { Ready, Loaded(), "{\"v\":1,\"type\":\"loadFailed\",\"reason\":\"unexpected\"}" };
        const string alphabet = "{}[]\":,\\0123456789abcdefxyz .-+eE\n\u0000\u00e9\ud83d";
        var rng = new Random(20261121);
        for (var i = 0; i < 10_000; i++)
        {
            var seed = rng.Next(seeds.Length);
            var s = seeds[seed].ToCharArray().ToList();
            for (var m = rng.Next(1, 4); m > 0; m--)
            {
                var pos = rng.Next(Math.Max(1, s.Count));
                switch (rng.Next(3))
                {
                    case 0 when s.Count > 0:
                        s[pos] = alphabet[rng.Next(alphabet.Length)];
                        break;
                    case 1 when s.Count > 0:
                        s.RemoveAt(pos);
                        break;
                    default:
                        s.Insert(Math.Min(pos, s.Count), alphabet[rng.Next(alphabet.Length)]);
                        break;
                }
            }
            var json = new string(s.ToArray());
            var v = seed == 0 ? New() : Readied();
            BridgeResult r = null!;
            var ex = Record.Exception(() => r = v.Validate(json, Source));
            Assert.Null(ex);
            if (r.Accepted) AssertConforms(json, r);
        }
    }

    static void AssertConforms(string json, BridgeResult r)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(JsonValueKind.Object, root.ValueKind);
        Assert.Equal(1, root.GetProperty("v").GetInt32());
        var names = root.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        switch (r.Message)
        {
            case ReadyMessage m:
                Assert.Equal(["pdfjsVersion", "type", "v"], names);
                Assert.Equal("6.5.438", m.PdfjsVersion);
                break;
            case LoadedMessage m:
                Assert.Equal(["fingerprint", "numPages", "type", "v"], names);
                Assert.InRange(m.NumPages, 1, 100_000);
                Assert.Matches("^[0-9a-f]{32}$", m.Fingerprint);
                Assert.DoesNotContain('\n', m.Fingerprint);
                break;
            case LoadFailedMessage m:
                Assert.Equal(["reason", "type", "v"], names);
                Assert.Contains(m.Reason, new[] { "invalid", "password", "unexpected" });
                break;
            default:
                Assert.Fail("accepted result without a known message");
                break;
        }
    }
}
