namespace LyricPulse.Core.Runtime;

/// <summary>
/// Seasonal window for the festive Christmas / holiday UI skin: 1 December through 6 January (Epiphany),
/// inclusive, in the user's local calendar. Pure function of the date so tests never depend on "today".
/// </summary>
public static class HolidaySeason
{
    /// <summary>True when <paramref name="localDate"/> falls between 1 Dec and 6 Jan inclusive.</summary>
    public static bool IsActive(DateTime localDate) =>
        localDate.Month == 12 || (localDate.Month == 1 && localDate.Day <= 6);

    /// <summary>True when the festive skin should show: the season is active and the user has not opted out.</summary>
    public static bool ShouldShow(DateTime localDate, bool festiveThemeEnabled) =>
        festiveThemeEnabled && IsActive(localDate);
}
