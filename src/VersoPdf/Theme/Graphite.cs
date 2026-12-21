namespace VersoPdf.Theme;

// F18 "Graphite": the only colour table of the application; the pdf.js sheet is generated from it (ThemeCss).
public static class Graphite
{
    public const int Radius = 4;
    public const int TabRadius = 6;

    // Windows high contrast wins: Graphite applies only without it (F18). Read once at startup.
    public static bool ShouldApply(bool highContrast) => !highContrast;

    // Set once by Program before any window; true by default (tests of the renderer and the tokens).
    public static bool Applied { get; set; } = true;

    // A Graphite colour, or the Windows colour when Graphite does not apply (high contrast).
    public static Color Pick(Color graphite, Color system) => Applied ? graphite : system;

    public static Color Title { get; } = Rgb(0x1c1d20);
    public static Color TitleText { get; } = Rgb(0xe9e9ea);
    public static Color Bar { get; } = Rgb(0x1c1d20);
    public static Color BarText { get; } = Rgb(0xe2e3e5);
    // Visible on every bar, pdf.js's included (1.36:1 on PdfBar; #2c2e33 of the mockup was 1.09:1).
    public static Color Hover { get; } = Rgb(0x3a3d43);
    public static Color Tab { get; } = Rgb(0x24262a);
    public static Color TabText { get; } = Rgb(0x9a9da4);
    public static Color TabActive { get; } = Rgb(0x303237);
    public static Color TabActiveText { get; } = Rgb(0xf3f3f4);
    public static Color Accent { get; } = Rgb(0xe0a85c);
    public static Color AccentText { get; } = Rgb(0x303237);
    public static Color PdfBar { get; } = Rgb(0x26282c);
    public static Color PdfBarText { get; } = Rgb(0xd9dadd);
    public static Color Field { get; } = Rgb(0x1c1d20);
    public static Color FieldBorder { get; } = Rgb(0x6b6f78);
    public static Color Canvas { get; } = Rgb(0x141517);
    public static Color Side { get; } = Rgb(0x1c1d20);
    public static Color Separator { get; } = Rgb(0x33363c);
    public static Color Text { get; } = Rgb(0xe2e3e5);
    public static Color Muted { get; } = Rgb(0x9a9da4);
    // Drop-down menus (proposal 2 "Windows 11 without icons"): a surface lighter than the bars, a visible border.
    public static Color MenuSurface { get; } = Rgb(0x2b2d31);
    public static Color MenuBorder { get; } = Rgb(0x3f4249);

    // Ribbon (F29): a tool that is on (the accent over PdfBar), a pressed button, a command that cannot be used now.
    public static Color RibbonOn { get; } = Blend(PdfBar, Accent, 0.16);
    public static Color RibbonOnHover { get; } = Blend(PdfBar, Accent, 0.26);
    public static Color RibbonOnBorder { get; } = Blend(PdfBar, Accent, 0.42);
    public static Color RibbonOptions { get; } = Blend(PdfBar, Accent, 0.07);
    public static Color RibbonPressed { get; } = Rgb(0x44474e);
    public static Color RibbonDisabled { get; } = Rgb(0x676a72);

    // DWM's COLORREF: 0x00BBGGRR.
    public static int ToColorRef(Color color) => color.R | (color.G << 8) | (color.B << 16);

    // "#rrggbb", lower case (the form pdf.js and the tests read back).
    public static string ToCss(Color color) => $"#{color.R:x2}{color.G:x2}{color.B:x2}";

    // The accent a little lighter: the Sign button under the mouse.
    public static Color AccentHover { get; } = Blend(Accent, Color.White, 0.08);

    static Color Rgb(int rgb) => Color.FromArgb(255, (rgb >> 16) & 0xff, (rgb >> 8) & 0xff, rgb & 0xff);

    static Color Blend(Color from, Color to, double amount) => Color.FromArgb(255,
        (int)Math.Round(from.R + (to.R - from.R) * amount),
        (int)Math.Round(from.G + (to.G - from.G) * amount),
        (int)Math.Round(from.B + (to.B - from.B) * amount));
}
