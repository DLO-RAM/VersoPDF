namespace VersoPdf.App;

// Files dropped from Explorer on a native control (toolbar, tab strip, empty window, panels over a document) open in tabs.
public static class FileDrops
{
    public static void Accept(Control control, Action<IReadOnlyList<string>> open)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(open);
        control.AllowDrop = true;
        control.DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        control.DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] files) open(files);
        };
    }

    // A control and everything inside it: WinForms does not pass a drop on a child to its parent.
    public static void AcceptTree(Control root, Action<IReadOnlyList<string>> open)
    {
        ArgumentNullException.ThrowIfNull(root);
        Accept(root, open);
        foreach (Control child in root.Controls) AcceptTree(child, open);
    }
}
