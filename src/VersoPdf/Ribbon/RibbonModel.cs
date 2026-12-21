using VersoPdf.Localization;

namespace VersoPdf.Ribbon;

// F29: what the ribbon asks of the window. Ids are those of RibbonCommands.
public interface IRibbonHost
{
    RibbonItemState StateOf(string id);
    void Run(string id);
    // The options of the tool in use (colours, sizes), or null.
    RibbonOptions? Options { get; }
    void SetColor(Color color);
    void SetSlider(string id, int value);
    // Two lines shown before the page commands (what they act on) and while marking areas to black out.
    (string Title, string Text) InfoOf(string id);
}

// Dimmed: refused now, but a click says why (the banners of F21).
public sealed record RibbonItemState(bool Enabled, bool On = false, bool Dimmed = false);

public sealed record RibbonSlider(string Id, string Label, int Min, int Max, int Value);

// Colors: the ones offered; one that is not among them is shown by the last button, which opens the colour dialog of Windows.
public sealed record RibbonOptions(string Tool, string Caption, IReadOnlyList<Color> Colors, bool AnyColor, Color Current, IReadOnlyList<RibbonSlider> Sliders, string? Toggle);

public sealed record RibbonCommand(string Id, string Icon, Func<string> Label, Func<string> Tip, Func<string>? Shortcut = null);

public sealed record RibbonGroupSpec(Func<string> Caption, params string[] Cells);

public sealed record RibbonTabSpec(string Id, Func<string> Label, params RibbonGroupSpec[] Groups);

// Every command of the window and the page, and where it is in the ribbon.
public static class RibbonCommands
{
    public const string RedactTab = "redact";
    public const string Home = "home";

