using System.Collections.Immutable;
using AwesomeAssertions;
using LyricPulse.Core.Abstractions;
using LyricPulse.Core.Lyrics;
using LyricPulse.Core.Models;
using LyricPulse.UI.ViewModels;
using NSubstitute;
using Xunit;

namespace LyricPulse.Tests.UI;

/// <summary>
/// Studio revamp: auto-fading HUD, media transport + seek, style browser, tabbed settings,
/// quick popovers, stage status cards, first-run tip, click-through lock and the 760x600 floor.
/// </summary>
public sealed class StudioRevampTests
{
    private static readonly DateTimeOffset Summer = new(2026, 8, 1, 12, 0, 0, TimeSpan.Zero);

    // ---------- HUD auto-fade ----------

    [Fact]
    public async Task Hud_AutoHidesAfterIdleWhilePlaying_AndRestoresOnActivity()
    {
        var clock = new ManualClock(Summer);
        await using var runtime = await StudioTestHost.CreateStartedControllerAsync(StudioTestHost.SeenTipSettings);
        using var vm = new StageViewModel(runtime, clock: clock);
        vm.ApplySnapshot(runtime.SampleFrame());

        vm.IsHudVisible.Should().BeTrue();
        vm.HudOpacity.Should().Be(1.0);

        clock.Advance(TimeSpan.FromSeconds(2));
        vm.TickHud();
        vm.IsHudVisible.Should().BeTrue("the idle timeout has not elapsed yet");

        clock.Advance(TimeSpan.FromSeconds(1.5));
        vm.TickHud();
        vm.IsHudVisible.Should().BeFalse();
        vm.HudOpacity.Should().Be(0.0);

        vm.NotifyHudActivity();
        vm.IsHudVisible.Should().BeTrue();
        vm.HudOpacity.Should().Be(1.0);
    }

    [Fact]
    public async Task Hud_FullscreenUsesShorterIdleTimeout()
    {
        var clock = new ManualClock(Summer);
        await using var runtime = await StudioTestHost.CreateStartedControllerAsync(StudioTestHost.SeenTipSettings);
        using var vm = new StageViewModel(runtime, clock: clock);
        vm.ApplySnapshot(runtime.SampleFrame());

        vm.IsFullscreen = true;
        clock.Advance(TimeSpan.FromSeconds(2.2));
        vm.TickHud();
        vm.IsHudVisible.Should().BeFalse();
    }

    [Fact]
    public async Task Hud_StaysPinnedByDrawersPopoversPointerAndFocus()
    {
        var clock = new ManualClock(Summer);
        await using var runtime = await StudioTestHost.CreateStartedControllerAsync(StudioTestHost.SeenTipSettings);
        using var vm = new StageViewModel(runtime, clock: clock);
        vm.ApplySnapshot(runtime.SampleFrame());

        vm.IsSettingsDrawerOpen = true;
        clock.Advance(TimeSpan.FromSeconds(10));
        vm.TickHud();
        vm.IsHudVisible.Should().BeTrue("an open settings drawer pins the HUD");

        // Releasing a pin counts as activity, so the HUD never vanishes the instant a drawer closes.
        vm.IsSettingsDrawerOpen = false;
        vm.TickHud();
        vm.IsHudVisible.Should().BeTrue();
        clock.Advance(TimeSpan.FromSeconds(3.5));
        vm.TickHud();
        vm.IsHudVisible.Should().BeFalse();

        vm.ToggleStyleBrowserCommand.Execute(null);
        clock.Advance(TimeSpan.FromSeconds(10));
        vm.TickHud();
        vm.IsHudVisible.Should().BeTrue("the style browser pins the HUD");
        vm.ToggleStyleBrowserCommand.Execute(null);

        vm.TogglePopoverCommand.Execute(StudioPopoverKind.SyncOffset);
        clock.Advance(TimeSpan.FromSeconds(10));
        vm.TickHud();
        vm.IsHudVisible.Should().BeTrue("an open quick popover pins the HUD");
        vm.TogglePopoverCommand.Execute(StudioPopoverKind.SyncOffset);

        vm.IsPointerOverHud = true;
        clock.Advance(TimeSpan.FromSeconds(10));
        vm.TickHud();
        vm.IsHudVisible.Should().BeTrue("hovering the dock keeps it up");
        vm.IsPointerOverHud = false;

        vm.IsHudFocusWithin = true;
        clock.Advance(TimeSpan.FromSeconds(10));
        vm.TickHud();
        vm.IsHudVisible.Should().BeTrue("keyboard focus inside the HUD keeps it up");
    }

