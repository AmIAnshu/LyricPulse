using LyricPulse.Core.Models;

namespace LyricPulse.Core.Runtime;

/// <summary>
/// Seasonal window for the festive winter Studio skin: 1 December through 6 January (Epiphany),
/// inclusive, in the user's local calendar. Pure function of the date so tests never depend on "today".
/// </summary>
public static class HolidaySeason
{
    /// <summary>True when <paramref name="localDate"/> falls between 1 Dec and 6 Jan inclusive.</summary>
    public static bool IsActive(DateTime localDate) =>
        localDate.Month == 12 || (localDate.Month == 1 && localDate.Day <= 6);

    /// <summary>
    /// True when the festive skin should show: <see cref="FestiveThemeMode.On"/> always (a preview outside the
    /// season), <see cref="FestiveThemeMode.Off"/> never, and <see cref="FestiveThemeMode.Auto"/> only in season.
    /// </summary>
    public static bool ShouldShow(DateTime localDate, FestiveThemeMode mode) => mode switch
    {
        FestiveThemeMode.On => true,
        FestiveThemeMode.Off => false,
        _ => IsActive(localDate)
    };
}
