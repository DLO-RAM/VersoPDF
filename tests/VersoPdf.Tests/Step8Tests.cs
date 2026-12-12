using System.Drawing;
using System.Globalization;
using System.Text.RegularExpressions;
using VersoPdf.Theme;
using Xunit;

namespace VersoPdf.Tests;

// F18 "Graphite". API contract:
//   namespace VersoPdf.Theme
//     static class Graphite : System.Drawing.Color properties Title, TitleText, Bar, BarText, Hover, Tab, TabText, TabActive, TabActiveText, Accent,
//         AccentText, PdfBar, PdfBarText, Field, FieldBorder, Canvas, Side, Separator, Text, Muted ; const int Radius = 4, TabRadius = 6 ;
//         static int ToColorRef(Color) -> 0x00BBGGRR
//     static class ThemeCss : static string Build() ; static IReadOnlyList<string> Variables (every redefined "--name", with the dashes)
//     sealed class GraphiteRenderer : ToolStripProfessionalRenderer, public parameterless constructor; the Sign button is the item with Name "sign".
// Choices that differ from the mockup: FieldBorder is #6b6f78 (not #3a3d43); the toolbar keeps its buttons.
public class GraphiteTokenTests
{
    static string Hex(Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";

    [Trait("Req", "F18")]
    [Fact] // U-F18-01
    public void U_F18_01_every_token_has_the_documented_opaque_value()
    {
        var expected = new Dictionary<string, (Color Actual, string Hex)>
        {
            ["Title"] = (Graphite.Title, "#1c1d20"),
            ["TitleText"] = (Graphite.TitleText, "#e9e9ea"),
            ["Bar"] = (Graphite.Bar, "#1c1d20"),
            ["BarText"] = (Graphite.BarText, "#e2e3e5"),
            ["Hover"] = (Graphite.Hover, "#3a3d43"),
            ["Tab"] = (Graphite.Tab, "#24262a"),
            ["TabText"] = (Graphite.TabText, "#9a9da4"),
            ["TabActive"] = (Graphite.TabActive, "#303237"),
            ["TabActiveText"] = (Graphite.TabActiveText, "#f3f3f4"),
            ["Accent"] = (Graphite.Accent, "#e0a85c"),
            ["AccentText"] = (Graphite.AccentText, "#303237"),
            ["PdfBar"] = (Graphite.PdfBar, "#26282c"),
            ["PdfBarText"] = (Graphite.PdfBarText, "#d9dadd"),
            ["Field"] = (Graphite.Field, "#1c1d20"),
            ["FieldBorder"] = (Graphite.FieldBorder, "#6b6f78"),
            ["Canvas"] = (Graphite.Canvas, "#141517"),
            ["Side"] = (Graphite.Side, "#1c1d20"),
            ["Separator"] = (Graphite.Separator, "#33363c"),
            ["Text"] = (Graphite.Text, "#e2e3e5"),
            ["Muted"] = (Graphite.Muted, "#9a9da4"),
            ["MenuSurface"] = (Graphite.MenuSurface, "#2b2d31"),
            ["MenuBorder"] = (Graphite.MenuBorder, "#3f4249"),
        };
        foreach (var (name, (actual, hex)) in expected)
        {
            Assert.Equal(hex, Hex(actual));
            Assert.True(actual.A == 255, name + " must be opaque");
        }
        Assert.Equal(4, Graphite.Radius);
        Assert.Equal(6, Graphite.TabRadius);
    }

    static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    static double Ratio(Color a, Color b)
    {
        var (hi, lo) = (Math.Max(Luminance(a), Luminance(b)), Math.Min(Luminance(a), Luminance(b)));
        return (hi + 0.05) / (lo + 0.05);
    }

    [Trait("Req", "F18")]
    [Fact] // U-F18-03: WCAG AA for text (4.5:1), and 3:1 for the outline of a field
    public void U_F18_03_text_and_field_outline_contrast_meets_wcag()
    {
        (string Name, Color Text, Color Background)[] pairs =
        [
            ("Text/Bar", Graphite.Text, Graphite.Bar),
            ("Text/PdfBar", Graphite.Text, Graphite.PdfBar),
            ("Text/Canvas", Graphite.Text, Graphite.Canvas),
            ("Text/Hover", Graphite.Text, Graphite.Hover),
            ("Text/TabActive", Graphite.Text, Graphite.TabActive),
            ("Text/Tab", Graphite.Text, Graphite.Tab),
            ("TitleText/Title", Graphite.TitleText, Graphite.Title),
            ("PdfBarText/PdfBar", Graphite.PdfBarText, Graphite.PdfBar),
            ("TabActiveText/TabActive", Graphite.TabActiveText, Graphite.TabActive),
            ("TabText/Tab", Graphite.TabText, Graphite.Tab),
            ("Muted/Bar", Graphite.Muted, Graphite.Bar),
            ("Muted/PdfBar", Graphite.Muted, Graphite.PdfBar),
            ("Accent/Bar", Graphite.Accent, Graphite.Bar),
            ("Accent/PdfBar", Graphite.Accent, Graphite.PdfBar),
            ("Accent/Hover", Graphite.Accent, Graphite.Hover),
            ("AccentText/Accent", Graphite.AccentText, Graphite.Accent),
            ("Text/Field", Graphite.Text, Graphite.Field),
        ];
        foreach (var (name, text, background) in pairs) Assert.True(Ratio(text, background) >= 4.5, $"{name}: {Ratio(text, background):0.00}");
        Assert.True(Ratio(Graphite.FieldBorder, Graphite.Field) >= 3.0, $"FieldBorder/Field: {Ratio(Graphite.FieldBorder, Graphite.Field):0.00}");
    }

    [Trait("Req", "F18")]
    [Fact] // U-F18-05
    public void U_F18_05_colors_convert_to_dwm_colorref()
    {
        Assert.Equal(0x00201D1C, Graphite.ToColorRef(Graphite.Title));
        Assert.Equal(0x00FFFFFF, Graphite.ToColorRef(Color.White));
        Assert.Equal(0x000000FF, Graphite.ToColorRef(Color.FromArgb(255, 0xFF, 0, 0)));
    }
}

public class ThemeCssTests
{
    // variable -> (token value, a text the selector of its rule must contain; "" = :root)
    static readonly Dictionary<string, (Color Value, string Selector)> Expected = Build();

