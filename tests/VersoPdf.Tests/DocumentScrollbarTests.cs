using System.Drawing;
using System.Text.RegularExpressions;
using VersoPdf.Theme;
using Xunit;

namespace VersoPdf.Tests;

// F23: the document scrollbar of "page" scroll mode is drawn by bridge.js; its Graphite colours come from the host's sheet.
public class DocumentScrollbarThemeTests
{
    static string Hex(Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";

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

    // The value of a property in the one rule whose selector is exactly `selector`.
    static string ValueOf(string selector, string property)
    {
        var rule = Assert.Single(ThemeCssTests.Rules(ThemeCss.Build()), r => r.Selector == selector);
        var m = Regex.Matches(rule.Body, @"(?<![\w-])" + Regex.Escape(property) + @"\s*:\s*([^;}]+)");
        return Assert.Single(m).Groups[1].Value.Trim().ToLowerInvariant();
    }

    [Trait("Req", "F23")]
    [Fact] // U-F23-01
    public void U_F23_01_track_thumb_and_bubble_use_the_graphite_tokens()
    {
        Assert.Equal(Hex(Graphite.Side), ValueOf("#versoDocBar", "background-color"));
        Assert.Equal(Hex(Graphite.FieldBorder), ValueOf("#versoDocBarThumb", "background-color"));
        Assert.Equal(Hex(Graphite.Muted), ValueOf("#versoDocBarThumb:hover, #versoDocBarThumb[data-dragging]", "background-color"));
        Assert.Equal(Hex(Graphite.MenuSurface), ValueOf("#versoDocBarBubble", "background-color"));
        Assert.Equal(Hex(Graphite.Text), ValueOf("#versoDocBarBubble", "color"));
        Assert.Contains(Hex(Graphite.MenuBorder), ValueOf("#versoDocBarBubble", "border"), StringComparison.Ordinal);
    }

    [Trait("Req", "F23")]
    [Fact] // U-F23-02: WCAG 2.2 1.4.11 (a component against its surroundings, 3:1) and 1.4.3 (text, 4.5:1)
    public void U_F23_02_thumb_and_bubble_text_are_contrasted_enough()
    {
        var track = ColorTranslator.FromHtml(ValueOf("#versoDocBar", "background-color"));
        var thumb = ColorTranslator.FromHtml(ValueOf("#versoDocBarThumb", "background-color"));
        var active = ColorTranslator.FromHtml(ValueOf("#versoDocBarThumb:hover, #versoDocBarThumb[data-dragging]", "background-color"));
        var bubble = ColorTranslator.FromHtml(ValueOf("#versoDocBarBubble", "background-color"));
        var text = ColorTranslator.FromHtml(ValueOf("#versoDocBarBubble", "color"));
        Assert.True(Ratio(thumb, track) >= 3.0, $"thumb/track {Ratio(thumb, track):0.00}");
        Assert.True(Ratio(active, track) >= 3.0, $"active thumb/track {Ratio(active, track):0.00}");
        Assert.True(Ratio(thumb, Graphite.Canvas) >= 3.0, $"thumb/canvas {Ratio(thumb, Graphite.Canvas):0.00}");
        Assert.True(Ratio(text, bubble) >= 4.5, $"bubble text {Ratio(text, bubble):0.00}");
    }
}

// Canary (bridge.js internal no. 23): what bridge.js reproduces or relies on in the pinned pdf.js (restored by build.ps1 restore).
public class DocumentScrollbarCanaryTests
{
    [Trait("Req", "S6")]
    [Fact] // U-PJ-11
    public void U_PJ_11_the_page_label_rule_presentation_event_and_layout_still_exist_in_pdfjs()
    {
        var web = RepoPaths.Combine("artifacts", "web", "pdfjs", "web");
        Assert.True(File.Exists(Path.Combine(web, "viewer.mjs")), "run build.ps1 restore first");
        var script = File.ReadAllText(Path.Combine(web, "viewer.mjs"));
        var css = File.ReadAllText(Path.Combine(web, "viewer.css"));

        // _initializePageLabels: labels shown unless all standard ("1", "2"…) or all empty; disablePageLabels turns them off.
        Assert.Matches(@"async _initializePageLabels\(pdfDocument\) \{\s*const labels = await pdfDocument\.getPageLabels\(\);", script);
        Assert.Matches(@"if \(!labels \|\| AppOptions\.get\(""disablePageLabels""\)\) \{\s*return;", script);
        Assert.Matches(@"if \(label === \(i \+ 1\)\.toString\(\)\) \{\s*standardLabels\+\+;\s*\} else if \(label === """"\) \{\s*emptyLabels\+\+;\s*\} else \{\s*break;\s*\}", script);
        Assert.Matches(@"if \(standardLabels >= numLabels \|\| emptyLabels >= numLabels\) \{\s*return;\s*\}\s*const \{\s*pdfViewer,", script);
        Assert.Matches(@"dispatch\(""presentationmodechanged""", script);

        // Layout: the container sits under the toolbar (--toolbar-height) in #mainContainer, and presentation mode is a class on it.
        Assert.Matches(@"#viewerContainer \{\s*overflow: auto;\s*position: absolute;\s*inset: var\(--toolbar-height\) 0 0;", css);
        Assert.Matches(@"#mainContainer \{\s*position: absolute;", css);
        Assert.Contains("#viewerContainer.pdfPresentationMode", css, StringComparison.Ordinal);
    }
}
