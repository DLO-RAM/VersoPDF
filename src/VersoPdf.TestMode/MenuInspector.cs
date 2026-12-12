using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace VersoPdf.TestMode;

// Test mode (F18): opens a toolbar drop-down the way a click does (ShowDropDown), measures it, optionally draws it (first item
// hovered) to a PNG, then closes it. The drop-down is fully transparent while open (Opacity 0): nothing appears on the desktop.
public static class MenuInspector
{
    // Runs on the UI thread. id: the toolbar item's Name (file, sign, tools).
    public static JsonObject Inspect(Form form, string id, string? path)
    {
        ArgumentNullException.ThrowIfNull(form);
        var toolbar = form.Controls.OfType<ToolStrip>().FirstOrDefault(s => s.Items.ContainsKey(id)) ?? throw new FormatException("no toolbar item " + id);
        if (toolbar.Items[id] is not ToolStripDropDownItem item) throw new FormatException(id + " has no drop-down");
        var dropDown = item.DropDown;
        dropDown.Opacity = 0;
        try
        {
            item.ShowDropDown();
            dropDown.PerformLayout();
            var hr = DwmGetWindowAttribute(dropDown.Handle, 33, out var corner, sizeof(int));
            var items = new JsonArray();
            foreach (ToolStripItem i in dropDown.Items)
            {
                items.Add((JsonNode)new JsonObject
                {
                    ["text"] = i.Text,
                    ["name"] = i.Name,
                    ["checked"] = i is ToolStripMenuItem { Checked: true },
                    ["enabled"] = i.Enabled,
                    ["separator"] = i is ToolStripSeparator,
                    ["x"] = i.Bounds.X,
                    ["y"] = i.Bounds.Y,
                    ["width"] = i.Bounds.Width,
                    ["height"] = i.Bounds.Height,
                });
            }
            if (path is not null)
            {
                dropDown.Items.OfType<ToolStripMenuItem>().FirstOrDefault(i => i.Enabled)?.Select();
                using var bitmap = new Bitmap(dropDown.Width, dropDown.Height);
                dropDown.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dropDown.Size));
                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
            return new JsonObject
            {
                ["visible"] = dropDown.Visible,
                ["deviceDpi"] = dropDown.DeviceDpi,
                ["ownerDpi"] = toolbar.DeviceDpi,
                ["width"] = dropDown.Width,
                ["height"] = dropDown.Height,
                // From the top edge to the first item, device pixels (border included).
                ["padding"] = dropDown.Items.Count > 0 ? dropDown.Items[0].Bounds.Top : 0,
                ["renderer"] = dropDown.Renderer.GetType().Name,
                ["cornerHr"] = hr,
                ["corner"] = corner,
                ["items"] = items,
            };
        }
        finally
        {
            item.HideDropDown();
            dropDown.Opacity = 1;
        }
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
}
