using VersoPdf.Documents;
using VersoPdf.Flatten;
using VersoPdf.Localization;
using VersoPdf.Registration;
using VersoPdf.Resilience;
using VersoPdf.Signatures;
using VersoPdf.Theme;

namespace VersoPdf.App;

// Flatten (F6), signature images (F7), registration as PDF reader (F10).
public sealed partial class MainForm
{
    SignatureStore? _signatureStore;
    FlattenService? _flattenService;
    IReadOnlyList<SignatureImage> _signatureList = [];
    ToolStripItem? _signButton;
    ToolStripItem? _flattenButton;

    // Production: signatures under Product.RoamingDataDir; test mode: inside its data root.
    SignatureStore Signatures => _signatureStore ??= _options.TestMode is null
        ? new SignatureStore(Path.Combine(Product.RoamingDataDir, "signatures"), new ShellRecycleBin(RecycleOwner))
        : new SignatureStore(Path.Combine(_options.DataRoot, "signatures"), _options.TestMode.RecycleBin);

    // The owner of Windows' warning before a permanent deletion: the active window (the Manage signatures dialog).
    IntPtr RecycleOwner() => ActiveForm is { IsHandleCreated: true } active ? active.Handle : IsHandleCreated ? Handle : IntPtr.Zero;

    string TempRoot => Path.Combine(_options.DataRoot, "tmp");

    // <app>\qpdf\qpdf.exe; test mode may point elsewhere (--qpdf-dir, E-F14-04).
    string QpdfExe => _options.TestMode?.QpdfDirectory is { } dir ? Path.Combine(dir, "qpdf.exe") : QpdfRunner.DefaultPath(AppContext.BaseDirectory);

    DocumentCleaner? _cleaner;

    DocumentCleaner Cleaner => _cleaner ??= new DocumentCleaner(new QpdfRunner(QpdfExe, QpdfRunner.DefaultTimeout, QpdfRunner.DefaultMemoryLimit), TempRoot);

    public IReadOnlyList<string> SignatureNames => Signatures.List().Select(s => s.DisplayName).ToList();

    // Test mode (F19): every signature, its label, and whether it is the effective default.
    public IReadOnlyList<(string File, string Label, bool IsDefault)> SignatureItems()
    {
        var list = Signatures.List();
        var effective = SignatureMenu.EffectiveDefault(list, _settings.LoadDefaultSignature());
        return [.. list.Select(s => (s.DisplayName, s.Label, s.Id == effective?.Id))];
    }

    // Test mode (F19): how many times the Sign button opened its menu instead of inserting.
    public int SignMenuOpens { get; private set; }

    // The list reads the first bytes of each file, off the UI thread; the menu shows the last list and refreshes it.
    async Task RefreshSignaturesAsync()
    {
        _signatureList = await Task.Run(Signatures.List).ConfigureAwait(true);
        _savedDefaultSignature = _settings.LoadDefaultSignature();
        UpdateSignButton();
    }

    // F19: the default signature as saved in settings.json (read with the list).
    string? _savedDefaultSignature;

    ToolStripMenuItem? _restoreSessionItem;

    void BuildToolButtons()
    {
        var sign = new ToolStripSplitButton(Strings.ToolbarSign) { Name = GraphiteRenderer.PrimaryItemName, ToolTipText = Strings.ToolbarSignTooltip };
        _signButton = sign;
        sign.ButtonClick += (_, _) => Ui.Run(SignButtonAsync);
        sign.DropDownOpening += (_, _) =>
        {
            FillSignMenu();
            Ui.Run(RefreshSignaturesAsync);
        };
        sign.DropDownItems.Add(Strings.SignatureAdd); // replaced when opened; makes the arrow usable
        var flatten = new ToolStripButton(Strings.ToolbarFlatten) { Name = "flatten", ToolTipText = Strings.ToolbarFlattenTooltip };
        _flattenButton = flatten;
        flatten.Click += (_, _) => FlattenActive();
        var tools = new ToolStripDropDownButton(Strings.ToolbarTools) { Name = "tools" };
        // F20: first item, checked by default.
        _restoreSessionItem = new ToolStripMenuItem(Strings.MenuRestoreSession) { Name = RestoreSessionId, Checked = _restoreSession };
        _restoreSessionItem.Click += (_, _) => SetRestoreSession(!_restoreSession);
        tools.DropDownItems.Add(_restoreSessionItem);
        tools.DropDownItems.Add(new ToolStripSeparator());
        tools.DropDownItems.Add(new ToolStripMenuItem(Strings.RegisterAsReader, null, (_, _) => RegisterAssociations(register: true)) { Name = "register" });
        tools.DropDownItems.Add(new ToolStripMenuItem(Strings.UnregisterAsReader, null, (_, _) => RegisterAssociations(register: false)) { Name = "unregister" });
        tools.DropDownItems.Add(new ToolStripSeparator());
        tools.DropDownItems.Add(new ToolStripMenuItem(Strings.MenuAbout, null, (_, _) => ShowAbout()) { Name = AboutId });
        _toolsMenu = tools;
        _toolbar.Items.AddRange([sign, flatten, tools]);
        StyleMenus(sign, tools);
        Ui.Run(RefreshSignaturesAsync);
        _ = Task.Run(() => FlattenService.DeleteOldFolders(TempRoot));
    }