    [Fact]
    public async Task Hud_StaysVisibleWhilePaused()
    {
        var clock = new ManualClock(Summer);
        await using var runtime = await StudioTestHost.CreateStartedControllerAsync(StudioTestHost.SeenTipSettings);
        using var vm = new StageViewModel(runtime, clock: clock);
        vm.ApplySnapshot(runtime.SampleFrame());

        vm.TogglePlayPauseCommand.Execute(null);
        await StudioTestHost.SettleAsync(vm, runtime);
        runtime.SampleFrame().IsPlaying.Should().BeFalse();

        clock.Advance(TimeSpan.FromSeconds(30));
        vm.TickHud();
        vm.IsHudVisible.Should().BeTrue("paused playback keeps the transport on screen");
    }

    [Fact]
    public async Task HudMotion_ReducedMotionDropsTheSlideAndShortensFades()
    {
        HudMotion.SlideOffset(reducedMotion: false).Should().BeGreaterThan(0);
        HudMotion.SlideOffset(reducedMotion: true).Should().Be(0);
        HudMotion.FadeIn(reducedMotion: false).Should().BeGreaterThan(TimeSpan.Zero);
        HudMotion.FadeOut(reducedMotion: false).Should().BeGreaterThan(HudMotion.FadeIn(reducedMotion: false),
            "idle fade-out is slower and calmer than the restore");
        HudMotion.FadeIn(reducedMotion: true).Should().BeLessThanOrEqualTo(TimeSpan.FromMilliseconds(120));
        HudMotion.FadeOut(reducedMotion: true).Should().BeLessThanOrEqualTo(TimeSpan.FromMilliseconds(120));

        await using var runtime = await StudioTestHost.CreateStartedControllerAsync(
            StudioTestHost.SeenTipSettings with { ReducedMotion = true });
        using var vm = new StageViewModel(runtime, clock: new ManualClock(Summer));
        vm.ApplySnapshot(runtime.SampleFrame());
        vm.IsMotionReduced.Should().BeTrue();
    }

    // ---------- Transport ----------

    [Fact]
    public async Task Transport_DemoReportsDurationAndElapsed_AndSeeks()
    {
        await using var runtime = await StudioTestHost.CreateStartedControllerAsync(StudioTestHost.SeenTipSettings);
        using var vm = new StageViewModel(runtime, clock: new ManualClock(Summer));
        vm.ApplySnapshot(runtime.SampleFrame());
        vm.RefreshTransport();

        vm.CanSeek.Should().BeTrue();
        vm.TransportDurationSeconds.Should().BeApproximately(DemoSongProvider.LoopDuration.TotalSeconds, 0.01);
        vm.TransportDurationText.Should().Be("0:36");

        await vm.SeekToSecondsAsync(20);
        runtime.SampleFrame().RawPosition.TotalSeconds.Should().BeApproximately(20, 0.5);

        vm.RefreshTransport();
        vm.TransportPositionSeconds.Should().BeApproximately(20, 0.5);
        vm.TransportElapsedText.Should().Be("0:20");

        // Out-of-range targets clamp inside the track instead of wrapping or throwing.
        await vm.SeekToSecondsAsync(500);
        runtime.SampleFrame().RawPosition.TotalSeconds.Should().BeLessThan(DemoSongProvider.LoopDuration.TotalSeconds);
    }