    static readonly RibbonCommand[] s_all =
    [
        new("open", "open", () => Strings.RibbonOpen, () => Strings.RibbonOpenTip, () => Strings.ShortcutOpen),
        new("save", "save", () => Strings.RibbonSave, () => Strings.RibbonSaveTip, () => Strings.ShortcutSave),
        new("saveAs", "saveAs", () => Strings.RibbonSaveAs, () => Strings.RibbonSaveAsTip, () => Strings.ShortcutSaveAs),
        new("print", "print", () => Strings.RibbonPrint, () => Strings.RibbonPrintTip, () => Strings.ShortcutPrint),
        new("select", "select", () => Strings.RibbonSelect, () => Strings.RibbonSelectTip),
        new("hand", "hand", () => Strings.RibbonHand, () => Strings.RibbonHandTip),
        new("find", "find", () => Strings.RibbonFind, () => Strings.RibbonFindTip, () => Strings.ShortcutFind),
        new("highlight", "highlight", () => Strings.RibbonHighlight, () => Strings.RibbonHighlightTip),
        new("comment", "comment", () => Strings.RibbonComment, () => Strings.RibbonCommentTip),
        new("text", "text", () => Strings.RibbonText, () => Strings.RibbonTextTip),
        new("draw", "draw", () => Strings.RibbonDraw, () => Strings.RibbonDrawTip),
        new("image", "image", () => Strings.RibbonImage, () => Strings.RibbonImageTip),
        new("showAll", "eye", () => Strings.RibbonShowAll, () => Strings.RibbonShowAllTip),
        new("edit", "edit", () => Strings.RibbonEdit, () => Strings.RibbonEditTip, () => Strings.ShortcutEditText),
        new("ocr", "ocr", () => Strings.RibbonOcr, () => Strings.RibbonOcrTip),
        new("sign", "sign", () => Strings.RibbonSign, () => Strings.RibbonSignTip),
        new("signs", "signs", () => Strings.RibbonSigns, () => Strings.RibbonSignsTip),
        new("redact", "redact", () => Strings.RibbonRedact, () => Strings.RibbonRedactTip),
        new("password", "lock", () => Strings.RibbonPassword, () => Strings.RibbonPasswordTip),
        new("flatten", "flatten", () => Strings.RibbonFlatten, () => Strings.RibbonFlattenTip),
        new("redactSave", "save", () => Strings.ButtonRedactCopy, () => Strings.RibbonRedactSaveTip),
        new("redactStop", "x", () => Strings.ButtonRedactStop, () => Strings.RibbonRedactStopTip),
        new("insert", "insert", () => Strings.RibbonInsert, () => Strings.RibbonInsertTip),
        new("delete", "del", () => Strings.RibbonDelete, () => Strings.RibbonDeleteTip),
        new("turnLeft", "rotL", () => Strings.RibbonTurnLeft, () => Strings.RibbonTurnLeftTip),
        new("turnRight", "rotR", () => Strings.RibbonTurnRight, () => Strings.RibbonTurnRightTip),
        new("cut", "cut", () => Strings.RibbonCut, () => Strings.RibbonCutTip),
        new("copy", "copy", () => Strings.RibbonCopy, () => Strings.RibbonCopyTip),
        new("paste", "paste", () => Strings.RibbonPaste, () => Strings.RibbonPasteTip),
        new("extract", "export", () => Strings.RibbonExtract, () => Strings.RibbonExtractTip),
        new("combine", "combine", () => Strings.RibbonCombine, () => Strings.RibbonCombineTip),
        new("pages", "pages", () => Strings.RibbonPages, () => Strings.RibbonPagesTip),
        new("outline", "outline", () => Strings.RibbonOutline, () => Strings.RibbonOutlineTip),
        new("attachments", "attach", () => Strings.RibbonAttachments, () => Strings.RibbonAttachmentsTip),
        new("layers", "layers", () => Strings.RibbonLayers, () => Strings.RibbonLayersTip),
        new("continuous", "cont", () => Strings.RibbonContinuous, () => Strings.RibbonContinuousTip),
        new("single", "single", () => Strings.RibbonSingle, () => Strings.RibbonSingleTip),
        new("sideways", "horiz", () => Strings.RibbonSideways, () => Strings.RibbonSidewaysTip),
        new("grid", "wrap", () => Strings.RibbonGrid, () => Strings.RibbonGridTip),
        new("onePage", "one", () => Strings.RibbonOnePage, () => Strings.RibbonOnePageTip),
        new("twoPages", "odd", () => Strings.RibbonTwoPages, () => Strings.RibbonTwoPagesTip),
        new("twoCover", "even", () => Strings.RibbonTwoCover, () => Strings.RibbonTwoCoverTip),
        new("fitWidth", "fitW", () => Strings.RibbonFitWidth, () => Strings.RibbonFitWidthTip),
        new("fitPage", "fitP", () => Strings.RibbonFitPage, () => Strings.RibbonFitPageTip),
        new("viewLeft", "viewL", () => Strings.RibbonViewLeft, () => Strings.RibbonViewLeftTip),
        new("viewRight", "viewR", () => Strings.RibbonViewRight, () => Strings.RibbonViewRightTip),
        new("present", "present", () => Strings.RibbonPresent, () => Strings.RibbonPresentTip),
        new("undo", "undo", () => Strings.RibbonUndo, () => Strings.RibbonUndoTip, () => Strings.ShortcutUndo),
        new("redo", "redo", () => Strings.RibbonRedo, () => Strings.RibbonRedoTip, () => Strings.ShortcutRedo),
        new("properties", "info", () => Strings.RibbonProperties, () => Strings.RibbonPropertiesTip),
        new("closeTab", "x", () => Strings.RibbonCloseTab, () => Strings.RibbonCloseTabTip, () => Strings.ShortcutCloseTab),
        new("restoreSession", "check", () => Strings.MenuRestoreSession, () => Strings.RibbonRestoreSessionTip),
        new("register", "open", () => Strings.RegisterAsReader, () => Strings.RibbonRegisterTip),
        new("unregister", "x", () => Strings.UnregisterAsReader, () => Strings.RibbonUnregisterTip),
        new("reload", "rotR", () => Strings.RibbonReload, () => Strings.RibbonReloadTip, () => Strings.ShortcutReload), // F30
        new("clearRecent", "del", () => Strings.RibbonClearRecent, () => Strings.RibbonClearRecentTip),
        new("about", "info", () => Strings.MenuAbout, () => Strings.RibbonAboutTip),
        new("exit", "exit", () => Strings.RibbonExit, () => Strings.RibbonExitTip),
        new("firstPage", "first", () => Strings.RibbonFirstPage, () => Strings.RibbonFirstPageTip, () => Strings.ShortcutFirstPage),
        new("previousPage", "prev", () => Strings.RibbonPreviousPage, () => Strings.RibbonPreviousPageTip),
        new("nextPage", "next", () => Strings.RibbonNextPage, () => Strings.RibbonNextPageTip),
        new("lastPage", "last", () => Strings.RibbonLastPage, () => Strings.RibbonLastPageTip, () => Strings.ShortcutLastPage),
        new("zoomOut", "minus", () => Strings.RibbonZoomOut, () => Strings.RibbonZoomOutTip, () => Strings.ShortcutZoomOut),
        new("zoomIn", "plus", () => Strings.RibbonZoomIn, () => Strings.RibbonZoomInTip, () => Strings.ShortcutZoomIn),
    ];

    static readonly Dictionary<string, RibbonCommand> s_byId = s_all.ToDictionary(c => c.Id, StringComparer.Ordinal);

