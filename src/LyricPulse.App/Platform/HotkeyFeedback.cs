using System.Globalization;
using LyricPulse.App.Tray;
using LyricPulse.Core.Models;
using LyricPulse.Core.Runtime;

namespace LyricPulse.App.Platform;

/// <summary>
/// Short confirmation shown on the desktop overlay after a global hotkey or an overlay toolbar button runs.
/// It names the state the action left behind, not the key that was pressed, so a repeated press reads correctly.
/// </summary>
public static class HotkeyFeedback
{
    /// <summary>Describes the resulting state, or null when the action shows its own result (opening the Studio).</summary>
    public static string? Describe(HotkeyAction action, OverlayPlaybackSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var settings = snapshot.Settings;
        return action switch
        {
            HotkeyAction.ToggleLyrics => settings.LyricsVisible ? "Lyrics shown" : "Lyrics hidden",
            HotkeyAction.CyclePinnedStyles => $"Style: {TrayMenuState.GetStyleDisplayName(settings.ActiveStyle)}",
            HotkeyAction.OffsetEarlier or HotkeyAction.OffsetLater => snapshot.IsDemoMode || snapshot.LyricsStatus == LyricsStatus.Synced
                ? FormatTiming(snapshot.TimingOffset.Offset)
                : "Timing needs synced lyrics",
            HotkeyAction.ToggleClickThroughLock => settings.OverlayClickThroughLocked
                ? "Click-through locked"
                : "Click-through unlocked · hover the lyrics for controls",
            HotkeyAction.ToggleDemo => snapshot.IsDemoMode ? "Demo song playing" : "Demo song stopped",
            _ => null,
        };
    }

    /// <summary>Formats a timing offset as "Lyrics timing −0.5 s", using the true minus sign (U+2212) like the tray.</summary>
    public static string FormatTiming(TimeSpan offset)
    {
        var seconds = Math.Round(offset.TotalSeconds, 1, MidpointRounding.AwayFromZero);
        if (Math.Abs(seconds) < 0.05)
        {
            return "Lyrics timing 0.0 s";
        }

        var magnitude = Math.Abs(seconds).ToString("0.0", CultureInfo.InvariantCulture);
        return seconds < 0
            ? $"Lyrics timing −{magnitude} s"
            : $"Lyrics timing +{magnitude} s";
    }
}