    [Fact]
    public async Task Transport_ScrubbingHoldsThumbUntilCommit_AndKeyboardStepsSeekDirectly()
    {
        await using var runtime = await StudioTestHost.CreateStartedControllerAsync(StudioTestHost.SeenTipSettings);
        using var vm = new StageViewModel(runtime, clock: new ManualClock(Summer));
        vm.ApplySnapshot(runtime.SampleFrame());
        vm.RefreshTransport();

        vm.BeginScrub();
        vm.IsScrubbing.Should().BeTrue();
        vm.TransportPositionSeconds = 30;
        vm.TransportElapsedText.Should().Be("0:30", "the label previews the drag target");

        vm.RefreshTransport();
        vm.TransportPositionSeconds.Should().Be(30, "live samples never yank the thumb back mid-drag");
        runtime.SampleFrame().RawPosition.TotalSeconds.Should().BeLessThan(25, "nothing seeks until the drag ends");

        await vm.CommitScrubAsync();
        vm.IsScrubbing.Should().BeFalse();
        runtime.SampleFrame().RawPosition.TotalSeconds.Should().BeApproximately(30, 0.5);

        // Arrow keys on the focused scrubber move the value without a drag: seek straight away.
        vm.TransportPositionSeconds = 12;
        await Task.Delay(80);
        runtime.SampleFrame().RawPosition.TotalSeconds.Should().BeApproximately(12, 0.5);
    }