    // Cells: "*id" large; "!id" large, its label goes first when there is no room; "a b c" small ones, one above the other; "^id" the accent
    // button; "$sign" with the menu of the signatures; "#id" two lines of text (IRibbonHost.InfoOf); "@" the options of the tool in use.
    public static IReadOnlyList<RibbonTabSpec> Tabs { get; } =
    [
        new(Home, () => Strings.RibbonTabHome,
            new(() => Strings.RibbonGroupFile, "!open", "!save", "saveAs print"),
            new(() => Strings.RibbonGroupRead, "!select", "hand find"),
            new(() => Strings.RibbonGroupMark, "*highlight", "*comment", "!text", "!draw", "!image"),
            new(() => "", "@"),
            new(() => Strings.RibbonGroupEdit, "*edit"),
            new(() => Strings.RibbonGroupSign, "$sign")),
        new("comment", () => Strings.RibbonTabComment,
            new(() => Strings.RibbonGroupOnText, "*highlight", "*comment"),
            new(() => Strings.RibbonGroupOnPage, "*text", "*draw", "*image"),
            new(() => "", "@")),
        new("edit", () => Strings.RibbonTabEdit,
            new(() => Strings.RibbonGroupThisPage, "*edit", "*text", "*image"),
            new(() => Strings.RibbonGroupScans, "*ocr"),
            new(() => Strings.RibbonGroupPages, "!insert", "!turnLeft", "!turnRight"),
            new(() => "", "@")),
        new("pages", () => Strings.RibbonTabPages,
            new(() => "", "#pages"),
            new(() => Strings.RibbonGroupAddRemove, "*insert", "*delete"),
            new(() => Strings.RibbonGroupTurn, "!turnLeft", "!turnRight"),
            new(() => Strings.RibbonGroupMove, "cut copy paste"),
            new(() => Strings.RibbonGroupFiles, "*extract", "*combine")),
        new("protect", () => Strings.RibbonTabProtect,
            new(() => Strings.RibbonGroupSign, "$sign", "!signs"),
            new(() => Strings.RibbonGroupConfidential, "*redact", "*password"),
            new(() => Strings.RibbonGroupFinish, "*flatten")),
        new("view", () => Strings.RibbonTabView,
            new(() => Strings.RibbonGroupPanel, "!pages", "!outline", "attachments layers"),
            new(() => Strings.RibbonGroupScroll, "!continuous", "!single", "sideways grid"),
            new(() => Strings.RibbonGroupSpread, "onePage twoPages twoCover"),
            new(() => Strings.RibbonGroupZoom, "!fitWidth", "!fitPage"),
            new(() => Strings.RibbonGroupView, "viewLeft viewRight"),
            new(() => Strings.RibbonGroupScreen, "*present")),
        new(RedactTab, () => Strings.RibbonTabRedact,
            new(() => "", "#redact"),
            new(() => Strings.RibbonGroupCopy, "^redactSave"),
            new(() => Strings.RibbonGroupFinish, "*redactStop")),
    ];

    public static IReadOnlyList<RibbonCommand> All => s_all;

    public static RibbonCommand Get(string id) => s_byId[id];

    // The commands a cell names, without its mark.
    public static string[] IdsOf(string cell)
    {
        ArgumentNullException.ThrowIfNull(cell);
        return cell[0] is '@' or '#' ? [] : cell.TrimStart('*', '!', '^', '$').Split(' ');
    }

    // Where the search says a command is: its tab, the File menu for those of no tab.
    public static string PlaceOf(string id) =>
        Tabs.FirstOrDefault(t => t.Id is not (Home or RedactTab) && t.Groups.Any(g => g.Cells.Any(c => IdsOf(c).Contains(id))))?.Label()
        ?? (Tabs[0].Groups.Any(g => g.Cells.Any(c => IdsOf(c).Contains(id))) ? Tabs[0].Label() : Strings.RibbonFile);

    // Commands whose name, description or other names (RibbonSearchWords: "merge: combine; ...") have a word starting with each word typed.
    public static IReadOnlyList<RibbonCommand> Find(string typed)
    {
        ArgumentNullException.ThrowIfNull(typed);
        var words = Words(typed);
        if (words.Length == 0) return [];
        var others = Strings.RibbonSearchWords.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.Split(':', StringSplitOptions.TrimEntries)).Where(e => e.Length == 2).ToLookup(e => e[1], e => e[0], StringComparer.Ordinal);
        bool Has(string text, string word) => Words(text).Any(w => w.StartsWith(word, StringComparison.CurrentCultureIgnoreCase));
        int Rank(RibbonCommand c)
        {
            if (words.All(w => Has(c.Label(), w))) return 0;
            if (words.All(w => others[c.Id].Any(o => Has(o, w)))) return 1;
            return words.All(w => Has(c.Label() + " " + c.Tip() + " " + string.Join(' ', others[c.Id]), w)) ? 2 : 3;
        }
        return [.. s_all.Where(c => c.Id is not ("redactSave" or "redactStop")).Select(c => (Command: c, Rank: Rank(c))).Where(c => c.Rank < 3).OrderBy(c => c.Rank).Select(c => c.Command)];
    }

    static string[] Words(string text) => text.Split([' ', '(', ')', ',', '.', '…', '-', '\''], StringSplitOptions.RemoveEmptyEntries);
}
