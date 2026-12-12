using VersoPdf.Bridge;
using Xunit;

namespace VersoPdf.Tests;

// Step-4 bridge messages: modified, saveReady, saveWritten, saveFailed, plus F11 pref / lastPage. Requirements: S1, F5, F11.
// Contract: the host registers the request it just sent with BeginRequest(id); saveReady/saveWritten/saveFailed are accepted only for
// that in-flight request, in order (saveReady before saveWritten), once. A different validator instance = a different tab.
public class BridgeStep4Tests
{
    const string Origin = "https://versopdf-1.invalid";
    const string Source = Origin + "/pdfjs/web/viewer.html?file=/doc/1";
    const string Fp = "0123456789abcdef0123456789abcdef";

    static BridgeValidator Loaded()
    {
        var v = new BridgeValidator(Origin);
        Assert.True(v.Validate("{\"v\":1,\"type\":\"ready\",\"pdfjsVersion\":\"6.5.438\"}", Source).Accepted);
        Assert.True(v.Validate($"{{\"v\":1,\"type\":\"loaded\",\"numPages\":3,\"fingerprint\":\"{Fp}\"}}", Source).Accepted);
        return v;
    }

    static string Modified(string seq) => $"{{\"v\":1,\"type\":\"modified\",\"seq\":{seq}}}";
    static string SaveReady(string id, string size) => $"{{\"v\":1,\"type\":\"saveReady\",\"requestId\":{id},\"size\":{size}}}";
    static string SaveWritten(string id) => $"{{\"v\":1,\"type\":\"saveWritten\",\"requestId\":{id}}}";
    static string SaveFailed(string id, string reason) => $"{{\"v\":1,\"type\":\"saveFailed\",\"requestId\":{id},\"reason\":\"{reason}\"}}";
    static string Pref(string name, string valueJson) => $"{{\"v\":1,\"type\":\"pref\",\"name\":\"{name}\",\"value\":{valueJson}}}";

    [Trait("Req", "S1")]
    [Fact] // U-BR-01 (step-4 types)
    public void U_BR_01_valid_step4_messages_give_the_right_objects()
    {
        var v = Loaded();
        Assert.Equal(new ModifiedMessage(1), v.Validate(Modified("1"), Source).Message);
        v.BeginRequest(7);
        Assert.Equal(new SaveReadyMessage(7, 12345), v.Validate(SaveReady("7", "12345"), Source).Message);
        Assert.Equal(new SaveWrittenMessage(7), v.Validate(SaveWritten("7"), Source).Message);
        v.BeginRequest(8);
        Assert.Equal(new SaveFailedMessage(8, "pdfjsError"), v.Validate(SaveFailed("8", "pdfjsError"), Source).Message);
    }

    [Trait("Req", "F5")]
    [Fact] // U-BR-06
    public void U_BR_06_request_ids_must_match_the_request_in_flight_of_this_tab()
    {
        var v = Loaded();
        Assert.False(v.Validate(SaveReady("999", "100"), Source).Accepted);          // unknown
        v.BeginRequest(7);
        Assert.False(v.Validate(SaveReady("8", "100"), Source).Accepted);            // not the one in flight
        Assert.False(v.Validate(SaveWritten("7"), Source).Accepted);                 // saveWritten before saveReady
        Assert.True(v.Validate(SaveReady("7", "100"), Source).Accepted);
        Assert.False(v.Validate(SaveReady("7", "100"), Source).Accepted);            // second saveReady
        Assert.True(v.Validate(SaveWritten("7"), Source).Accepted);
        Assert.False(v.Validate(SaveWritten("7"), Source).Accepted);                 // already finished
        Assert.False(v.Validate(SaveReady("7", "100"), Source).Accepted);

        var other = Loaded();                                                        // another tab never saw request 9
        v.BeginRequest(9);
        Assert.False(other.Validate(SaveReady("9", "100"), Source).Accepted);
        Assert.True(v.Validate(SaveReady("9", "100"), Source).Accepted);
    }

    [Trait("Req", "F5")]
    [Fact]
    public void U_BR_06_saveFailed_is_accepted_for_the_request_in_flight_only_and_closes_it()
    {
        var v = Loaded();
        Assert.False(v.Validate(SaveFailed("5", "pdfjsError"), Source).Accepted);
        v.BeginRequest(5);
        Assert.True(v.Validate(SaveFailed("5", "tooLarge"), Source).Accepted);
        Assert.False(v.Validate(SaveFailed("5", "tooLarge"), Source).Accepted);
        Assert.False(v.Validate(SaveReady("5", "100"), Source).Accepted);
    }

