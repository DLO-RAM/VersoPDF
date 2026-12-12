using System.Text;

namespace VersoPdf.Theme;

// F18: the stylesheet bridge.js adopts after pdf.js's own, built from the Graphite tokens. Each variable is redefined
// on the selector pdf.js 6.5.438 declares it on (same specificity, later in the cascade), or on :root for the Firefox design
// tokens pdf.js reads with a fallback. Internal use no. 16: canaries U-PJ-09 and E-PJ-09.
public static class ThemeCss
{
    const string Root = ":root";
    const string ViewsManager = "#viewsManager";
    // pdf.js nests .editToolbar in this list; :is() gives the same specificity to both branches.
    const string EditToolbar = ":is(.annotationEditorLayer :is(.freeTextEditor, .inkEditor, .stampEditor, .highlightEditor, .signatureEditor), .textLayer) .editToolbar";

    static readonly (string Selector, string Name, Color Value)[] s_variables =
    [
        // pdf.js variables
        (Root, "--main-color", Graphite.Text),
        (Root, "--body-bg-color", Graphite.Canvas),
        (Root, "--toolbar-bg-color", Graphite.PdfBar),
        (Root, "--toolbar-border-color", Graphite.Separator),
        (Root, "--sidebar-toolbar-bg-color", Graphite.Side),
        (Root, "--sidebar-narrow-bg-color", Graphite.Side),
        (Root, "--button-hover-color", Graphite.Hover),
        (Root, "--toggled-btn-color", Graphite.Accent),
        (Root, "--toggled-btn-bg-color", Graphite.Hover),
        (Root, "--toggled-hover-active-btn-color", Graphite.TabActive),
        (Root, "--dropdown-btn-bg-color", Graphite.Field),
        (Root, "--separator-color", Graphite.Separator),
        (Root, "--field-color", Graphite.Text),
        (Root, "--field-bg-color", Graphite.Field),
        (Root, "--field-border-color", Graphite.FieldBorder),
        (Root, "--doorhanger-bg-color", Graphite.PdfBar),
        (Root, "--doorhanger-border-color", Graphite.Separator),
        (Root, "--doorhanger-hover-color", Graphite.TabActiveText),
        (Root, "--doorhanger-separator-color", Graphite.Separator),
        (Root, "--scrollbar-color", Graphite.FieldBorder),
        (Root, "--scrollbar-bg-color", Graphite.Canvas),
        (Root, "--progressBar-color", Graphite.Accent),
        (Root, "--progressBar-bg-color", Graphite.Side),
        (Root, "--toolbar-icon-bg-color", Graphite.PdfBarText),
        (Root, "--toolbar-icon-hover-bg-color", Graphite.TabActiveText),
        // Firefox design tokens, read by viewer.css with a fallback
        (Root, "--text-color", Graphite.Text),
        (Root, "--background-color-box", Graphite.Side),
        (Root, "--background-color-canvas", Graphite.Side),
        (Root, "--color-accent-primary", Graphite.Accent),
        (Root, "--focus-outline-color", Graphite.Accent),
        (Root, "--border-color-interactive", Graphite.FieldBorder),
        (Root, "--button-background-color", Graphite.Hover),
        (Root, "--button-background-color-hover", Graphite.TabActive),
        (Root, "--button-background-color-primary", Graphite.Accent),
        (Root, "--button-background-color-primary-hover", Graphite.AccentHover),
        (Root, "--button-background-color-primary-active", Graphite.AccentHover),
        (Root, "--button-text-color-primary", Graphite.AccentText),
        // declared on the side panel
        (ViewsManager, "--sidebar-bg-color", Graphite.Side),
        (ViewsManager, "--header-bg", Graphite.PdfBar),
        (ViewsManager, "--image-page-number-bg", Graphite.Hover),
        // declared on the floating toolbar of an annotation being edited
        (EditToolbar, "--editor-toolbar-bg-color", Graphite.PdfBar),
        (EditToolbar, "--editor-toolbar-fg-color", Graphite.Text),
        (EditToolbar, "--editor-toolbar-border-color", Graphite.FieldBorder),
        (EditToolbar, "--editor-toolbar-hover-bg-color", Graphite.Hover),
    ];

    // F21, F18: the page organiser's bars ("1 page deleted", "Uploading…"), drag placeholder and text, on the side
    // panel. A list of its own (U-F21-05); Variables stays the F18 list (U-F18-02).
    static readonly (string Selector, string Name, Color Value)[] s_pageVariables =
    [
        (ViewsManager, "--status-undo-bg", Graphite.MenuSurface),
        (ViewsManager, "--status-waiting-bg", Graphite.MenuSurface),
        (ViewsManager, "--image-dragging-placeholder-bg", Graphite.Hover),
        (ViewsManager, "--views-text-color", Graphite.Text),
    ];

    public static IReadOnlyList<string> Variables { get; } = [.. s_variables.Select(v => v.Name)];

    public static IReadOnlyList<string> PageOrganiserVariables { get; } = [.. s_pageVariables.Select(v => v.Name)];

    static string Css(Color color) => Graphite.ToCss(color);

    // The menus of pdf.js in the style of the application's drop-downs (F18): "»" (#secondaryToolbar, a doorhanger whose
    // arrow is hidden), the side panel's menus (.popupMenu) and the zoom list (#scaleSelect, a customizable select where Chromium
    // supports it). Plain properties, not variables: pdf.js's menu variables are shared with other panels.
    const string Shadow = "0 8px 24px rgb(0 0 0 / 0.45)";