    ToolStripDropDownButton? _toolsMenu;

    const string AboutId = "about";

    // F22: built on click only; the version of the WebView2 runtime was cached at startup.
    void ShowAbout() => _options.Prompt.ShowAbout(this, AboutInfo.Current());

    // F19: the effective default is inserted in one click; none: the message; several without a default: the menu.
    // The list is read again first (files renamed or removed outside the application).
    async Task SignButtonAsync()
    {
        await RefreshSignaturesAsync().ConfigureAwait(true);
        if (_signButton is not ToolStripSplitButton sign || !sign.Enabled) return;
        if (SignatureMenu.EffectiveDefault(_signatureList, _savedDefaultSignature) is { } image)
            InsertSignature(image.Id);
        else if (_signatureList.Count == 0)
            _options.Prompt.ShowInfo(this, "noSignatures", Strings.NoSignatures);
        else
        {
            SignMenuOpens++;
            if (!HiddenTestWindow) sign.ShowDropDown(); // the hidden test window never shows a menu (like Alt+F)
        }
    }

    // One item per signature (label; a click inserts that one), the effective default checked; then Add and Manage.
    void FillSignMenu()
    {
        if (_signButton is not ToolStripSplitButton sign) return;
        var old = sign.DropDownItems.Cast<ToolStripItem>().ToList();
        sign.DropDownItems.Clear();
        foreach (var item in old) item.Dispose();
        var effective = SignatureMenu.EffectiveDefault(_signatureList, _savedDefaultSignature);
        var canInsert = _active >= 0 && !_tabs[_active].PagesChangesUnsaved && !_tabs[_active].PagesBusy;
        for (var i = 0; i < _signatureList.Count; i++)
        {
            var s = _signatureList[i];
            var text = DisplayText.Sanitize(s.Label).Replace("&", "&&", StringComparison.Ordinal);
            var item = new ToolStripMenuItem(text)
            {
                Name = "signature:" + i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Checked = s.Id == effective?.Id,
                Enabled = canInsert,
            };
            item.Click += (_, _) => InsertSignature(s.Id);
            sign.DropDownItems.Add(item);
        }
        if (_signatureList.Count > 0) sign.DropDownItems.Add(new ToolStripSeparator());
        sign.DropDownItems.Add(new ToolStripMenuItem(Strings.SignatureAdd, null, (_, _) => AddSignature()) { Name = "add" });
        sign.DropDownItems.Add(new ToolStripMenuItem(Strings.MenuManageSignatures, null, (_, _) => ManageSignatures()) { Name = "manage" });
    }

    // Test mode: a click on an item of the Sign menu (signature:<i>, add, manage), the list read first. False when absent or disabled.
    public bool ClickSignMenu(string id)
    {
        _signatureList = Signatures.List();
        _savedDefaultSignature = _settings.LoadDefaultSignature();
        FillSignMenu();
        if (_signButton is not ToolStripSplitButton sign || sign.DropDownItems[id] is not { Enabled: true } item) return false;
        item.PerformClick();
        return true;
    }

    // Test mode: a click on the main part of Sign.
    public void ClickSignButton()
    {
        if (_signButton is ToolStripSplitButton { Enabled: true }) Ui.Run(SignButtonAsync);
    }

