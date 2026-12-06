using AwesomeAssertions;
using Avalonia;
using LyricPulse.App.Platform;
using LyricPulse.App.Tray;
using LyricPulse.Core.Models;
using LyricPulse.Tests.UI;
using Xunit;

namespace LyricPulse.Tests.Platform;

/// <summary>
/// Desktop overlay hover-to-unlock state machine, hotkey feedback toasts, and the tray mirror of the
/// click-through lock and hotkey hints.
/// </summary>
public sealed class OverlayHoverAndHotkeyFeedbackTests
{
    private static readonly Size Screen = new(1920, 1040);

    [Fact]
    public void Locked_HoverDwellRevealsUnlockPill_ThatOnlyCatchesClicksUnderTheCursor()
    {
        var model = new OverlayHoverModel();
        var band = OverlayHoverModel.ComputeLyricBand(Screen, AnchorZone.BottomThird, safeMarginPx: 48);
        var inBand = new Point(band.Center.X - 300, band.Center.Y);

        model.Update(TimeSpan.Zero, inBand, band, locked: true, lyricsVisible: true);
        model.Phase.Should().Be(OverlayHoverPhase.Hidden, "a quick pass over the lyrics never pops UI");

        model.Update(TimeSpan.FromMilliseconds(300), inBand, band, locked: true, lyricsVisible: true);
        model.Phase.Should().Be(OverlayHoverPhase.Hidden);

        model.Update(TimeSpan.FromMilliseconds(700), inBand, band, locked: true, lyricsVisible: true);
        model.Phase.Should().Be(OverlayHoverPhase.UnlockPeek);
        model.PillRect.Width.Should().BeGreaterThan(0);
        model.IsInteractive.Should().BeFalse("clicks still pass through everywhere except the pill");

        model.Update(TimeSpan.FromMilliseconds(760), model.PillRect.Center, band, locked: true, lyricsVisible: true);
        model.Phase.Should().Be(OverlayHoverPhase.UnlockPeek);
        model.IsInteractive.Should().BeTrue();
    }

    [Fact]
    public void Unlocked_ShowsToolbarImmediately_AndHidesAfterGrace()
    {
        var model = new OverlayHoverModel();
        var band = OverlayHoverModel.ComputeLyricBand(Screen, AnchorZone.BottomThird, safeMarginPx: 48);

        model.Update(TimeSpan.Zero, band.Center, band, locked: false, lyricsVisible: true);
        model.Phase.Should().Be(OverlayHoverPhase.Toolbar);
        var toolbarWidth = model.PillRect.Width;

        var peek = new OverlayHoverModel();
        peek.Update(TimeSpan.Zero, band.Center, band, locked: true, lyricsVisible: true);
        peek.Update(TimeSpan.FromSeconds(1), band.Center, band, locked: true, lyricsVisible: true);
        toolbarWidth.Should().BeGreaterThan(peek.PillRect.Width, "the unlocked toolbar carries more controls");

        var away = new Point(10, 10);
        model.Update(TimeSpan.FromMilliseconds(500), away, band, locked: false, lyricsVisible: true);
        model.Phase.Should().Be(OverlayHoverPhase.Toolbar, "a short grace period forgives overshooting the pill");
        model.IsInteractive.Should().BeFalse();

        model.Update(TimeSpan.FromMilliseconds(1600), away, band, locked: false, lyricsVisible: true);
        model.Phase.Should().Be(OverlayHoverPhase.Hidden);

        model.Update(TimeSpan.FromMilliseconds(1700), null, band, locked: false, lyricsVisible: true);
        model.Phase.Should().Be(OverlayHoverPhase.Hidden, "an unknown cursor counts as away");
    }

    [Fact]
    public void HiddenLyrics_NeverShowHoverUi()
    {
        var model = new OverlayHoverModel();
        var band = OverlayHoverModel.ComputeLyricBand(Screen, AnchorZone.MiddleCenter, safeMarginPx: 48);
        model.Update(TimeSpan.Zero, band.Center, band, locked: false, lyricsVisible: false);
        model.Phase.Should().Be(OverlayHoverPhase.Hidden);
        model.IsInteractive.Should().BeFalse();
    }