    static Dictionary<string, (Color, string)> Build()
    {
        var d = new Dictionary<string, (Color, string)>();
        void Root(string name, Color value) => d[name] = (value, ":root");
        Root("--main-color", Graphite.Text);
        Root("--body-bg-color", Graphite.Canvas);
        Root("--toolbar-bg-color", Graphite.PdfBar);
        Root("--toolbar-border-color", Graphite.Separator);
        Root("--sidebar-toolbar-bg-color", Graphite.Side);
        Root("--sidebar-narrow-bg-color", Graphite.Side);
        Root("--button-hover-color", Graphite.Hover);
        Root("--toggled-btn-color", Graphite.Accent);
        Root("--toggled-btn-bg-color", Graphite.Hover);
        Root("--toggled-hover-active-btn-color", Graphite.TabActive);
        Root("--dropdown-btn-bg-color", Graphite.Field);
        Root("--separator-color", Graphite.Separator);
        Root("--field-color", Graphite.Text);
        Root("--field-bg-color", Graphite.Field);
        Root("--field-border-color", Graphite.FieldBorder);
        Root("--doorhanger-bg-color", Graphite.PdfBar);
        Root("--doorhanger-border-color", Graphite.Separator);
        Root("--doorhanger-hover-color", Graphite.TabActiveText);
        Root("--doorhanger-separator-color", Graphite.Separator);
        Root("--scrollbar-color", Graphite.FieldBorder);
        Root("--scrollbar-bg-color", Graphite.Canvas);
        Root("--progressBar-color", Graphite.Accent);
        Root("--progressBar-bg-color", Graphite.Side);
        Root("--toolbar-icon-bg-color", Graphite.PdfBarText);
        Root("--toolbar-icon-hover-bg-color", Graphite.TabActiveText);
        Root("--text-color", Graphite.Text);
        Root("--background-color-box", Graphite.Side);
        Root("--background-color-canvas", Graphite.Side);
        Root("--color-accent-primary", Graphite.Accent);
        Root("--focus-outline-color", Graphite.Accent);
        Root("--border-color-interactive", Graphite.FieldBorder);
        Root("--button-background-color", Graphite.Hover);
        Root("--button-background-color-hover", Graphite.TabActive);
        Root("--button-background-color-primary", Graphite.Accent);
        Root("--button-text-color-primary", Graphite.AccentText);
        d["--sidebar-bg-color"] = (Graphite.Side, "#viewsManager");
        d["--header-bg"] = (Graphite.PdfBar, "#viewsManager");
        d["--image-page-number-bg"] = (Graphite.Hover, "#viewsManager");
        d["--editor-toolbar-bg-color"] = (Graphite.PdfBar, ".editToolbar");
        d["--editor-toolbar-fg-color"] = (Graphite.Text, ".editToolbar");
        d["--editor-toolbar-border-color"] = (Graphite.FieldBorder, ".editToolbar");
        d["--editor-toolbar-hover-bg-color"] = (Graphite.Hover, ".editToolbar");
        return d;
    }

