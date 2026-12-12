namespace VersoPdf.Windowing;

// Physical pixels in virtual-screen coordinates (F9).
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public long IntersectionArea(PixelRect o)
    {
        long w = Math.Min(Right, o.Right) - Math.Max(X, o.X), h = Math.Min(Bottom, o.Bottom) - Math.Max(Y, o.Y);
        return w > 0 && h > 0 ? w * h : 0;
    }
}

public sealed record ScreenInfo(string Device, PixelRect Bounds, PixelRect WorkArea, int Dpi, bool Primary);

// What settings.json keeps: normal (restore) bounds, DPI of their monitor, maximized flag. Never a minimized state.
public sealed record SavedPlacement(PixelRect Bounds, int Dpi, bool Maximized, string? Monitor);

public sealed record Placement(PixelRect Bounds, bool Maximized);

public enum WindowStateKind { Normal, Minimized, Maximized }

// Pure restoration rules (F9, U-WP-*): the result is always reachable on a present screen.
public static class WindowPlacement
{
    public const int TitleBarHeight = 32;
    public const int MinTitleBarWidth = 120;
    const double DefaultFraction = 0.7;

    public static Placement Fix(SavedPlacement? saved, IReadOnlyList<ScreenInfo> screens)
    {
        ArgumentNullException.ThrowIfNull(screens);
        if (screens.Count == 0) return new Placement(saved?.Bounds ?? new PixelRect(0, 0, 1024, 768), false);
        var primary = screens.FirstOrDefault(s => s.Primary) ?? screens[0];
        if (saved is null)
        {
            var w = (int)Math.Round(primary.WorkArea.Width * DefaultFraction);
            var h = (int)Math.Round(primary.WorkArea.Height * DefaultFraction);
            return new Placement(CenterIn(w, h, primary.WorkArea), false);
        }

        // Target screen: the one holding most of the saved rectangle, else the named monitor, else the nearest one.
        var b = saved.Bounds;
        var target = screens.MaxBy(s => s.Bounds.IntersectionArea(b)) is { } best && best.Bounds.IntersectionArea(b) > 0 ? best
            : screens.FirstOrDefault(s => s.Device == saved.Monitor) ?? screens.MinBy(s => Distance(s.Bounds, b))!;

        // Size follows the DPI change; the position stays in physical coordinates (F9).
        var scale = saved.Dpi > 0 ? (double)target.Dpi / saved.Dpi : 1;
        var width = Math.Min((int)Math.Round(b.Width * scale), target.WorkArea.Width);
        var height = Math.Min((int)Math.Round(b.Height * scale), target.WorkArea.Height);
        var rect = new PixelRect(b.X, b.Y, width, height);
        var monitorGone = saved.Monitor is not null && screens.All(s => s.Device != saved.Monitor);
        if (!TitleBarVisible(rect, screens))
            rect = CenterIn(width, height, target.WorkArea);
        else if (monitorGone || !screens.Any(s => Inside(rect, s.WorkArea))) rect = MoveInto(rect, target.WorkArea);
        return new Placement(rect, saved.Maximized);
    }

    public static SavedPlacement CaptureForSave(WindowStateKind state, PixelRect restoreBounds, ScreenInfo screen)
    {
        ArgumentNullException.ThrowIfNull(screen);
        return new SavedPlacement(restoreBounds, screen.Dpi, state == WindowStateKind.Maximized, screen.Device);
    }

    // The screen a rectangle mostly lies on (primary when it lies on none).
    public static ScreenInfo ScreenOf(PixelRect rect, IReadOnlyList<ScreenInfo> screens)
    {
        ArgumentNullException.ThrowIfNull(screens);
        var best = screens.MaxBy(s => s.Bounds.IntersectionArea(rect));
        return best is not null && best.Bounds.IntersectionArea(rect) > 0 ? best : screens.FirstOrDefault(s => s.Primary) ?? screens[0];
    }

    static bool TitleBarVisible(PixelRect r, IReadOnlyList<ScreenInfo> screens)
    {
        var need = Math.Min(MinTitleBarWidth, r.Width);
        return screens.Any(s =>
            Math.Min(r.Right, s.WorkArea.Right) - Math.Max(r.X, s.WorkArea.X) >= need
            && Math.Min(r.Y + TitleBarHeight, s.WorkArea.Bottom) - Math.Max(r.Y, s.WorkArea.Y) >= TitleBarHeight);
    }

    static bool Inside(PixelRect r, PixelRect area) => r.X >= area.X && r.Y >= area.Y && r.Right <= area.Right && r.Bottom <= area.Bottom;

    // Smallest move that puts the whole rectangle inside the area (its size already fits).
    static PixelRect MoveInto(PixelRect r, PixelRect area) =>
        r with { X = Math.Clamp(r.X, area.X, area.Right - r.Width), Y = Math.Clamp(r.Y, area.Y, area.Bottom - r.Height) };

    static PixelRect CenterIn(int w, int h, PixelRect area) =>
        new(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);

    static double Distance(PixelRect a, PixelRect b)
    {
        double dx = Math.Max(0, Math.Max(a.X - b.Right, b.X - a.Right)), dy = Math.Max(0, Math.Max(a.Y - b.Bottom, b.Y - a.Bottom));
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