    [Theory]
    [InlineData(AnchorZone.TopCenter)]
    [InlineData(AnchorZone.MiddleCenter)]
    [InlineData(AnchorZone.BottomThird)]
    [InlineData(AnchorZone.BottomLeft)]
    [InlineData(AnchorZone.BottomRight)]
    public void LyricBandAndPill_StayInsideTheMonitor_AndClearOfTheCorners(AnchorZone zone)
    {
        var band = OverlayHoverModel.ComputeLyricBand(Screen, zone, safeMarginPx: 48);
        new Rect(Screen).Contains(band).Should().BeTrue();

        var model = new OverlayHoverModel();
        model.Update(TimeSpan.Zero, band.Center, band, locked: false, lyricsVisible: true);
        var pill = model.PillRect;
        new Rect(Screen).Contains(pill).Should().BeTrue();

        // Desktop overlay corners stay fully transparent (alpha == 0): the pill never enters a 96 DIP corner square.
        const double corner = 96;
        Rect[] corners =
        [
            new(0, 0, corner, corner),
            new(Screen.Width - corner, 0, corner, corner),
            new(0, Screen.Height - corner, corner, corner),
            new(Screen.Width - corner, Screen.Height - corner, corner, corner)
        ];
        corners.Should().OnlyContain(c => !c.Intersects(pill));
    }

    [Fact]
    public async Task HotkeyFeedback_DescribesTheResultingState()
    {
        await using var runtime = await StudioTestHost.CreateStartedControllerAsync(StudioTestHost.SeenTipSettings);

        HotkeyFeedback.Describe(HotkeyAction.ToggleDemo, runtime.SampleFrame()).Should().Be("Demo song playing");
        HotkeyFeedback.Describe(HotkeyAction.ToggleClickThroughLock, runtime.SampleFrame()).Should().Be("Click-through locked");
        HotkeyFeedback.Describe(HotkeyAction.ToggleLyrics, runtime.SampleFrame()).Should().Be("Lyrics shown");
        HotkeyFeedback.Describe(HotkeyAction.CyclePinnedStyles, runtime.SampleFrame()).Should().StartWith("Style: ");
        HotkeyFeedback.Describe(HotkeyAction.OpenGallery, runtime.SampleFrame()).Should().BeNull();

        // Nudging needs visible lyrics (or the Studio open), so it runs before the lyrics are hidden below.
        await runtime.NudgeTimingOffsetAsync(TimeSpan.FromSeconds(-0.5));
        HotkeyFeedback.Describe(HotkeyAction.OffsetEarlier, runtime.SampleFrame()).Should().Be("Lyrics timing −0.5 s");

        await runtime.UpdateSettingsAsync(s => s with { OverlayClickThroughLocked = false, LyricsVisible = false });
        HotkeyFeedback.Describe(HotkeyAction.ToggleClickThroughLock, runtime.SampleFrame())
            .Should().Be("Click-through unlocked · hover the lyrics for controls");
        HotkeyFeedback.Describe(HotkeyAction.ToggleLyrics, runtime.SampleFrame()).Should().Be("Lyrics hidden");
    }

    [Fact]
    public async Task TrayMenuState_MirrorsClickThroughLockAndHotkeyHints()
    {
        await using var runtime = await StudioTestHost.CreateStartedControllerAsync(StudioTestHost.SeenTipSettings);
        var locked = TrayMenuState.FromSnapshot(runtime.SampleFrame());

        locked.IsClickThroughLocked.Should().BeTrue();
        locked.ClickThroughGestureHint.Should().Be("Ctrl+Shift+K");
        locked.OffsetEarlierGestureHint.Should().Be("Ctrl+Shift+[");
        locked.OffsetLaterGestureHint.Should().Be("Ctrl+Shift+]");
        locked.DemoGestureHint.Should().BeNull("an unbound action never advertises a shortcut");

        await runtime.UpdateSettingsAsync(s => s with { OverlayClickThroughLocked = false });
        var unlocked = TrayMenuState.FromSnapshot(runtime.SampleFrame());
        unlocked.IsClickThroughLocked.Should().BeFalse();
        unlocked.Should().NotBe(locked);
    }
}
