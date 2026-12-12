using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using VersoPdf.Localization;
using Xunit;

namespace VersoPdf.Tests;

// Requirement: L10N.
[Collection("cwd")] // touches CurrentUICulture
public class LocalizationTests
{
    static string LocDir => RepoPaths.Combine("src", "VersoPdf", "Localization");

    static IEnumerable<string> ShippedLanguages() =>
        new[] { "en" }.Concat(Directory.GetFiles(LocDir, "Strings.*.resx")
            .Select(f => Path.GetFileNameWithoutExtension(f)["Strings.".Length..]));

    [Trait("Req", "L10N")]
    [Fact] // U-L10N-01
    public void U_L10N_01_every_string_property_is_non_empty_for_every_shipped_language()
    {
        var props = typeof(Strings).GetProperties(BindingFlags.Public | BindingFlags.Static).Where(p => p.PropertyType == typeof(string)).ToList();
        Assert.NotEmpty(props);
        var saved = CultureInfo.CurrentUICulture;
        try
        {
            foreach (var lang in ShippedLanguages())
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(lang);
                foreach (var p in props)
                    Assert.False(string.IsNullOrWhiteSpace((string?)p.GetValue(null)), $"{p.Name} empty for {lang}");
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = saved;
        }
    }

    [Trait("Req", "L10N")]
    [Fact] // U-L10N-02
    public void U_L10N_02_every_language_file_has_the_same_keys_and_placeholders_as_the_neutral_one()
    {
        var neutralPath = Path.Combine(LocDir, "Strings.resx");
        Assert.True(File.Exists(neutralPath), neutralPath);
        var neutral = Read(neutralPath);
        Assert.NotEmpty(neutral);
        foreach (var f in Directory.GetFiles(LocDir, "Strings.*.resx"))
        {
            var other = Read(f);
            Assert.Equal(neutral.Keys.OrderBy(k => k, StringComparer.Ordinal), other.Keys.OrderBy(k => k, StringComparer.Ordinal));
            foreach (var (k, v) in neutral) Assert.Equal(Placeholders(v), Placeholders(other[k]));
        }
    }

    static Dictionary<string, string> Read(string path) =>
        XDocument.Load(path).Root!.Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

    static string[] Placeholders(string s) => Regex.Matches(s, @"\{\d+[^}]*\}").Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal).ToArray();

    [Trait("Req", "L10N")]
    [Theory] // U-L10N-03
    [InlineData("fr-FR", "auto", "en", "en")]
    [InlineData("fr-FR", "auto", "en,fr", "fr")]
    [InlineData("fr-CA", "auto", "en,fr", "fr")]
    [InlineData("de-DE", "fr", "en,fr", "fr")]
    [InlineData("de-DE", "it", "en", "en")]
    [InlineData("en-US", "auto", "en", "en")]
    public void U_L10N_03_language_selection(string os, string setting, string shipped, string expected)
    {
        Assert.Equal(expected, LanguageSelector.Select(os, setting, shipped.Split(',')));
    }
}
