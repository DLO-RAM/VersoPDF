using System.Text.Json;
using VersoPdf.Windowing;
using Xunit;

namespace VersoPdf.Tests;

// U-WP-01..10. Requirement: F9 (position/size per PC, always back on a visible screen, never a minimized state).
public class WindowPlacementTests
{
    static ScreenInfo Primary(int dpi = 96) => new(@"\\.\DISPLAY1", new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), dpi, true);
    static ScreenInfo Left() => new(@"\\.\DISPLAY2", new(-1920, 0, 1920, 1080), new(-1920, 0, 1920, 1040), 96, false);
    static ScreenInfo Right144() => new(@"\\.\DISPLAY3", new(1920, 0, 2560, 1440), new(1920, 0, 2560, 1400), 144, false);
    static SavedPlacement Saved(int x, int y, int w, int h, int dpi = 96, bool max = false, string? monitor = null) => new(new(x, y, w, h), dpi, max, monitor);

    // The title bar band (F9: 32 px high, at least 120 px wide) must lie inside some work area.
    static void AssertTitleBarVisible(PixelRect b, params ScreenInfo[] screens)
    {
        var need = Math.Min(WindowPlacement.MinTitleBarWidth, b.Width);
        Assert.Contains(screens, s =>
        {
            var w = Math.Min(b.Right, s.WorkArea.Right) - Math.Max(b.X, s.WorkArea.X);
            var h = Math.Min(b.Y + WindowPlacement.TitleBarHeight, s.WorkArea.Bottom) - Math.Max(b.Y, s.WorkArea.Y);
            return w >= need && h >= WindowPlacement.TitleBarHeight;
        });
    }

    static void AssertInside(PixelRect b, PixelRect area)
    {
        Assert.True(b.X >= area.X && b.Y >= area.Y && b.Right <= area.Right && b.Bottom <= area.Bottom, $"{b} not inside {area}");
    }

    static void AssertCentered(PixelRect b, PixelRect area)
    {
        Assert.InRange(b.X - area.X, (area.Width - b.Width) / 2 - 1, (area.Width - b.Width) / 2 + 1);
        Assert.InRange(b.Y - area.Y, (area.Height - b.Height) / 2 - 1, (area.Height - b.Height) / 2 + 1);
    }

    [Trait("Req", "F9")]
    [Fact] // U-WP-01
    public void U_WP_01_rectangle_fully_on_a_screen_is_unchanged()
    {
        var p = WindowPlacement.Fix(Saved(100, 100, 1200, 800), [Primary()]);
        Assert.Equal(new PixelRect(100, 100, 1200, 800), p.Bounds);
        Assert.False(p.Maximized);
    }

    [Trait("Req", "F9")]
    [Fact] // U-WP-02
    public void U_WP_02_removed_secondary_screen_moves_the_window_to_the_primary_centered()
    {
        var p = WindowPlacement.Fix(Saved(2000, 100, 1200, 800), [Primary()]);
        Assert.Equal(1200, p.Bounds.Width);
        Assert.Equal(800, p.Bounds.Height);
        AssertInside(p.Bounds, Primary().WorkArea);
        AssertCentered(p.Bounds, Primary().WorkArea);
    }

    [Trait("Req", "F9")]
    [Fact] // U-WP-03
    public void U_WP_03_negative_coordinates_are_kept_while_that_screen_exists_and_fixed_when_it_is_gone()
    {
        var kept = WindowPlacement.Fix(Saved(-1900, 100, 1200, 800), [Left(), Primary()]);
        Assert.Equal(new PixelRect(-1900, 100, 1200, 800), kept.Bounds);
        var moved = WindowPlacement.Fix(Saved(-1900, 100, 1200, 800), [Primary()]);
        AssertInside(moved.Bounds, Primary().WorkArea);
    }

    [Trait("Req", "F9")]
    [Fact] // U-WP-04
    public void U_WP_04_title_bar_above_the_screen_is_brought_back_and_centered()
    {
        var p = WindowPlacement.Fix(Saved(300, -50, 1200, 800), [Primary()]);
        AssertTitleBarVisible(p.Bounds, Primary());
        AssertCentered(p.Bounds, Primary().WorkArea);
    }

    [Trait("Req", "F9")]
    [Fact] // U-WP-04 (only a sliver of the title bar on screen)
    public void U_WP_04_title_bar_with_less_than_120_px_visible_is_brought_back()
    {
        var p = WindowPlacement.Fix(Saved(-1100, 100, 1200, 800), [Primary()]); // 100 px visible
        AssertTitleBarVisible(p.Bounds, Primary());
    }

    [Trait("Req", "F9")]
    [Fact] // U-WP-05
    public void U_WP_05_window_larger_than_the_work_area_is_reduced_to_it()
    {
        var p = WindowPlacement.Fix(Saved(0, 0, 3000, 2000), [Primary()]);
        Assert.True(p.Bounds.Width <= 1920 && p.Bounds.Height <= 1040, p.Bounds.ToString());
        AssertInside(p.Bounds, Primary().WorkArea);
    }

    [Trait("Req", "F9")]
    [Fact] // U-WP-06
    public void U_WP_06_saved_at_144_dpi_and_now_96_dpi_scales_size_by_two_thirds()
    {
        var p = WindowPlacement.Fix(Saved(100, 100, 1800, 1200, dpi: 144), [Primary(96)]);
        Assert.Equal(1200, p.Bounds.Width);
        Assert.Equal(800, p.Bounds.Height);
    }

    [Trait("Req", "F9")]
    [Fact]
    public void U_WP_06_saved_at_96_dpi_and_now_144_dpi_scales_size_by_one_and_a_half()
    {
        var big = new ScreenInfo(@"\\.\DISPLAY1", new(0, 0, 3840, 2160), new(0, 0, 3840, 2120), 144, true);
        var p = WindowPlacement.Fix(Saved(100, 100, 1200, 800, dpi: 96), [big]);
        Assert.Equal(1800, p.Bounds.Width);
        Assert.Equal(1200, p.Bounds.Height);
    }

    [Trait("Req", "F9")]
    [Fact] // two monitors with different DPI, window on the high-DPI one that is still present
    public void Window_on_a_present_high_dpi_secondary_screen_is_unchanged()
    {
        var p = WindowPlacement.Fix(Saved(2000, 100, 1800, 1200, dpi: 144, monitor: Right144().Device), [Primary(), Right144()]);
        Assert.Equal(new PixelRect(2000, 100, 1800, 1200), p.Bounds);
    }

    [Trait("Req", "F9")]
    [Fact] // U-WP-07
    public void U_WP_07_maximized_on_a_vanished_screen_is_maximized_on_the_primary()
    {
        var p = WindowPlacement.Fix(Saved(2500, 100, 1200, 800, max: true), [Primary()]);
        Assert.True(p.Maximized);
        AssertInside(p.Bounds, Primary().WorkArea);
    }

    [Trait("Req", "F9")]
    [Fact]
    public void Maximized_on_a_present_secondary_screen_stays_maximized_there()
    {
        var p = WindowPlacement.Fix(Saved(2000, 100, 1200, 800, dpi: 144, max: true, monitor: Right144().Device), [Primary(), Right144()]);
        Assert.True(p.Maximized);
        AssertInside(p.Bounds, Right144().WorkArea);
    }

    [Trait("Req", "F9")]
    [Fact] // U-WP-08 (missing saved placement)
    public void U_WP_08_no_saved_placement_gives_70_percent_of_the_primary_work_area_centered()
    {
        var p = WindowPlacement.Fix(null, [Left(), Primary()]);
        Assert.False(p.Maximized);
        Assert.InRange(p.Bounds.Width, 1343, 1345);
        Assert.InRange(p.Bounds.Height, 727, 729);
        AssertCentered(p.Bounds, Primary().WorkArea);
    }

    [Trait("Req", "F9")]
    [Fact] // U-WP-09
    public void U_WP_09_taskbar_on_top_or_left_is_respected()
    {
        var top = new ScreenInfo(@"\\.\DISPLAY1", new(0, 0, 1920, 1080), new(0, 40, 1920, 1040), 96, true);
        var p = WindowPlacement.Fix(Saved(300, 0, 1200, 800), [top]);
        AssertTitleBarVisible(p.Bounds, top);
        Assert.True(p.Bounds.Y >= 40);
        AssertInside(WindowPlacement.Fix(null, [top]).Bounds, top.WorkArea);

        var left = new ScreenInfo(@"\\.\DISPLAY1", new(0, 0, 1920, 1080), new(60, 0, 1860, 1080), 96, true);
        var q = WindowPlacement.Fix(Saved(-1150, 100, 1200, 800), [left]);
        AssertTitleBarVisible(q.Bounds, left);
        Assert.True(WindowPlacement.Fix(null, [left]).Bounds.X >= 60);
    }

    [Trait("Req", "F9")]
    [Fact] // U-WP-10: a minimized window is never persisted as minimized, nor with its -32000 coordinates
    public void U_WP_10_minimized_at_close_is_saved_as_a_normal_window_with_the_restore_bounds()
    {
        var restore = new PixelRect(200, 150, 1100, 700);
        var saved = WindowPlacement.CaptureForSave(WindowStateKind.Minimized, restore, Primary());
        Assert.False(saved.Maximized);
        Assert.Equal(restore, saved.Bounds);
        Assert.Equal(96, saved.Dpi);
        Assert.Equal(Primary().Device, saved.Monitor);
        Assert.True(WindowPlacement.CaptureForSave(WindowStateKind.Maximized, restore, Primary()).Maximized);
        Assert.False(WindowPlacement.CaptureForSave(WindowStateKind.Normal, restore, Primary()).Maximized);
    }

    [Trait("Req", "F9")]
    [Theory] // property: whatever is saved, the result is always on a visible screen and never larger than it
    [InlineData(-32000, -32000, 160, 28)]
    [InlineData(100000, 100000, 800, 600)]
    [InlineData(-5000, 20, 1200, 800)]
    [InlineData(1900, 1030, 1200, 800)]
    public void Result_is_always_visible_and_fits(int x, int y, int w, int h)
    {
        var screens = new[] { Primary() };
        var p = WindowPlacement.Fix(Saved(x, y, w, h), screens);
        AssertTitleBarVisible(p.Bounds, screens);
        Assert.True(p.Bounds.Width <= 1920 && p.Bounds.Height <= 1040);
    }
}