    // The primary button states have no fixed token; any amber-family colour will do (pdf.js falls back to cyan).
    public static readonly string[] AmberVariables = ["--button-background-color-primary-hover", "--button-background-color-primary-active"];

    // (selector, declarations) of every flat rule
    internal static List<(string Selector, string Body)> Rules(string css) =>
        [.. Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}").Select(m => (m.Groups[1].Value.Trim(), m.Groups[2].Value))];

    [Trait("Req", "F18")]
    [Fact] // U-F18-02
    public void U_F18_02_the_generated_sheet_redefines_exactly_the_listed_variables_with_the_token_values()
    {
        var css = ThemeCss.Build();
        var rules = Rules(css);
        foreach (var (name, (value, selector)) in Expected)
        {
            var matches = rules.SelectMany(r => Regex.Matches(r.Body, Regex.Escape(name) + @"\s*:\s*([^;}]+)").Select(m => (r.Selector, Value: m.Groups[1].Value.Trim()))).ToList();
            var one = Assert.Single(matches);
            Assert.Contains(selector, one.Selector, StringComparison.Ordinal);
            Assert.Equal($"#{value.R:x2}{value.G:x2}{value.B:x2}", one.Value.ToLowerInvariant());
        }
        Assert.Equal(Expected.Keys.Concat(AmberVariables).Order(StringComparer.Ordinal), ThemeCss.Variables.Order(StringComparer.Ordinal));
        var slider = Assert.Single(rules, r => r.Body.Contains("accent-color", StringComparison.Ordinal));
        Assert.Contains(".editorParamsSlider", slider.Selector, StringComparison.Ordinal);
        Assert.Matches(@"accent-color\s*:\s*#e0a85c", slider.Body.ToLowerInvariant());
    }

