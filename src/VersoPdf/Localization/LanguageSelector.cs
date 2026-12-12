namespace VersoPdf.Localization;

// L10N: explicit setting if shipped, else Windows UI language, then its parent, else English.
public static class LanguageSelector
{
    public const string Auto = "auto";
    public const string Fallback = "en";
    public static readonly IReadOnlyList<string> Shipped = [Fallback];

    public static string Select(string osUiCulture, string setting, IReadOnlyCollection<string> shipped)
    {
        ArgumentNullException.ThrowIfNull(shipped);
        string? Find(string? lang) => string.IsNullOrEmpty(lang) ? null : shipped.FirstOrDefault(s => string.Equals(s, lang, StringComparison.OrdinalIgnoreCase));
        if (!string.Equals(setting, Auto, StringComparison.OrdinalIgnoreCase) && Find(setting) is { } chosen) return chosen;
        return Find(osUiCulture) ?? Find(osUiCulture?.Split('-')[0]) ?? Fallback;
    }

    // Locale passed to WebView2 (navigator.language) and pdf.js (localeProperties): L10N.
    public static string BrowserLocale(string language) => string.Equals(language, Fallback, StringComparison.OrdinalIgnoreCase) ? "en-US" : language;
}
