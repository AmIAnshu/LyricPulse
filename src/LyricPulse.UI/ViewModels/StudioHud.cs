using System.Globalization;
using LyricPulse.Core.Models;

namespace LyricPulse.UI.ViewModels;

/// <summary>Transient quick-adjust popovers anchored to the transport dock.</summary>
public enum StudioPopoverKind
{
    None = 0,
    SyncOffset = 1
}

/// <summary>Tabs of the Studio Settings &amp; Customize drawer.</summary>
public enum StudioSettingsTab
{
    StyleAndStage = 0,
    OverlayAndDisplay = 1,
    AudioAndSync = 2,
    AppearanceAndHotkeys = 3
}

/// <summary>What the lyric stage should explain when it cannot simply show synced lyrics.</summary>
public enum StageStatusKind
{
    None = 0,
    WaitingForPlayer = 1,
    Loading = 2,
    Instrumental = 3,
    NoSyncedLyrics = 4,
    LyricsError = 5
}

public static class StageStatusResolver
{
    public static StageStatusKind Resolve(bool isDemoMode, bool hasTrack, LyricsStatus lyricsStatus)
    {
        if (isDemoMode)
        {
            return StageStatusKind.None;
        }

        if (!hasTrack)
        {
            return StageStatusKind.WaitingForPlayer;
        }

        return lyricsStatus switch
        {
            LyricsStatus.Loading => StageStatusKind.Loading,
            LyricsStatus.Instrumental => StageStatusKind.Instrumental,
            LyricsStatus.NotFound or LyricsStatus.PlainOnly => StageStatusKind.NoSyncedLyrics,
            LyricsStatus.Error => StageStatusKind.LyricsError,
            _ => StageStatusKind.None
        };
    }
}

public static class TransportFormatter
{
    /// <summary>"m:ss" below an hour, "h:mm:ss" above; negative or NaN values read as 0:00. Seconds round down.</summary>
    public static string Format(TimeSpan value)
    {
        var seconds = value.TotalSeconds;
        if (double.IsNaN(seconds) || seconds < 0)
        {
            seconds = 0;
        }

        var total = (long)Math.Floor(seconds);
        var hours = total / 3600;
        var minutes = (total % 3600) / 60;
        var secs = total % 60;
        return hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}:{minutes:00}:{secs:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes}:{secs:00}");
    }
}

/// <summary>
/// Timing for the HUD (floating header, transport dock, tip strip) fading away during playback.
/// Restore is quick and ease-out; the idle fade-out is slower and ease-in. Reduced Motion keeps a short
/// opacity cross-fade only, with no slide.
/// </summary>
public static class HudMotion
{
    public static TimeSpan FadeIn(bool reducedMotion) =>
        TimeSpan.FromMilliseconds(reducedMotion ? 100 : 220);

    public static TimeSpan FadeOut(bool reducedMotion) =>
        TimeSpan.FromMilliseconds(reducedMotion ? 100 : 420);

    /// <summary>Distance (DIP) the header and dock drift toward the window edge while hidden.</summary>
    public static double SlideOffset(bool reducedMotion) => reducedMotion ? 0 : 10;
}

/// <summary>
/// Decides whether the Studio HUD is visible: always while paused or pinned (drawer, popover, pointer over the HUD,
/// keyboard focus inside it, the first-run tip or a status card), otherwise until a short idle timeout after the
/// last pointer or keyboard activity. Fullscreen hides sooner.
/// </summary>
public sealed class HudIdleController
{
    public static readonly TimeSpan WindowedIdleTimeout = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan FullscreenIdleTimeout = TimeSpan.FromSeconds(2);

    private readonly TimeProvider _clock;
    private DateTimeOffset _lastActivityUtc;

    public HudIdleController(TimeProvider clock)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _lastActivityUtc = _clock.GetUtcNow();
    }

    public void RegisterActivity() => _lastActivityUtc = _clock.GetUtcNow();

    public bool ShouldShow(bool isPlaying, bool isPinned, bool isFullscreen)
    {
        if (!isPlaying || isPinned)
        {
            return true;
        }

        var timeout = isFullscreen ? FullscreenIdleTimeout : WindowedIdleTimeout;
        return _clock.GetUtcNow() - _lastActivityUtc < timeout;
    }
}