    [Trait("Req", "S2")]
    [Fact] // U-F18-02: the sheet cannot load anything
    public void U_F18_02_the_sheet_is_balanced_and_loads_nothing()
    {
        var css = ThemeCss.Build();
        Assert.Equal(css.Count(c => c == '{'), css.Count(c => c == '}'));
        foreach (var forbidden in new[] { "url(", "@import", "expression", "\\" }) Assert.DoesNotContain(forbidden, css, StringComparison.OrdinalIgnoreCase);
    }
}

// Canary (bridge.js internal no. 16): what the theme overrides must still exist in the pinned pdf.js (restored by build.ps1 restore).
public class PdfJsThemeCanaryTests
{
    [Trait("Req", "S6")]
    [Fact] // U-PJ-09
    public void U_PJ_09_every_overridden_variable_and_selector_exists_in_pdfjs()
    {
        var web = RepoPaths.Combine("artifacts", "web", "pdfjs", "web");
        Assert.True(File.Exists(Path.Combine(web, "viewer.css")), "run build.ps1 restore first");
        var css = File.ReadAllText(Path.Combine(web, "viewer.css"));
        foreach (var name in ThemeCss.Variables)
            Assert.True(Regex.IsMatch(css, Regex.Escape(name) + @"\s*:") || Regex.IsMatch(css, @"var\(\s*" + Regex.Escape(name) + @"(?![\w-])"),
                name + " is neither declared nor read by viewer.css");
        foreach (var selector in new[] { "#viewsManager", ".editToolbar", ".editorParamsSlider", ".annotationEditorLayer", ".textLayer", ".toolbarButton", ".menuContainer", "#secondaryToolbar", ".labeled", ".popupMenu", "#scaleSelect", ".horizontalToolbarSeparator" })
            Assert.Contains(selector, css, StringComparison.Ordinal);
        var script = File.ReadAllText(Path.Combine(web, "viewer.mjs"));
        Assert.Matches(@"""viewerCssTheme""\s*,\s*\{", script);
        Assert.Matches(@"switch\s*\(\s*AppOptions\.get\(""viewerCssTheme""\)\s*\)\s*\{\s*case 1:\s*mode = ""light"";[\s\S]{0,40}case 2:\s*mode = ""dark"";", script);
    }
}

public class GraphiteRendererTests
{
    // WinForms controls want an STA thread.
    internal static T Sta<T>(Func<T> work)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception e)
            {
                error = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw new InvalidOperationException("STA work failed", error);
        return result;
    }

    internal static void AssertNear(Color expected, Color actual, string what, int tolerance = 6) =>
        Assert.True(Math.Abs(expected.R - actual.R) <= tolerance && Math.Abs(expected.G - actual.G) <= tolerance && Math.Abs(expected.B - actual.B) <= tolerance,
            $"{what}: expected #{expected.R:x2}{expected.G:x2}{expected.B:x2}, got #{actual.R:x2}{actual.G:x2}{actual.B:x2}");

    [Trait("Req", "F18")]
    [Fact] // U-F18-04
    public void U_F18_04_toolbar_background_sign_button_and_hovered_item_use_the_tokens()
    {
        var samples = Sta(() =>
        {
            using var strip = new ToolStrip { Dock = DockStyle.None, Size = new Size(420, 30), Renderer = new GraphiteRenderer(), GripStyle = ToolStripGripStyle.Hidden };
            var plain = new ToolStripButton("Plain");
            var sign = new ToolStripSplitButton("Sign") { Name = "sign" };
            var hover = new ToolStripButton("Hover");
            strip.Items.AddRange([plain, sign, hover]);
            strip.CreateControl();
            _ = strip.Handle;
            strip.PerformLayout();
            hover.Select();
            using var bitmap = new Bitmap(strip.Width, strip.Height);
            strip.DrawToBitmap(bitmap, new Rectangle(Point.Empty, strip.Size));
            Color Top(ToolStripItem item) => bitmap.GetPixel(item.Bounds.Left + item.Bounds.Width / 2, item.Bounds.Top + 3);
            return (Background: bitmap.GetPixel(strip.Width - 8, 8), Sign: Top(sign), Hover: Top(hover));
        });
        AssertNear(Graphite.Bar, samples.Background, "toolbar background");
        AssertNear(Graphite.Accent, samples.Sign, "Sign button");
        AssertNear(Graphite.Hover, samples.Hover, "hovered item");
    }
}

// Accessibility of the theme. API: static bool Graphite.ShouldApply(bool highContrast)
// (false when Windows high contrast is on); ThemeCss.Build() wraps every rule in "@media (forced-colors: none)" (or the "not ... active" form);
// ThemeCss.Variables also lists --button-background-color-primary-hover and --button-background-color-primary-active (amber family);
// the sheet has a ".toolbarButton:focus-visible" rule with an outline in the Accent colour.
public class ThemeAccessibilityUnitTests
{
    static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    static double Ratio(Color a, Color b)
    {
        var (hi, lo) = (Math.Max(Luminance(a), Luminance(b)), Math.Min(Luminance(a), Luminance(b)));
        return (hi + 0.05) / (lo + 0.05);
    }

    static Color ParseHex(string hex) => ColorTranslator.FromHtml(hex.Trim());

    // The value the sheet gives to a variable.
    static string ValueOf(string name)
    {
        var m = Regex.Matches(ThemeCss.Build(), Regex.Escape(name) + @"\s*:\s*([^;}]+)");
        return Assert.Single(m).Groups[1].Value.Trim();
    }

    [Trait("Req", "F18")]
    [Fact] // Windows high contrast keeps pdf.js's own colours: the whole sheet sits in a media block that is off under forced colors
    public void U_F18_06_the_sheet_does_not_apply_under_forced_colors()
    {
        var css = ThemeCss.Build().Trim();
        var open = Regex.Match(css, @"^@media\s*(\(\s*forced-colors\s*:\s*none\s*\)|not\s*\(\s*forced-colors\s*:\s*active\s*\))\s*\{");
        Assert.True(open.Success, "the sheet must start with @media (forced-colors: none)");
        var depth = 1;
        var end = -1;
        for (var i = open.Length; i < css.Length && end < 0; i++)
        {
            if (css[i] == '{') depth++;
            else if (css[i] == '}' && --depth == 0) end = i;
        }
        Assert.True(end >= 0, "unbalanced braces");
        Assert.Equal("", css[(end + 1)..].Trim()); // nothing outside the block
    }

    [Trait("Req", "F18")]
    [Fact] // with Windows high contrast on, the host does not apply Graphite
    public void U_F18_07_graphite_is_not_applied_under_windows_high_contrast()
    {
        Assert.False(Graphite.ShouldApply(highContrast: true));
        Assert.True(Graphite.ShouldApply(highContrast: false));
    }

    [Trait("Req", "F18")]
    [Fact] // hover, edit-toolbar hover and toggled backgrounds are distinguishable from the bar (at least 1.3:1), and keyboard focus is visible
    public void U_F18_08_hover_states_and_focus_are_visible_in_the_pdfjs_toolbars()
    {
        foreach (var name in new[] { "--button-hover-color", "--toggled-btn-bg-color", "--editor-toolbar-hover-bg-color" })
        {
            var ratio = Ratio(ParseHex(ValueOf(name)), Graphite.PdfBar);
            Assert.True(ratio >= 1.3, $"{name} against PdfBar: {ratio:0.00}:1");
        }
        var focus = Assert.Single(ThemeCssTests.Rules(ThemeCss.Build()), r => r.Selector.Contains(".toolbarButton:focus-visible", StringComparison.Ordinal));
        Assert.Matches(@"outline[^;]*#e0a85c", focus.Body.ToLowerInvariant());
    }

    [Trait("Req", "F18")]
    [Theory] // the primary button states are amber, not the pdf.js cyan fallbacks
    [InlineData("--button-background-color-primary-hover")]
    [InlineData("--button-background-color-primary-active")]
    public void U_F18_09_primary_button_states_are_amber(string name)
    {
        var color = ParseHex(ValueOf(name));
        Assert.InRange(color.GetHue(), 25, 50);
        Assert.True(color.GetSaturation() > 0.4, "not saturated enough for the amber family");
        Assert.Contains(name, ThemeCss.Variables);
    }

    [Trait("Req", "F18")]
    [Fact] // painting a menu item without sub-items must not create a drop-down
    public void U_F18_10_painting_does_not_create_drop_downs()
    {
        var hasDropDown = GraphiteRendererTests.Sta(() =>
        {
            using var strip = new ToolStrip { Dock = DockStyle.None, Size = new Size(300, 30), Renderer = new GraphiteRenderer(), GripStyle = ToolStripGripStyle.Hidden };
            var item = new ToolStripMenuItem("Plain");
            strip.Items.Add(item);
            strip.CreateControl();
            _ = strip.Handle;
            strip.PerformLayout();
            using var bitmap = new Bitmap(strip.Width, strip.Height);
            strip.DrawToBitmap(bitmap, new Rectangle(Point.Empty, strip.Size));
            return item.HasDropDown;
        });
        Assert.False(hasDropDown);
    }

    [Trait("Req", "F18")]
    [Fact] // the overflow button is not drawn with the default gradient
    public void U_F18_11_the_overflow_button_background_is_the_bar_color()
    {
        var pixel = GraphiteRendererTests.Sta(() =>
        {
            using var strip = new ToolStrip { Dock = DockStyle.None, Size = new Size(70, 30), Renderer = new GraphiteRenderer(), GripStyle = ToolStripGripStyle.Hidden, CanOverflow = true };
            for (var i = 0; i < 6; i++) strip.Items.Add(new ToolStripButton("Button " + i));
            strip.CreateControl();
            _ = strip.Handle;
            strip.PerformLayout();
            Assert.True(strip.OverflowButton.Visible, "the strip must overflow for this test");
            using var bitmap = new Bitmap(strip.Width, strip.Height);
            strip.DrawToBitmap(bitmap, new Rectangle(Point.Empty, strip.Size));
            var b = strip.OverflowButton.Bounds;
            return bitmap.GetPixel(b.Left + 2, b.Top + 3);
        });
        GraphiteRendererTests.AssertNear(Graphite.Bar, pixel, "overflow button", tolerance: 3);
    }
}

// Menu design "Windows 11 without icons". API:
//   Graphite.MenuSurface (#2b2d31) and Graphite.MenuBorder (#3f4249), System.Drawing.Color properties.
//   VersoPdf.Theme.ClickThroughToolStrip : ToolStrip (public parameterless constructor) answering WM_MOUSEACTIVATE with MA_ACTIVATE;
//     the application's main toolbar must be an instance of it.
//   static void GraphiteRenderer.StyleDropDown(ToolStripDropDownMenu menu) : public; the application calls it on every drop-down menu.
//     4 px padding, items at least 30 px high (96 DPI, scaled by DeviceDpi), text at least 10 px from the inner left edge, no icon column,
//     DWMWA_WINDOW_CORNER_PREFERENCE (33) = DWMWCP_ROUND (2) on the drop-down window (applied now if the handle exists, else when created),
//     a gap of at least 22 px between the longest label and the shortcut column. GraphiteRenderer draws the rest.
public class GraphiteMenuTests
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessageW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    const uint WM_MOUSEACTIVATE = 0x21;
    const int MA_ACTIVATE = 1;

    [Trait("Req", "F18")]
    [Fact] // a click on the toolbar of an inactive window acts at once: MA_ACTIVATE, not MA_ACTIVATEANDEAT (2)
    public void ClickThrough_the_toolbar_answers_wm_mouseactivate_with_ma_activate()
    {
        var answer = GraphiteRendererTests.Sta(() =>
        {
            using var form = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
            using var strip = new ClickThroughToolStrip();
            strip.Items.Add(new ToolStripDropDownButton("File"));
            form.Controls.Add(strip);
            _ = form.Handle; // never shown, never active
            _ = strip.Handle;
            var lParam = (IntPtr)(1 | (0x201 << 16)); // HTCLIENT, WM_LBUTTONDOWN
            return (int)SendMessageW(strip.Handle, WM_MOUSEACTIVATE, form.Handle, lParam);
        });
        Assert.Equal(MA_ACTIVATE, answer);
    }

    // Draws a menu of: Open (shortcut), Save As (long shortcut), separator, Checked, Disabled, Selected; returns the bitmap and the item bounds.
    static (Bitmap Bitmap, Rectangle[] Bounds, int Dpi) Render()
    {
        var menu = new ToolStripDropDownMenu { Renderer = new GraphiteRenderer() };
        menu.Items.Add(new ToolStripMenuItem("Open...") { ShortcutKeyDisplayString = "Ctrl+O" });
        menu.Items.Add(new ToolStripMenuItem("Save As...") { ShortcutKeyDisplayString = "Ctrl+Shift+S" });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Checked") { Checked = true });
        menu.Items.Add(new ToolStripMenuItem("Disabled") { Enabled = false });
        var selected = new ToolStripMenuItem("Selected");
        menu.Items.Add(selected);
        GraphiteRenderer.StyleDropDown(menu);
        _ = menu.Handle;
        menu.PerformLayout();
        selected.Select();
        var bitmap = new Bitmap(menu.Width, menu.Height);
        menu.DrawToBitmap(bitmap, new Rectangle(Point.Empty, menu.Size));
        var bounds = menu.Items.Cast<ToolStripItem>().Select(i => i.Bounds).ToArray();
        var dpi = menu.DeviceDpi;
        menu.Dispose();
        return (bitmap, bounds, dpi);
    }

    // Indexes of the items: 0 Open, 1 Save As, 2 separator, 3 Checked, 4 Disabled, 5 Selected (hovered).
    static int Scale(int pixels, int dpi) => (int)Math.Round(pixels * dpi / 96.0);

    static bool Close(Color a, Color b, int tolerance) =>
        Math.Abs(a.R - b.R) <= tolerance && Math.Abs(a.G - b.G) <= tolerance && Math.Abs(a.B - b.B) <= tolerance;

    [Trait("Req", "F18")]
    [Fact] // surface, border, padding, item height
    public void Menu_surface_border_padding_and_item_height_follow_the_spec()
    {
        var (bitmap, bounds, dpi) = GraphiteRendererTests.Sta(() => Render());
        using (bitmap)
        {
            var (w, h) = (bitmap.Width, bitmap.Height);
            GraphiteRendererTests.AssertNear(Graphite.MenuSurface, bitmap.GetPixel(w / 2, Scale(2, dpi)), "menu surface", 3);
            GraphiteRendererTests.AssertNear(Graphite.MenuBorder, bitmap.GetPixel(w / 2, 0), "top border", 3);
            GraphiteRendererTests.AssertNear(Graphite.MenuBorder, bitmap.GetPixel(0, h / 2), "left border", 3);
            GraphiteRendererTests.AssertNear(Graphite.MenuBorder, bitmap.GetPixel(w - 1, h / 2), "right border", 3);
            GraphiteRendererTests.AssertNear(Graphite.MenuBorder, bitmap.GetPixel(w / 2, h - 1), "bottom border", 3);
            Assert.True(bounds[0].Top >= Scale(4, dpi), $"4 px padding above the first item: {bounds[0].Top}");
            Assert.True(bounds[^1].Bottom <= h - Scale(4, dpi), $"4 px padding below the last item: {bounds[^1].Bottom} of {h}");
            for (var i = 0; i < bounds.Length; i++)
                if (i != 2) Assert.True(bounds[i].Height >= Scale(30, dpi), $"item {i} is {bounds[i].Height} px high");
        }
    }

    [Trait("Req", "F18")]
    [Fact] // no icon column; the hovered item is a rounded rectangle inset from the edges
    public void Menu_has_no_image_column_and_the_selected_item_is_inset()
    {
        var (bitmap, bounds, dpi) = GraphiteRendererTests.Sta(() => Render());
        using (bitmap)
        {
            var w = bitmap.Width;
            var plain = bounds[4]; // Disabled: neither hovered nor checked
            GraphiteRendererTests.AssertNear(Graphite.MenuSurface, bitmap.GetPixel(Scale(6, dpi), plain.Top + plain.Height / 2), "column left of the text", 3);
            var selected = bounds[5];
            var y = selected.Top + selected.Height / 2;
            GraphiteRendererTests.AssertNear(Graphite.Hover, bitmap.GetPixel(w - Scale(8, dpi), y), "selected item", 3);
            GraphiteRendererTests.AssertNear(Graphite.MenuSurface, bitmap.GetPixel(2, y), "2 px from the left edge stays surface", 3);
            GraphiteRendererTests.AssertNear(Graphite.MenuSurface, bitmap.GetPixel(w - 3, y), "2 px from the right edge stays surface", 3);
        }
    }

    [Trait("Req", "F18")]
    [Fact] // separators: 1 px of the Hover value, inset from both edges
    public void Menu_separator_is_a_thin_inset_line()
    {
        var (bitmap, bounds, dpi) = GraphiteRendererTests.Sta(() => Render());
        using (bitmap)
        {
            var w = bitmap.Width;
            var s = bounds[2];
            var centre = s.Top + s.Height / 2;
            var rows = Enumerable.Range(centre - 1, 3).ToList();
            Assert.Contains(rows, y => Close(bitmap.GetPixel(w / 2, y), Graphite.Hover, 3));
            Assert.Equal(1, Enumerable.Range(s.Top, s.Height).Count(y => Close(bitmap.GetPixel(w / 2, y), Graphite.Hover, 3)));
            foreach (var y in rows)
            {
                GraphiteRendererTests.AssertNear(Graphite.MenuSurface, bitmap.GetPixel(Scale(6, dpi), y), "separator inset on the left", 3);
                GraphiteRendererTests.AssertNear(Graphite.MenuSurface, bitmap.GetPixel(w - Scale(6, dpi), y), "separator inset on the right", 3);
            }
        }
    }

    // Columns of an item band that hold text (a pixel far from the band background), as clusters separated by at least minGap columns.
    static List<(int From, int To)> InkClusters(Bitmap b, Rectangle band, Color background, int minGap)
    {
        var ink = new List<int>();
        for (var x = 2; x < b.Width - 2; x++)
        {
            for (var y = band.Top + 3; y < band.Bottom - 3; y++)
            {
                var p = b.GetPixel(x, y);
                if (Math.Abs(p.R - background.R) + Math.Abs(p.G - background.G) + Math.Abs(p.B - background.B) > 90)
                {
                    ink.Add(x);
                    break;
                }
            }
        }
        var clusters = new List<(int, int)>();
        foreach (var x in ink)
        {
            if (clusters.Count > 0 && x - clusters[^1].Item2 <= minGap) clusters[^1] = (clusters[^1].Item1, x);
            else clusters.Add((x, x));
        }
        return clusters;
    }

    static int Brightest(Bitmap b, Rectangle area)
    {
        var best = 0;
        for (var y = area.Top; y < area.Bottom; y++)
            for (var x = area.Left; x < area.Right; x++) best = Math.Max(best, b.GetPixel(x, y).R);
        return best;
    }

    [Trait("Req", "F18")]
    [Fact] // text starts at least 10 px in; the shortcut is right-aligned in Muted, at least 22 px from the label even for the longest one
    public void Menu_text_inset_and_label_to_shortcut_gap_follow_the_spec()
    {
        var (bitmap, bounds, dpi) = GraphiteRendererTests.Sta(() => Render());
        using (bitmap)
        {
            var w = bitmap.Width;
            foreach (var i in new[] { 0, 1 })
            {
                var clusters = InkClusters(bitmap, bounds[i], Graphite.MenuSurface, minGap: Scale(12, dpi));
                Assert.Equal(2, clusters.Count); // a label and a shortcut
                Assert.True(clusters[0].From >= Scale(10, dpi), $"item {i}: text starts at {clusters[0].From}");
                Assert.True(clusters[1].From - clusters[0].To >= Scale(22, dpi), $"item {i}: label to shortcut gap is {clusters[1].From - clusters[0].To} px");
                Assert.True(clusters[1].To >= w - Scale(40, dpi), $"item {i}: the shortcut is not right-aligned");
                var shortcut = new Rectangle(clusters[1].From, bounds[i].Top + 3, clusters[1].To - clusters[1].From + 1, bounds[i].Height - 6);
                Assert.InRange(Brightest(bitmap, shortcut), Graphite.Muted.R - 30, Graphite.Muted.R + 12);
                var label = new Rectangle(clusters[0].From, bounds[i].Top + 3, clusters[0].To - clusters[0].From + 1, bounds[i].Height - 6);
                Assert.True(Brightest(bitmap, label) > Graphite.Muted.R + 40, "the label is in the normal text colour");
            }
        }
    }

    [Trait("Req", "F18")]
    [Fact] // a check mark in Accent, only where the item is checked; disabled text in Muted
    public void Menu_check_and_disabled_text_use_the_tokens()
    {
        var (bitmap, bounds, dpi) = GraphiteRendererTests.Sta(() => Render());
        using (bitmap)
        {
            var w = bitmap.Width;
            var checkedItem = bounds[3];
            var column = new Rectangle(Scale(2, dpi), checkedItem.Top + 2, Scale(32, dpi), checkedItem.Height - 4);
            var accent = 0;
            for (var y = column.Top; y < column.Bottom; y++)
                for (var x = column.Left; x < column.Right; x++)
                    if (Close(bitmap.GetPixel(x, y), Graphite.Accent, 12)) accent++;
            Assert.True(accent >= 5, $"no Accent check mark ({accent} px)");

            var disabled = bounds[4];
            var text = new Rectangle(Scale(4, dpi), disabled.Top + 3, w - Scale(8, dpi), disabled.Height - 6);
            Assert.InRange(Brightest(bitmap, text), Graphite.Muted.R - 45, Graphite.Muted.R + 12);
        }
    }

    [Trait("Req", "F18")]
    [Theory] // Windows 11: the drop-down window has rounded corners (DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2)
    [InlineData(false)]
    [InlineData(true)]
    public void Menu_window_asks_dwm_for_rounded_corners(bool handleFirst)
    {
        if (Environment.OSVersion.Version.Build < 22000) Assert.Skip("DWM corner preference needs Windows 11");
        var (hr, value) = GraphiteRendererTests.Sta(() =>
        {
            using var menu = new ToolStripDropDownMenu { Renderer = new GraphiteRenderer() };
            menu.Items.Add("Item");
            if (handleFirst) _ = menu.Handle;
            GraphiteRenderer.StyleDropDown(menu);
            _ = menu.Handle;
            return (DwmGetWindowAttribute(menu.Handle, 33, out var v, sizeof(int)), v);
        });
        Assert.Equal(0, hr);
        Assert.Equal(2, value);
    }
}
