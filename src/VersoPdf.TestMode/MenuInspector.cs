using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using VersoPdf.App;

namespace VersoPdf.TestMode;

// Test mode (F18): opens a drop-down menu the way a click does, measures it, optionally draws it (first item
// hovered) to a PNG, then closes it. The drop-down is fully transparent while open (Opacity 0): nothing appears on the desktop.
public static class MenuInspector
{
    // Runs on the UI thread. id: a menu drawn by GraphiteRenderer (F18), the Sign menu of the ribbon (sign).
    public static JsonObject Inspect(MainForm form, string id, string? path)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (id != "sign" || form.RibbonMenu(id) is not { Menu: ToolStripDropDownMenu dropDown } found) throw new FormatException("no menu " + id);
        dropDown.Opacity = 0;
        try
        {
            dropDown.Show(found.Owner, found.At);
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
                ["ownerDpi"] = found.Owner.DeviceDpi,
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
            dropDown.Close();
            dropDown.Opacity = 1;
        }
    }

    // F29: a menu of the ribbon, opened where a click opens it, transparent: its items in their places.
    public static JsonObject InspectRibbon(MainForm form, string id, string? path)
    {
        ArgumentNullException.ThrowIfNull(form);
        var found = form.RibbonMenu(id);
        var menu = found.Menu;
        menu.Opacity = 0;
        try
        {
            menu.Show(found.Owner, found.At);
            menu.PerformLayout();
            if (path is not null)
            {
                using var bitmap = new Bitmap(menu.Width, menu.Height);
                menu.DrawToBitmap(bitmap, new Rectangle(Point.Empty, menu.Size));
                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
            return new JsonObject
            {
                ["visible"] = menu.Visible,
                ["width"] = menu.Width,
                ["height"] = menu.Height,
                // What is left empty under the last item, logical pixels: more than an edge is a size taken for another screen.
                ["emptyBelow"] = (menu.Height - menu.Items.Cast<ToolStripItem>().Max(i => i.Bounds.Bottom)) * 96 / menu.DeviceDpi,
                ["items"] = new JsonArray([.. menu.Items.Cast<ToolStripItem>().Where(i => i is not ToolStripSeparator).Select(i => (JsonNode)new JsonObject
                {
                    ["id"] = i.Name,
                    ["text"] = i.Text,
                    ["enabled"] = i.Enabled,
                    ["inside"] = new Rectangle(Point.Empty, menu.Size).Contains(i.Bounds) && i.Height > 10,
                })]),
            };
        }
        finally
        {
            menu.Close();
            menu.Opacity = 1;
        }
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
}