    [Fact]
    public async Task Transport_LiveSessionSeeksThroughTheMediaProvider()
    {
        var media = Substitute.For<IMediaSessionProvider>();
        var track = new TitleNormalizer().CreateIdentity("Live Song", "Artist", "Album", TimeSpan.FromMinutes(3));
        media.CurrentSession.Returns(new MediaSessionSnapshot(
            "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify",
            MediaPlayerKind.Spotify,
            MediaItemKind.Music,
            MediaPlaybackState.Playing,
            track,
            TimeSpan.FromSeconds(1),
            TimeSpan.Zero,
            track.Duration,
            1.0,
            DateTimeOffset.UtcNow,
            null));
        media.TrySeekAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(true);

        await using var runtime = await StudioTestHost.CreateStartedControllerAsync(
            StudioTestHost.SeenTipSettings, demo: false, media: media);

        (await runtime.SeekAsync(TimeSpan.FromSeconds(42))).Should().BeTrue();
        await media.Received(1).TrySeekAsync(TimeSpan.FromSeconds(42), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(5.9, "0:05")]
    [InlineData(65, "1:05")]
    [InlineData(3599, "59:59")]
    [InlineData(3600, "1:00:00")]
    [InlineData(-3, "0:00")]
    public void TransportFormatter_UsesMinutesAndHours(double seconds, string expected)
    {
        TransportFormatter.Format(TimeSpan.FromSeconds(seconds)).Should().Be(expected);
    }

    // ---------- Style browser ----------

    [Fact]
    public async Task StyleBrowser_SearchFiltersNamesCategoriesAndCapabilities_AndClears()
    {
        await using var runtime = await StudioTestHost.CreateStartedControllerAsync(StudioTestHost.SeenTipSettings);
        using var vm = new StageViewModel(runtime, clock: new ManualClock(Summer));
        vm.ApplySnapshot(runtime.SampleFrame());

        vm.StyleSearchText = "dome";
        vm.HasStyleSearch.Should().BeTrue();
        vm.FilteredStyleCards.Select(c => c.StyleId).Should().Equal(OverlayStyleId.DomeGrid, OverlayStyleId.DomeGridVisual);

        vm.StyleSearchText = "geometry";
        vm.FilteredStyleCards.Select(c => c.StyleId).Should().Equal(
            OverlayStyleId.Constellation, OverlayStyleId.SpidersWeb, OverlayStyleId.NodeLine);

        vm.StyleSearchText = "zzz";
        vm.IsFilterEmpty.Should().BeTrue();
        vm.StyleBrowserEmptyMessage.Should().Contain("zzz");

        vm.ClearStyleSearchCommand.Execute(null);
        vm.StyleSearchText.Should().BeEmpty();
        vm.HasStyleSearch.Should().BeFalse();
        vm.FilteredStyleCards.Should().HaveCount(StyleCatalog.All.Length);
        vm.StyleBrowserCountText.Should().Be($"{StyleCatalog.All.Length} styles");
    }

    [Fact]
    public async Task StyleBrowser_3DStageFilter_CombinesWithSearch()
    {
        await using var runtime = await StudioTestHost.CreateStartedControllerAsync(StudioTestHost.SeenTipSettings);
        using var vm = new StageViewModel(runtime, clock: new ManualClock(Summer));
        vm.ApplySnapshot(runtime.SampleFrame());

        vm.SetStyleFilterCommand.Execute("3D Stage");
        vm.IsFilter3D.Should().BeTrue();
        vm.IsFilterAll.Should().BeFalse();
        vm.FilteredStyleCards.Select(c => c.StyleId).Should().Equal(
            OverlayStyleId.KineticWall, OverlayStyleId.DomeGrid, OverlayStyleId.DomeGridVisual,
            OverlayStyleId.LyricFlow, OverlayStyleId.LyricFlowVisual);
        vm.FilteredStyleCards.Should().OnlyContain(c => c.Is3DStage);

        vm.StyleSearchText = "visual";
        vm.FilteredStyleCards.Select(c => c.StyleId).Should().Equal(
            OverlayStyleId.DomeGridVisual, OverlayStyleId.LyricFlowVisual);
        vm.StyleBrowserCountText.Should().Be($"2 of {StyleCatalog.All.Length} styles");

        vm.SetStyleFilterCommand.Execute("All");
        vm.StyleSearchText = string.Empty;
        vm.FilteredStyleCards.Should().HaveCount(StyleCatalog.All.Length);
    }

    [Fact]
    public async Task StyleBrowser_AndSettingsDrawer_AreExclusive_AndEscapeCascades()
    {
        await using var runtime = await StudioTestHost.CreateStartedControllerAsync(StudioTestHost.SeenTipSettings);
        using var vm = new StageViewModel(runtime, clock: new ManualClock(Summer));
        vm.ApplySnapshot(runtime.SampleFrame());

        vm.IsFullscreen = true;
        vm.ToggleSettingsDrawerCommand.Execute(null);
        vm.IsSettingsDrawerOpen.Should().BeTrue();

        vm.ToggleStyleBrowserCommand.Execute(null);
        vm.IsStyleBrowserOpen.Should().BeTrue();
        vm.IsSettingsDrawerOpen.Should().BeFalse("only one side drawer at a time");

        vm.TogglePopoverCommand.Execute("SyncOffset");
        vm.IsSyncPopoverOpen.Should().BeTrue();
        vm.IsAnyPopoverOpen.Should().BeTrue();

        vm.ExitFullscreenCommand.Execute(null);
        vm.IsAnyPopoverOpen.Should().BeFalse();
        vm.IsStyleBrowserOpen.Should().BeTrue();

        vm.ExitFullscreenCommand.Execute(null);
        vm.IsStyleBrowserOpen.Should().BeFalse();
        vm.IsFullscreen.Should().BeTrue();

        vm.ToggleSettingsDrawerCommand.Execute(null);
        vm.IsStyleBrowserOpen.Should().BeFalse();
        vm.ExitFullscreenCommand.Execute(null);
        vm.IsSettingsDrawerOpen.Should().BeFalse();
        vm.IsFullscreen.Should().BeTrue();

        vm.ExitFullscreenCommand.Execute(null);
        vm.IsFullscreen.Should().BeFalse();
    }

    // ---------- Tabbed settings ----------

    [Fact]
    public async Task SettingsTabs_SelectByNameOrEnum_AndOpenDrawerAtTab()
    {
        await using var runtime = await StudioTestHost.CreateStartedControllerAsync(StudioTestHost.SeenTipSettings);
        using var vm = new StageViewModel(runtime, clock: new ManualClock(Summer));
        vm.ApplySnapshot(runtime.SampleFrame());

        vm.SelectedSettingsTab.Should().Be(StudioSettingsTab.StyleAndStage);
        vm.IsStageTabSelected.Should().BeTrue();
        vm.SettingsTabTitle.Should().Be("Style & Stage");

        vm.SelectSettingsTabCommand.Execute("AudioAndSync");
        vm.IsAudioTabSelected.Should().BeTrue();
        vm.IsStageTabSelected.Should().BeFalse();
        vm.SettingsTabTitle.Should().Be("Audio & Sync");

        vm.SelectSettingsTabCommand.Execute(StudioSettingsTab.OverlayAndDisplay);
        vm.IsOverlayTabSelected.Should().BeTrue();
        vm.SettingsTabTitle.Should().Be("Overlay & Display");

        vm.OpenSettingsTabCommand.Execute(StudioSettingsTab.AppearanceAndHotkeys);
        vm.IsSettingsDrawerOpen.Should().BeTrue();
        vm.IsAppearanceTabSelected.Should().BeTrue();
        vm.SettingsTabTitle.Should().Be("Appearance & Hotkeys");

        vm.ToggleSettingsDrawerCommand.Execute(null);
        vm.ToggleSettingsDrawerCommand.Execute(null);
        vm.IsAppearanceTabSelected.Should().BeTrue("re-opening the drawer keeps the last tab");
    }

    // ---------- Stage status ----------

    [Theory]
    [InlineData(true, true, LyricsStatus.Synced, StageStatusKind.None)]
    [InlineData(true, false, LyricsStatus.NotFound, StageStatusKind.None)]
    [InlineData(false, false, LyricsStatus.Loading, StageStatusKind.WaitingForPlayer)]
    [InlineData(false, true, LyricsStatus.Loading, StageStatusKind.Loading)]
    [InlineData(false, true, LyricsStatus.Synced, StageStatusKind.None)]
    [InlineData(false, true, LyricsStatus.Instrumental, StageStatusKind.Instrumental)]
    [InlineData(false, true, LyricsStatus.NotFound, StageStatusKind.NoSyncedLyrics)]
    [InlineData(false, true, LyricsStatus.PlainOnly, StageStatusKind.NoSyncedLyrics)]
    [InlineData(false, true, LyricsStatus.Error, StageStatusKind.LyricsError)]
    public void StageStatusResolver_MapsPlaybackAndLyricsStates(bool isDemo, bool hasTrack, LyricsStatus status, StageStatusKind expected)
    {
        StageStatusResolver.Resolve(isDemo, hasTrack, status).Should().Be(expected);
    }

    [Fact]
    public async Task StatusCard_WaitingForPlayer_ExplainsAutoDetectAndOffersDemo()
    {
        await using var runtime = await StudioTestHost.CreateStartedControllerAsync(StudioTestHost.SeenTipSettings, demo: false);
        using var vm = new StageViewModel(runtime, clock: new ManualClock(Summer));
        vm.ApplySnapshot(runtime.SampleFrame());

        vm.StageStatus.Should().Be(StageStatusKind.WaitingForPlayer);
        vm.ShowStatusCard.Should().BeTrue();
        vm.StatusTitle.Should().Be("Waiting for music");
        vm.StatusMessage.Should().Contain("media controls");
        vm.ShowStatusDemoAction.Should().BeTrue();
        vm.ShowStatusRetryAction.Should().BeFalse();
        vm.ShowStatusLoadLrcAction.Should().BeFalse();

        vm.ToggleDemoModeCommand.Execute(null);
        await StudioTestHost.SettleAsync(vm, runtime);
        vm.StageStatus.Should().Be(StageStatusKind.None);
        vm.ShowStatusCard.Should().BeFalse();
    }

    // ---------- First-run tip ----------

    [Fact]
    public async Task WelcomeTip_ShowsOnceOnFreshProfile_AndDismissPersists()
    {
        await using var runtime = await StudioTestHost.CreateStartedControllerAsync();
        using var vm = new StageViewModel(runtime, clock: new ManualClock(Summer));
        vm.ApplySnapshot(runtime.SampleFrame());

        vm.ShowWelcomeTip.Should().BeTrue();
        vm.WelcomeTipText.Should().Contain("Ctrl+Shift+L");

        vm.IsFullscreen = true;
        vm.ShowWelcomeTip.Should().BeFalse("the tip never covers the fullscreen stage");
        vm.IsFullscreen = false;

        vm.DismissWelcomeTipCommand.Execute(null);
        vm.ShowWelcomeTip.Should().BeFalse();

        await StudioTestHost.SettleAsync(vm, runtime);
        runtime.SampleFrame().Settings.HasSeenWelcomeTip.Should().BeTrue();

        using var reopened = new StageViewModel(runtime, clock: new ManualClock(Summer));
        reopened.ShowWelcomeTip.Should().BeFalse();
    }

    // ---------- Click-through lock + hotkeys ----------

    [Fact]
    public async Task ClickThroughLock_DefaultsLocked_AndTogglesThroughSettings()
    {
        AppSettings.Default.OverlayClickThroughLocked.Should().BeTrue();

        await using var runtime = await StudioTestHost.CreateStartedControllerAsync(StudioTestHost.SeenTipSettings);
        using var vm = new StageViewModel(runtime, clock: new ManualClock(Summer));
        vm.ApplySnapshot(runtime.SampleFrame());

        vm.IsClickThroughLocked.Should().BeTrue();
        vm.ClickThroughStatusText.Should().Contain("locked");

        vm.ToggleClickThroughLockCommand.Execute(null);
        await StudioTestHost.SettleAsync(vm, runtime);

        runtime.SampleFrame().Settings.OverlayClickThroughLocked.Should().BeFalse();
        vm.IsClickThroughLocked.Should().BeFalse();
        vm.ClickThroughStatusText.Should().Contain("Unlocked");
    }

    [Fact]
    public async Task Hotkeys_NewActionsGetDefaults_AndMergeIntoOlderProfiles()
    {
        var defaults = AppSettings.CreateDefaultHotkeys();
        defaults[HotkeyAction.ToggleClickThroughLock].Should().Be("Ctrl+Shift+K");
        defaults.Should().ContainKey(HotkeyAction.ToggleDemo);

        var older = AppSettings.Default with
        {
            GlobalHotkeys = ImmutableDictionary<HotkeyAction, string>.Empty
                .Add(HotkeyAction.ToggleLyrics, "Ctrl+Shift+L")
                .Add(HotkeyAction.OffsetLater, string.Empty)
        };

        var normalized = older.ValidateAndNormalize();
        normalized.GlobalHotkeys[HotkeyAction.ToggleClickThroughLock].Should().Be("Ctrl+Shift+K");
        normalized.GlobalHotkeys[HotkeyAction.OffsetLater].Should().BeEmpty("an explicit unbind stays unbound");

        await using var runtime = await StudioTestHost.CreateStartedControllerAsync(StudioTestHost.SeenTipSettings);
        using var vm = new StageViewModel(runtime, clock: new ManualClock(Summer));
        vm.HotkeyRows.Select(r => r.Action).Should().Contain([HotkeyAction.ToggleClickThroughLock, HotkeyAction.ToggleDemo]);
    }

    // ---------- 760x600 floor ----------

    [Fact]
    public void StudioLayout_MinimumWindow_KeepsHeaderDockAndLyricsUnsqueezed()
    {
        StudioLayout.MinWindowWidth.Should().Be(760);
        StudioLayout.MinWindowHeight.Should().Be(600);

        StudioLayout.ShouldDockSettings(StudioLayout.MinWindowWidth).Should().BeFalse();
        StudioLayout.ShouldDockSettings(1180).Should().BeTrue();
        StudioLayout.StageWidth(StudioLayout.DockSettingsMinWindowWidth, settingsDocked: true)
            .Should().BeGreaterThanOrEqualTo(StudioLayout.MinWindowWidth, "docking never squeezes the stage below the floor");

        var stage = StudioLayout.StageWidth(StudioLayout.MinWindowWidth, settingsDocked: false);
        StudioLayout.DockWidth(stage).Should().BeLessThanOrEqualTo(stage - (2 * StudioLayout.EdgeMargin));
        StudioLayout.DockTrackInfoWidth(stage).Should().BeGreaterThanOrEqualTo(StudioLayout.DockTrackInfoMinWidth);
        StudioLayout.DockSideColumnWidth(stage).Should().BeGreaterThanOrEqualTo(StudioLayout.DockRightClusterWidth,
            "the sync pill and Styles trigger fit beside the centred transport");
        StudioLayout.HeaderRequiredWidth.Should().BeLessThanOrEqualTo(stage - (2 * StudioLayout.EdgeMargin));

        StudioLayout.LyricSafeHeight(StudioLayout.MinWindowHeight, fullscreen: false).Should().BeGreaterThanOrEqualTo(300);
        StudioLayout.StyleBrowserWidth(StudioLayout.MinWindowWidth).Should().BeLessThanOrEqualTo(StudioLayout.MinWindowWidth - 240);
        StudioLayout.OverlayDrawerWidth(StudioLayout.MinWindowWidth).Should().BeLessThanOrEqualTo(StudioLayout.MinWindowWidth - 64);
    }
}
