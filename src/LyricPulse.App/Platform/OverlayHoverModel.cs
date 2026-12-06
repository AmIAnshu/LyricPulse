using Avalonia;
using LyricPulse.Core.Models;

namespace LyricPulse.App.Platform;

/// <summary>What the desktop overlay shows while the cursor rests on the lyrics.</summary>
public enum OverlayHoverPhase
{
    /// <summary>Nothing extra: the overlay is pure lyrics and lets every click through.</summary>
    Hidden = 0,

    /// <summary>Click-through is locked: a small pill offers to unlock once the cursor rests on the lyrics.</summary>
    UnlockPeek,

    /// <summary>Click-through is unlocked: the full quick-action toolbar is shown.</summary>
    Toolbar,
}

/// <summary>
/// Hover state machine for the desktop overlay's hover-to-unlock pill and quick-action toolbar.
/// Works in surface DIPs, owns no window or timer and is advanced through <see cref="Update"/>,
/// so the overlay can poll the cursor and the behaviour stays unit-testable.
/// </summary>
public sealed class OverlayHoverModel
{
    /// <summary>How long the cursor rests on locked lyrics before the unlock pill appears.</summary>
    public static readonly TimeSpan UnlockDwell = TimeSpan.FromMilliseconds(600);

    /// <summary>How long the pill or toolbar stays after the cursor leaves, so it can still be reached.</summary>
    public static readonly TimeSpan LeaveGrace = TimeSpan.FromMilliseconds(800);

    /// <summary>Size of the locked unlock pill.</summary>
    public static readonly Size PeekSize = new(196, 40);

    /// <summary>Size of the unlocked quick-action toolbar.</summary>
    public static readonly Size ToolbarSize = new(452, 44);

    /// <summary>Gap between the lyric band's top edge and the pill.</summary>
    public const double PillInset = 8;

    /// <summary>
    /// Distance kept from the surface's left and right edges when <see cref="Surface"/> is known,
    /// so the pill never covers the 96 DIP corners that stay fully transparent.
    /// </summary>
    public const double CornerClearance = 104;

    private TimeSpan? _enteredAt;
    private TimeSpan? _lastInsideAt;

    /// <summary>The current hover phase.</summary>
    public OverlayHoverPhase Phase { get; private set; }

    /// <summary>The pill or toolbar bounds; empty while <see cref="Phase"/> is <see cref="OverlayHoverPhase.Hidden"/>.</summary>
    public Rect PillRect { get; private set; }

    /// <summary>True only while the cursor is over the visible pill: the only time the overlay may stop being click-through.</summary>
    public bool IsInteractive { get; private set; }

    /// <summary>Optional surface size. When set, the pill is also kept clear of the surface corners.</summary>
    public Size Surface { get; set; }

    /// <summary>The lyric band for an anchor zone, kept inside the screen by the safe margin.</summary>
    public static Rect ComputeLyricBand(Size screen, AnchorZone zone, int safeMarginPx)
    {
        if (screen.Width <= 0 || screen.Height <= 0)
        {
            return default;
        }

        var config = OverlayBoundsConfig.FromAnchorZone(zone, safeMarginPx);
        double margin = config.SafeMarginPx;
        var width = Math.Max(0, Math.Min(screen.Width * config.WidthRatio, screen.Width - (2 * margin)));
        var height = Math.Max(0, Math.Min(screen.Height * config.HeightRatio, screen.Height - (2 * margin)));
        var x = ClampInto((screen.Width * config.AnchorX) - (width / 2), margin, screen.Width - margin - width);
        var y = ClampInto((screen.Height * config.AnchorY) - (height / 2), margin, screen.Height - margin - height);
        return new Rect(x, y, width, height);
    }

    /// <summary>Advances the hover state for one cursor sample.</summary>
    /// <param name="now">Monotonic time of the sample.</param>
    /// <param name="cursor">Cursor position in surface DIPs, or null when it is off the surface.</param>
    /// <param name="band">The lyric band the cursor hovers.</param>
    /// <param name="locked">Whether click-through is locked.</param>
    /// <param name="lyricsVisible">Whether lyrics are shown at all.</param>
    public void Update(TimeSpan now, Point? cursor, Rect band, bool locked, bool lyricsVisible)
    {
        if (!lyricsVisible || band.Width <= 0 || band.Height <= 0)
        {
            Reset();
            return;
        }

        // The visible pill counts as part of the hover zone, so moving onto it never hides it.
        var overPill = Phase != OverlayHoverPhase.Hidden && cursor is { } onPill && PillRect.Contains(onPill);
        var inside = cursor is { } point && (band.Contains(point) || overPill);
        if (inside)
        {
            _enteredAt ??= now;
            _lastInsideAt = now;
        }
        else if (_lastInsideAt is not { } last || now - last > LeaveGrace)
        {
            _enteredAt = null;
            _lastInsideAt = null;
        }

        Phase = NextPhase(now, inside, locked);
        PillRect = Phase switch
        {
            OverlayHoverPhase.UnlockPeek => PlacePill(band, PeekSize, Surface),
            OverlayHoverPhase.Toolbar => PlacePill(band, ToolbarSize, Surface),
            _ => default,
        };
        IsInteractive = Phase != OverlayHoverPhase.Hidden && cursor is { } target && PillRect.Contains(target);
    }

    /// <summary>Hides the pill and forgets the dwell.</summary>
    public void Reset()
    {
        _enteredAt = null;
        _lastInsideAt = null;
        Phase = OverlayHoverPhase.Hidden;
        PillRect = default;
        IsInteractive = false;
    }

    private OverlayHoverPhase NextPhase(TimeSpan now, bool inside, bool locked)
    {
        if (_lastInsideAt is null)
        {
            return OverlayHoverPhase.Hidden;
        }

        if (!locked)
        {
            return OverlayHoverPhase.Toolbar;
        }

        // Once shown, the peek stays through the leave grace; it only appears after a full dwell.
        if (Phase != OverlayHoverPhase.Hidden)
        {
            return OverlayHoverPhase.UnlockPeek;
        }

        return inside && _enteredAt is { } entered && now - entered >= UnlockDwell
            ? OverlayHoverPhase.UnlockPeek
            : OverlayHoverPhase.Hidden;
    }

    private static Rect PlacePill(Rect band, Size size, Size surface)
    {
        var width = Math.Min(size.Width, band.Width);
        var height = Math.Min(size.Height, band.Height);
        var x = ClampInto(band.Center.X - (width / 2), band.Left, band.Right - width);
        var y = band.Top + Math.Min(PillInset, Math.Max(0, band.Height - height));
        if (surface.Width > 0 && surface.Height > 0)
        {
            x = ClampInto(x, CornerClearance, surface.Width - CornerClearance - width);
            y = ClampInto(y, 0, surface.Height - height);
        }

        return new Rect(x, y, width, height);
    }

    private static double ClampInto(double value, double min, double max) =>
        max < min ? min : Math.Clamp(value, min, max);
}