    string SignTooltip() =>
        SignatureMenu.EffectiveDefault(_signatureList, _savedDefaultSignature) is { } image
            ? Strings.Format(Strings.ToolbarSignDefaultTooltip, DisplayText.Sanitize(image.Label))
            : Strings.ToolbarSignTooltip;

    // F19: the "Manage signatures" dialog (IUserPrompt: the real dialog, or the test prompt).
    public void ManageSignatures()
    {
        var manager = new SignatureManager(Signatures, _settings, _options.Prompt, AddSignature, OpenSignaturesFolder);
        manager.Refresh();
        _options.Prompt.ManageSignatures(this, manager);
        Ui.Run(RefreshSignaturesAsync);
    }

    // The Explorer on the signatures folder (created if missing); the test launcher records it.
    void OpenSignaturesFolder()
    {
        try
        {
            Directory.CreateDirectory(Signatures.Directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("signatures folder", e);
            return;
        }
        (_options.TestMode?.ExternalLauncher ?? new Web.ShellLauncher()).Open(Signatures.Directory);
    }

    void AttachTools(DocumentTab tab)
    {
        tab.Server.SignatureResolver = id => Signatures.TryGet(id) is { } d ? (d.Bytes, d.ContentType) : null;
        tab.SignatureFailed = () => _options.Prompt.ShowInfo(this, "signatureFailed", Strings.SignatureFailed);
    }

    // Attachments: saved only as documents and images (allowlist), never under a name Windows could run or unpack.
    static readonly string[] s_safeAttachment = [".pdf", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".webp", ".txt", ".csv", ".rtf",
        ".docx", ".xlsx", ".pptx", ".odt", ".ods", ".odp"];

    string? AttachmentTarget(string name)
    {
        static bool Safe(string n) => s_safeAttachment.Contains(Path.GetExtension(n.TrimEnd(' ', '.')), StringComparer.OrdinalIgnoreCase);
        var path = Safe(name) ? _options.Prompt.AskSaveAttachment(this, FileDialogs.Attachment(name)) : null;
        if (!Safe(name) || path is not null && !Safe(path))
        {
            _options.Prompt.ShowInfo(this, "attachmentRefused", Strings.Format(Strings.AttachmentRefused, DisplayText.Sanitize(name), Product.Name));
            return null;
        }
        return path;
    }

    public void AddSignature()
    {
        if (_options.Prompt.AskOpenFile(this, FileDialogs.SignatureImage()) is not { } path) return;
        if (Signatures.Import(path) is null) _options.Prompt.ShowInfo(this, "signatureRejected", Strings.SignatureRejected);
        Ui.Run(RefreshSignaturesAsync);
    }

    // Test mode: by position in the list.
    public void InsertSignature(int index)
    {
        var list = Signatures.List();
        if (list.Count == 0)
            _options.Prompt.ShowInfo(this, "noSignatures", Strings.NoSignatures);
        else if (index >= 0 && index < list.Count) InsertSignature(list[index].Id);
    }

    // Default size computed here (SignatureSize.Default, from the image header); the page places and sizes it.
    void InsertSignature(string id)
    {
        if (_active < 0) return;
        var pixels = Signatures.TryGet(id) is { } d ? SignatureSize.Of(d.Bytes) : null;
        if (pixels is not { } px || !_tabs[_active].InsertSignature("/signature/" + id, SignatureSize.Default(px.Width, px.Height)))
            _options.Prompt.ShowInfo(this, "signatureFailed", Strings.SignatureFailed);
    }

    public void FlattenActive()
    {
        if (_active >= 0)
        {
            var tab = _tabs[_active];
            Ui.Run(() => RunExclusiveAsync(tab, () => FlattenAsync(tab, openCopy: false)));
        }
    }

    // What the user sees (the page's current bytes, unsaved changes included; F21: pages in the order shown, rewritten by qpdf from
    // the base), never the file on disk. An export: the tab keeps its document and its modified state; the original and the files
    // open in tabs are never written. openCopy (from the pagesLocked banner): the flattened copy then opens in a new tab.
    async Task<bool> FlattenAsync(DocumentTab tab, bool openCopy)
    {
        if (await AskSaveTargetAsync(tab, flatten: true).ConfigureAwait(true) is not { Path: var target }) return false;
        var order = await tab.RequestPageOrderAsync("flatten").ConfigureAwait(true);
        if (!IsOpen(tab)) return false;
        tab.ReleasePagesBusy(); // the tab is unchanged by flattening: the page is free once the list (or the answer) is here (F21)
        byte[] bytes;
        if (order.Pages is { } pages)
        {
            var reordered = await Pages.Reorder(tab.Base, pages).ConfigureAwait(true);
            if (!IsOpen(tab)) return false;
            if (reordered.Status == PagesStatus.Ok && reordered.Detail is { } warning) Log.Write("flatten pages: " + Log.ForLog(warning));
            if (reordered.Status == PagesStatus.Ok && reordered.Repaired) tab.ShowRepairedNotice();
            if (reordered.Status != PagesStatus.Ok || reordered.Bytes is null)
            {
                Log.Write($"flatten pages: {reordered.Status} {Log.ForLog(reordered.Detail ?? "")}");
                FlattenError("Failed", Strings.FlattenFailed);
                return false;
            }
            bytes = reordered.Bytes;
        }
        else if (order.Failure != "notAltered")
        {
            PageOrderError(tab, order.Failure, "flatten");
            return false;
        }
        else
        {
            var data = await tab.RequestBytesAsync().ConfigureAwait(true);
            if (!IsOpen(tab)) return false;
            tab.CompleteSave(data, success: false, null); // the page keeps its changes as unsaved
            if (data.Bytes is null)
            {
                Log.Write($"flatten not started: {data.Failure}");
                // Closed, reloaded or busy (another request of the tab): not a failure to report.
                if (data.Failure is not ("closed" or "reloaded" or "busy")) FlattenError("Failed", Strings.FlattenFailed);
                return false;
            }
            bytes = data.Bytes;
        }
        FlattenService.DeleteOldFolders(TempRoot);
        _flattenService ??= new FlattenService(QpdfExe, TempRoot);
        var (status, flat, detail) = await _flattenService.RunAsync(bytes, text => IsOpen(tab) && _options.Prompt.ConfirmContinue(this, "flattenWarning", text)).ConfigureAwait(true);
        if (detail is not null) Log.Write("flatten: " + Log.ForLog(detail));
        if (!IsOpen(tab)) return false; // nothing written for a tab closed meanwhile, or a window that is closing
        if (status == FlattenStatus.PasswordProtected)
            FlattenError("PasswordProtected", Strings.FlattenPasswordProtected);
        else if (status == FlattenStatus.Failed) FlattenError("Failed", Strings.FlattenFailed);
        if (flat is null) return false;
        var write = Task.Run(() => _writer.Save(target, flat, flat.Length, reference: null));
        TrackWrite(write); // the exit waits for the disk write itself (the flatten task needs the UI thread to finish)
        var result = await write.ConfigureAwait(true);
        Log.Write($"flatten {result.Outcome}: {Path.GetFileName(target)}");
        if (result.Outcome != WriteOutcome.Success)
            SaveError(result.Outcome, SaveErrorText(result, Path.GetFileName(target)));
        else if (openCopy)
            BeginInvoke(() => Ui.Run(() => OpenFilesAsync([target]))); // after this exclusive section: the new tab is another document
        return false;
    }

    void FlattenError(string code, string text) => _options.Prompt.ShowInfo(this, "flattenError", text, code);

    // HKCU only, no administrator rights. Test mode writes only under a --registry-root inside Product.TestRegistryRoot.
    public void RegisterAssociations(bool register = true)
    {
        var root = _options.TestMode is null ? "" : _options.TestMode.RegistryRoot;
        if (root is null || Environment.ProcessPath is not { } exe)
        {
            Log.Write("registration refused: test mode without a valid registry root");
            _options.Prompt.ShowInfo(this, "registrationRefused", Strings.RegistrationFailed, "RegistryRoot");
            return;
        }
        try
        {
            var association = new FileAssociation(new RegistryWriter(root), exe);
            if (register)
                association.Register();
            else
                association.Unregister();
            if (!register)
                _options.Prompt.ShowInfo(this, "registration", Strings.Unregistered);
            else if (_options.Prompt.ConfirmContinue(this, "registration", Strings.Registered, Strings.OpenWindowsSettings))
                (_options.TestMode?.ExternalLauncher ?? new Web.ShellLauncher()).Open("ms-settings:defaultapps"); // the default reader stays the user's choice
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Log.Error("registration", e);
            ShowError(Strings.RegistrationFailed);
        }
    }
}