    static readonly (string Selector, string[] Declarations)[] s_rules =
    [
        // The size and thickness sliders of the tool panels are native ranges: blue without this.
        (".editorParamsSlider", [$"accent-color: {Css(Graphite.Accent)}"]),
        // Keyboard focus on pdf.js's toolbar buttons, visible on the dark bar.
        (".toolbarButton:focus-visible", [$"outline: 2px solid {Css(Graphite.Accent)}", "outline-offset: -2px"]),
        ("#secondaryToolbar", [$"background-color: {Css(Graphite.MenuSurface)}", $"border: 1px solid {Css(Graphite.MenuBorder)}", "border-radius: 8px", $"box-shadow: {Shadow}", "padding: 4px"]),
        ("#secondaryToolbar::before, #secondaryToolbar::after", ["display: none"]),
        ("#secondaryToolbar .menuContainer", ["padding: 0"]),
        ("#secondaryToolbar .toolbarButton.labeled", ["min-height: 30px", "border-radius: 4px", "padding-inline-start: 12px"]),
        // An active choice is shown by its amber icon and text, as a checked entry; the grey background is the hover alone.
        ("#secondaryToolbar .toolbarButton.labeled.toggled:not(:hover, :focus-visible)", ["background-color: transparent"]),
        ("#secondaryToolbar .horizontalToolbarSeparator", [$"border-top-color: {Css(Graphite.Hover)}", "margin: 4px 8px", "width: auto"]),
        (".popupMenu", [$"background: {Css(Graphite.MenuSurface)}", $"border: 1px solid {Css(Graphite.MenuBorder)}", "border-radius: 8px", $"box-shadow: {Shadow}", "padding: 4px"]),
        (".popupMenu > button", ["height: auto", "min-height: 30px", "border-radius: 4px"]),
        (".popupMenu > button:not(:disabled):hover", [$"background: {Css(Graphite.Hover)}"]),
    ];

    // Chromium's customizable select (appearance: base-select): the list drawn as a menu; pdf.js keeps drawing the button's arrow.
    static readonly (string Selector, string[] Declarations)[] s_selectRules =
    [
        ("#scaleSelect, #scaleSelect::picker(select)", ["appearance: base-select"]),
        ("#scaleSelect", ["align-items: center"]),
        ("#scaleSelect::picker-icon", ["display: none"]),
        ("#scaleSelect::picker(select)", [$"background: {Css(Graphite.MenuSurface)}", $"color: {Css(Graphite.Text)}", $"border: 1px solid {Css(Graphite.MenuBorder)}", "border-radius: 8px", $"box-shadow: {Shadow}", "padding: 4px"]),
        ("#scaleSelect > option", ["background: transparent", "min-height: 30px", "padding-inline: 12px", "border-radius: 4px", "font: message-box", "font-size: 12px", "font-weight: normal"]),
        ("#scaleSelect > option:is(:hover, :focus-visible)", [$"background: {Css(Graphite.Hover)}", "outline: none"]),
        ("#scaleSelect > option::checkmark", [$"color: {Css(Graphite.Accent)}"]),
    ];

    // F23: the document scrollbar bridge.js shows in "page" scroll mode. Thumb as pdf.js's own scrollbar in the other
    // modes (--scrollbar-color), on a track one step lighter than the canvas so that the bar reads as one even when its thumb fills
    // it; lighter under the mouse and while dragged; the page bubble is a menu surface.
    static readonly (string Selector, string[] Declarations)[] s_documentScrollbarRules =
    [
        ("#versoDocBar", [$"background-color: {Css(Graphite.Side)}"]),
        ("#versoDocBarThumb", [$"background-color: {Css(Graphite.FieldBorder)}"]),
        ("#versoDocBarThumb:hover, #versoDocBarThumb[data-dragging]", [$"background-color: {Css(Graphite.Muted)}"]),
        ("#versoDocBarBubble", [$"background-color: {Css(Graphite.MenuSurface)}", $"color: {Css(Graphite.Text)}", $"border: 1px solid {Css(Graphite.MenuBorder)}", $"box-shadow: {Shadow}"]),
    ];

    static void Append(StringBuilder css, string selector, IEnumerable<string> declarations)
    {
        css.Append(selector).Append(" {\n");
        foreach (var declaration in declarations) css.Append("  ").Append(declaration).Append(";\n");
        css.Append("}\n");
    }

    // Colours, sizes and corners only (nothing that loads a resource). All inside @media (forced-colors: none): in Windows
    // high contrast, pdf.js's own forced-colors rules and system-colour fallbacks stay untouched (adopted sheets come last in the
    // cascade, and @media adds no priority).
    public static string Build()
    {
        var css = new StringBuilder("@media (forced-colors: none) {\n");
        foreach (var group in s_variables.Concat(s_pageVariables).GroupBy(v => v.Selector))
            Append(css, group.Key, group.Select(v => v.Name + ": " + Css(v.Value)));
        foreach (var (selector, declarations) in s_rules) Append(css, selector, declarations);
        foreach (var (selector, declarations) in s_documentScrollbarRules) Append(css, selector, declarations);
        css.Append("@supports (appearance: base-select) {\n");
        foreach (var (selector, declarations) in s_selectRules) Append(css, selector, declarations);
        css.Append("}\n");
        css.Append("}\n");
        return css.ToString();
    }
}