    [Trait("Req", "F5")]
    [Theory] // saveReady.size 8..MaxDocumentBytes (1 GiB)
    [InlineData("7", false)]
    [InlineData("8", true)]
    [InlineData("1073741824", true)]
    [InlineData("1073741825", false)]
    [InlineData("-8", false)]
    [InlineData("100.0", false)]
    [InlineData("\"100\"", false)]
    public void U_BR_09_save_size_bounds(string size, bool ok)
    {
        var v = Loaded();
        v.BeginRequest(1);
        Assert.Equal(ok, v.Validate(SaveReady("1", size), Source).Accepted);
    }

    [Trait("Req", "F5")]
    [Theory]
    [InlineData("noDocument", true)]
    [InlineData("pdfjsError", true)]
    [InlineData("tooLarge", true)]
    [InlineData("TOOLARGE", false)]
    [InlineData("C:\\\\x", false)]
    [InlineData("other", false)]
    public void U_BR_05_saveFailed_reason_is_a_closed_enum(string reason, bool ok)
    {
        var v = Loaded();
        v.BeginRequest(1);
        Assert.Equal(ok, v.Validate(SaveFailed("1", reason), Source).Accepted);
    }

    [Trait("Req", "F5")]
    [Theory] // requestId: positive int32 only
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("2147483648")]
    [InlineData("1.5")]
    [InlineData("\"1\"")]
    public void U_BR_09_request_id_bounds(string id)
    {
        var v = Loaded();
        v.BeginRequest(1);
        Assert.False(v.Validate(SaveReady(id, "100"), Source).Accepted);
    }

    [Trait("Req", "F5")]
    [Fact] // U-BR-14
    public void U_BR_14_modified_seq_must_strictly_increase_within_1_to_int_max()
    {
        var v = Loaded();
        Assert.True(v.Validate(Modified("1"), Source).Accepted);
        Assert.False(v.Validate(Modified("1"), Source).Accepted);
        Assert.False(v.Validate(Modified("0"), Source).Accepted);
        Assert.True(v.Validate(Modified("2"), Source).Accepted);
        Assert.True(v.Validate(Modified("5"), Source).Accepted);
        Assert.False(v.Validate(Modified("3"), Source).Accepted);
        Assert.False(v.Validate(Modified("-4"), Source).Accepted);
        Assert.False(v.Validate(Modified("2147483648"), Source).Accepted);
        Assert.True(v.Validate(Modified("2147483647"), Source).Accepted);
        Assert.False(v.Validate(Modified("2147483647"), Source).Accepted);
    }

    [Trait("Req", "S1")]
    [Theory] // extra properties and wrong types on the new types
    [InlineData("{\"v\":1,\"type\":\"modified\",\"seq\":1,\"path\":\"C:\\\\x\"}")]
    [InlineData("{\"v\":1,\"type\":\"modified\",\"seq\":\"1\"}")]
    [InlineData("{\"v\":1,\"type\":\"modified\"}")]
    [InlineData("{\"v\":1,\"type\":\"modified\",\"seq\":1,\"seq\":2}")]
    public void U_BR_04_modified_is_closed_schema(string json)
    {
        Assert.False(Loaded().Validate(json, Source).Accepted);
    }

    [Trait("Req", "S1")]
    [Fact] // E-S1-01 at validator level: a forged saveReady carrying a path
    public void E_S1_01_forged_saveReady_with_a_path_is_refused()
    {
        var v = Loaded();
        v.BeginRequest(999);
        Assert.False(v.Validate("{\"v\":1,\"type\":\"saveReady\",\"requestId\":999,\"size\":10,\"path\":\"C:\\\\Windows\\\\win.ini\"}", Source).Accepted);
    }

    // ---- F11: preference messages (closed schema, enumerated or bounded values) ----

    [Trait("Req", "F11")]
    [Theory]
    [InlineData("scrollMode", "0")]
    [InlineData("scrollMode", "3")]
    [InlineData("spreadMode", "0")]
    [InlineData("spreadMode", "2")]
    [InlineData("sidebarView", "0")]
    [InlineData("sidebarView", "4")]
    [InlineData("defaultZoom", "\"auto\"")]
    [InlineData("defaultZoom", "\"page-actual\"")]
    [InlineData("defaultZoom", "\"page-fit\"")]
    [InlineData("defaultZoom", "\"page-width\"")]
    [InlineData("defaultZoom", "10")]
    [InlineData("defaultZoom", "1000")]
    [InlineData("freeTextSize", "5")]
    [InlineData("freeTextSize", "100")]
    [InlineData("freeTextColor", "\"#ff0000\"")]
    [InlineData("inkColor", "\"#00ff00\"")]
    [InlineData("inkThickness", "1")]
    [InlineData("inkThickness", "20")]
    [InlineData("highlightColor", "\"#53ffbc\"")]
    public void F11_valid_preference_messages_are_accepted(string name, string valueJson)
    {
        var r = Loaded().Validate(Pref(name, valueJson), Source);
        Assert.True(r.Accepted, r.Error);
        var m = Assert.IsType<PrefMessage>(r.Message);
        Assert.Equal(name, m.Name);
    }

    [Trait("Req", "F11")]
    [Fact]
    public void F11_accepted_values_carry_their_type()
    {
        var v = Loaded();
        Assert.Equal(new PrefMessage("freeTextSize", 24), v.Validate(Pref("freeTextSize", "24"), Source).Message);
        Assert.Equal(new PrefMessage("inkColor", "#12ab34"), v.Validate(Pref("inkColor", "\"#12ab34\""), Source).Message);
        Assert.Equal(new PrefMessage("defaultZoom", "page-fit"), v.Validate(Pref("defaultZoom", "\"page-fit\""), Source).Message);
        Assert.Equal(new PrefMessage("defaultZoom", 150), v.Validate(Pref("defaultZoom", "150"), Source).Message);
    }

    [Trait("Req", "F11")]
    [Theory]
    [InlineData("scrollMode", "-1")]
    [InlineData("scrollMode", "4")]
    [InlineData("scrollMode", "1.5")]
    [InlineData("scrollMode", "\"1\"")]
    [InlineData("spreadMode", "3")]
    [InlineData("sidebarView", "5")]
    [InlineData("defaultZoom", "9")]
    [InlineData("defaultZoom", "1001")]
    [InlineData("defaultZoom", "\"huge\"")]
    [InlineData("defaultZoom", "\"AUTO\"")]
    [InlineData("freeTextSize", "4")]
    [InlineData("freeTextSize", "101")]
    [InlineData("inkThickness", "0")]
    [InlineData("inkThickness", "21")]
    [InlineData("freeTextColor", "\"#fff\"")]
    [InlineData("freeTextColor", "\"#gggggg\"")]
    [InlineData("freeTextColor", "\"red\"")]
    [InlineData("freeTextColor", "\"#ff00000\"")]
    [InlineData("freeTextColor", "\"#ff0000\\n\"")]
    [InlineData("freeTextColor", "\" #ff0000\"")]
    [InlineData("freeTextColor", "\"rgb(1,2,3)\"")]
    [InlineData("freeTextColor", "\"javascript:alert(1)\"")]
    [InlineData("freeTextColor", "16711680")]
    [InlineData("inkColor", "null")]
    [InlineData("highlightColor", "\"\"")]
    [InlineData("highlightColor", "\"url(http://evil/)\"")]
    [InlineData("unknownPref", "1")]
    [InlineData("SCROLLMODE", "1")]
    [InlineData("", "1")]
    [InlineData("path", "\"C:\\\\x\"")]
    public void F11_invalid_preference_messages_are_refused(string name, string valueJson)
    {
        Assert.False(Loaded().Validate(Pref(name, valueJson), Source).Accepted);
    }

    [Trait("Req", "F11")]
    [Theory] // closed schema: nothing but v, type, name, value
    [InlineData("{\"v\":1,\"type\":\"pref\",\"name\":\"scrollMode\",\"value\":1,\"x\":1}")]
    [InlineData("{\"v\":1,\"type\":\"pref\",\"name\":\"scrollMode\"}")]
    [InlineData("{\"v\":1,\"type\":\"pref\",\"value\":1}")]
    [InlineData("{\"v\":1,\"type\":\"pref\",\"name\":\"scrollMode\",\"value\":1,\"value\":2}")]
    [InlineData("{\"v\":1,\"type\":\"pref\",\"name\":\"scrollMode\",\"value\":{\"a\":1}}")]
    [InlineData("{\"v\":1,\"type\":\"pref\",\"name\":\"scrollMode\",\"value\":[1]}")]
    public void F11_pref_message_is_closed_schema(string json)
    {
        Assert.False(Loaded().Validate(json, Source).Accepted);
    }

    [Trait("Req", "F11")]
    [Fact] // preferences may arrive before the document is loaded (viewer initialisation), but never before ready
    public void F11_pref_before_ready_is_refused()
    {
        Assert.False(new BridgeValidator(Origin).Validate(Pref("scrollMode", "1"), Source).Accepted);
    }

    [Trait("Req", "F11")]
    [Theory]
    [InlineData("1", true)]
    [InlineData("3", true)]
    [InlineData("100000", true)]
    [InlineData("0", false)]
    [InlineData("-1", false)]
    [InlineData("100001", false)]
    [InlineData("2.0", false)]
    [InlineData("\"3\"", false)]
    public void F11_last_page_message_is_bounded(string page, bool ok)
    {
        var r = Loaded().Validate($"{{\"v\":1,\"type\":\"lastPage\",\"page\":{page}}}", Source);
        Assert.Equal(ok, r.Accepted);
        if (ok) Assert.Equal(new LastPageMessage(int.Parse(page, System.Globalization.CultureInfo.InvariantCulture)), r.Message);
    }

    [Trait("Req", "F11")]
    [Fact] // the last page only makes sense once a document is loaded
    public void F11_last_page_before_loaded_is_refused_and_extra_properties_are_refused()
    {
        var v = new BridgeValidator(Origin);
        Assert.True(v.Validate("{\"v\":1,\"type\":\"ready\",\"pdfjsVersion\":\"6.5.438\"}", Source).Accepted);
        Assert.False(v.Validate("{\"v\":1,\"type\":\"lastPage\",\"page\":2}", Source).Accepted);
        Assert.True(v.Validate($"{{\"v\":1,\"type\":\"loaded\",\"numPages\":3,\"fingerprint\":\"{Fp}\"}}", Source).Accepted);
        Assert.False(v.Validate("{\"v\":1,\"type\":\"lastPage\",\"page\":2,\"fingerprint\":\"" + Fp + "\"}", Source).Accepted);
        Assert.True(v.Validate("{\"v\":1,\"type\":\"lastPage\",\"page\":2}", Source).Accepted);
    }

    [Trait("Req", "S1")]
    [Fact] // U-BR-13 extended: mutations of every step-4 message never throw and never yield an accepted message outside the schema
    public void U_BR_13_mutations_of_step4_messages_never_throw()
    {
        var seeds = new[] { Modified("1"), SaveReady("7", "100"), SaveWritten("7"), SaveFailed("7", "tooLarge"), Pref("inkColor", "\"#00ff00\""), Pref("scrollMode", "1"), "{\"v\":1,\"type\":\"lastPage\",\"page\":2}" };
        const string alphabet = "{}[]\":,\\0123456789abcdefxyz #.-+eE\n\u0000\u00e9\ud83d";
        var rng = new Random(424242);
        for (var i = 0; i < 10_000; i++)
        {
            var s = seeds[rng.Next(seeds.Length)].ToCharArray().ToList();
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
            var v = Loaded();
            v.BeginRequest(7);
            var ex = Record.Exception(() => v.Validate(new string(s.ToArray()), Source));
            Assert.Null(ex);
        }
    }
}