public sealed class SettingsStoreTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Trait("Req", "F9")]
    [Fact] // per PC: local, not roaming
    public void Default_path_is_under_local_app_data()
    {
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VersoPDF", "settings.json"), SettingsStore.DefaultPath);
    }

    [Trait("Req", "F9")]
    [Fact]
    public void Save_then_load_round_trips_and_uses_the_documented_json_shape()
    {
        var path = _dir.File("sub\\settings.json");
        var store = new SettingsStore(path);
        var saved = new SavedPlacement(new(-1900, 40, 1200, 800), 144, true, @"\\.\DISPLAY2");
        store.SavePlacement(saved);
        Assert.Equal(saved, new SettingsStore(path).LoadPlacement());
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var w = doc.RootElement.GetProperty("window");
        Assert.Equal(-1900, w.GetProperty("x").GetInt32());
        Assert.Equal(40, w.GetProperty("y").GetInt32());
        Assert.Equal(1200, w.GetProperty("width").GetInt32());
        Assert.Equal(800, w.GetProperty("height").GetInt32());
        Assert.Equal(144, w.GetProperty("dpi").GetInt32());
        Assert.True(w.GetProperty("maximized").GetBoolean());
        Assert.Equal(@"\\.\DISPLAY2", w.GetProperty("monitor").GetString());
    }

    [Trait("Req", "F9")]
    [Fact]
    public void Saving_a_placement_keeps_other_settings()
    {
        var path = _dir.File("settings.json");
        File.WriteAllText(path, "{\"language\":\"fr\"}");
        new SettingsStore(path).SavePlacement(new(new(1, 2, 300, 400), 96, false, null));
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal("fr", doc.RootElement.GetProperty("language").GetString());
    }

    [Trait("Req", "F9")]
    [Theory] // U-WP-08: absent, empty, invalid JSON, aberrant values -> no placement (caller uses the default)
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{not json")]
    [InlineData("[]")]
    [InlineData("{\"window\":{\"x\":1,\"y\":2,\"width\":0,\"height\":500,\"dpi\":96,\"maximized\":false}}")]
    [InlineData("{\"window\":{\"x\":1,\"y\":2,\"width\":500,\"height\":-5,\"dpi\":96,\"maximized\":false}}")]
    [InlineData("{\"window\":{\"x\":1,\"y\":2,\"width\":1000000000,\"height\":500,\"dpi\":96,\"maximized\":false}}")]
    [InlineData("{\"window\":{\"x\":1,\"y\":2,\"width\":\"wide\",\"height\":500,\"dpi\":96,\"maximized\":false}}")]
    [InlineData("{\"window\":{\"x\":1.5,\"y\":2,\"width\":500,\"height\":500,\"dpi\":96,\"maximized\":false}}")]
    [InlineData("{\"window\":{\"x\":1,\"y\":2,\"width\":500,\"height\":500,\"dpi\":0,\"maximized\":false}}")]
    public void U_WP_08_unusable_settings_give_no_placement(string? content)
    {
        var path = _dir.File("settings.json");
        if (content != null) File.WriteAllText(path, content);
        Assert.Null(new SettingsStore(path).LoadPlacement());
    }
}
