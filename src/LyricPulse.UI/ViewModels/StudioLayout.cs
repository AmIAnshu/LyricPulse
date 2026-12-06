namespace LyricPulse.UI.ViewModels;

/// <summary>
/// Layout contract for the Studio window: minimum window, docked-drawer threshold, and the fixed widths of the
/// floating header and bottom transport dock. <c>StageWindow.axaml</c> reads these through <c>x:Static</c> and the
/// code-behind sizes drawers with them, so the 760x600 floor tests the real layout, not a copy of it.
/// </summary>
public static class StudioLayout
{
    public const double MinWindowWidth = 760;
    public const double MinWindowHeight = 600;

    /// <summary>Outer margin between floating chrome and the window edge.</summary>
    public const double EdgeMargin = 16;

    /// <summary>The floating header sits just below the 40 DIP extended title bar so the window stays draggable.</summary>
    public const double HeaderTop = 44;
    public const double HeaderHeight = 44;

    /// <summary>Brand + player status (minimum) + four icon actions + gaps.</summary>
    public const double HeaderRequiredWidth = 540;

    public const double SettingsDrawerWidth = 380;

    /// <summary>The settings drawer docks beside the stage only when the stage keeps the minimum width.</summary>
    public const double DockSettingsMinWindowWidth = MinWindowWidth + SettingsDrawerWidth;

    public const double StyleBrowserMaxWidth = 420;

    public const double DockMaxWidth = 780;
    public const double DockHeight = 100;
    public const double DockPadding = 14;
    public const double DockGap = 12;

    /// <summary>Previous (36) + Play/Pause (44) + Next (36) + two 8 DIP gaps.</summary>
    public const double DockTransportWidth = 132;
    public const double DockSyncPillWidth = 112;
    public const double DockStylesButtonWidth = 144;
    public const double DockStylesNameMaxWidth = 96;
    public const double DockTrackInfoMinWidth = 150;

    /// <summary>Sync pill + Styles trigger, right-aligned opposite the track info.</summary>
    public const double DockRightClusterWidth = DockSyncPillWidth + DockGap + DockStylesButtonWidth;

    public static bool ShouldDockSettings(double windowWidth) => windowWidth >= DockSettingsMinWindowWidth;

    public static double StageWidth(double windowWidth, bool settingsDocked) =>
        Math.Max(0, windowWidth - (settingsDocked ? SettingsDrawerWidth : 0));

    public static double DockWidth(double stageWidth) =>
        Math.Max(0, Math.Min(DockMaxWidth, stageWidth - (2 * EdgeMargin)));

    /// <summary>Width of each side column around the centred transport cluster.</summary>
    public static double DockSideColumnWidth(double stageWidth) =>
        Math.Max(0, (DockWidth(stageWidth) - (2 * DockPadding) - DockTransportWidth - (2 * DockGap)) / 2);

    public static double DockTrackInfoWidth(double stageWidth) => DockSideColumnWidth(stageWidth);

    /// <summary>Vertical room left for lyrics between the header and the dock.</summary>
    public static double LyricSafeHeight(double windowHeight, bool fullscreen)
    {
        var top = fullscreen ? EdgeMargin + HeaderHeight : HeaderTop + HeaderHeight;
        return Math.Max(0, windowHeight - top - (DockHeight + EdgeMargin) - (2 * DockGap));
    }

    public static double StyleBrowserWidth(double windowWidth) =>
        Math.Max(280, Math.Min(StyleBrowserMaxWidth, windowWidth - 240));

    public static double OverlayDrawerWidth(double windowWidth) =>
        Math.Max(300, Math.Min(SettingsDrawerWidth, windowWidth - 64));
}