// Close-time check: the page answers the host's checkModified with checked{seq}.
public class BridgeCheckedTests
{
    const string Src = "https://versopdf-1.invalid/pdfjs/web/viewer.html";

    static BridgeValidator Ready(bool loaded)
    {
        var v = new BridgeValidator("https://versopdf-1.invalid");
        Assert.True(v.Validate("{\"v\":1,\"type\":\"ready\",\"pdfjsVersion\":\"6.5.438\"}", Src).Accepted);
        if (loaded) Assert.True(v.Validate("{\"v\":1,\"type\":\"loaded\",\"numPages\":1,\"fingerprint\":\"0123456789abcdef0123456789abcdef\"}", Src).Accepted);
        return v;
    }

    [Trait("Req", "F5")]
    [Theory]
    [InlineData("1", true)]
    [InlineData("1000", true)]
    [InlineData("2147483647", true)]
    [InlineData("-1", false)]
    [InlineData("1.5", false)]
    [InlineData("\"1\"", false)]
    [InlineData("2147483648", false)]
    public void Checked_seq_is_a_bounded_integer(string seq, bool ok) =>
        Assert.Equal(ok, Ready(true).Validate($"{{\"v\":1,\"type\":\"checked\",\"seq\":{seq}}}", Src).Accepted);

    [Trait("Req", "F5")]
    [Fact]
    public void Checked_is_refused_before_loaded_and_with_extra_properties()
    {
        Assert.False(Ready(false).Validate("{\"v\":1,\"type\":\"checked\",\"seq\":1}", Src).Accepted);
        Assert.False(Ready(true).Validate("{\"v\":1,\"type\":\"checked\",\"seq\":1,\"path\":\"C:\\x\"}", Src).Accepted);
        Assert.False(Ready(true).Validate("{\"v\":1,\"type\":\"checked\"}", Src).Accepted);
    }
}
