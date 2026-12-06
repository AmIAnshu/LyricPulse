using AwesomeAssertions;
using LyricPulse.Core.Abstractions;
using LyricPulse.Core.Lyrics;
using LyricPulse.Core.Models;
using LyricPulse.Core.Runtime;
using LyricPulse.Core.Visuals;
using LyricPulse.UI.ViewModels;
using NSubstitute;
using Xunit;

namespace LyricPulse.Tests.UI;

public sealed class HolidayThemeTests
{
    [Theory]
    [InlineData(2026, 11, 30, false)]
    [InlineData(2026, 12, 1, true)]
    [InlineData(2026, 12, 25, true)]
    [InlineData(2026, 12, 31, true)]
    [InlineData(2027, 1, 1, true)]
    [InlineData(2027, 1, 6, true)]
    [InlineData(2027, 1, 7, false)]
    [InlineData(2027, 7, 4, false)]
    public void Season_RunsFromFirstOfDecemberThroughEpiphany(int year, int month, int day, bool expected)
    {
        HolidaySeason.IsActive(new DateTime(year, month, day, 23, 59, 0)).Should().Be(expected);
    }

    [Fact]
    public void Season_RespectsUserOptOut()
    {
        var christmas = new DateTime(2026, 12, 25);
        HolidaySeason.ShouldShow(christmas, festiveThemeEnabled: true).Should().BeTrue();
        HolidaySeason.ShouldShow(christmas, festiveThemeEnabled: false).Should().BeFalse();
        HolidaySeason.ShouldShow(new DateTime(2026, 6, 1), festiveThemeEnabled: true).Should().BeFalse();
    }

    [Fact]
    public void FestiveTheme_IsOnByDefault()
    {
        AppSettings.Default.FestiveThemeEnabled.Should().BeTrue();
    }

    [Fact]
    public async Task ViewModel_InSeason_ShowsFestiveCopyAndDecor()
    {
        await using var runtime = await CreateStartedControllerAsync();
        using var vm = new StageViewModel(runtime, clock: new FixedClock(new DateTimeOffset(2026, 12, 24, 20, 0, 0, TimeSpan.Zero)));
        vm.ApplySnapshot(runtime.SampleFrame());

        vm.IsHolidaySeason.Should().BeTrue();
        vm.IsHolidayTheme.Should().BeTrue();
        vm.ShowHolidayDecor.Should().BeTrue();
        vm.HolidayGreeting.Should().Be("Happy Holidays");
        vm.GalleryTitle.Should().Be("Holiday Style Gallery");
        vm.FullscreenButtonLabel.Should().Be("Enter Fullscreen Holiday Party (F11)");
        vm.ShowAllStylesLabel.Should().Be("Unwrap All Styles");
        vm.SelectedBadgeLabel.Should().Contain("Selected");
        vm.EmptyPinnedMessage.Should().Contain("System Tray");

        // Decorations never cover the Fullscreen party stage.
        vm.IsFullscreen = true;
        vm.ShowHolidayDecor.Should().BeFalse();
        vm.IsHolidayTheme.Should().BeTrue();
    }

    [Fact]
    public async Task ViewModel_OutOfSeason_KeepsStandardCopy()
    {
        await using var runtime = await CreateStartedControllerAsync();
        using var vm = new StageViewModel(runtime, clock: new FixedClock(new DateTimeOffset(2026, 8, 15, 12, 0, 0, TimeSpan.Zero)));
        vm.ApplySnapshot(runtime.SampleFrame());

        vm.IsHolidaySeason.Should().BeFalse();
        vm.IsHolidayTheme.Should().BeFalse();
        vm.ShowHolidayDecor.Should().BeFalse();
        vm.HolidayGreeting.Should().BeEmpty();
        vm.GalleryTitle.Should().Be("All styles");
        vm.FullscreenButtonLabel.Should().Be("Enter Fullscreen Party Stage (F11)");
        vm.ShowAllStylesLabel.Should().Be("Show All Styles");
        vm.SelectedBadgeLabel.Should().Be("Selected");
    }

    [Fact]
    public async Task ViewModel_ToggleOff_PersistsAndRevertsCopy()
    {
        await using var runtime = await CreateStartedControllerAsync();
        using var vm = new StageViewModel(runtime, clock: new FixedClock(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero)));
        vm.ApplySnapshot(runtime.SampleFrame());
        vm.IsHolidayTheme.Should().BeTrue();

        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.FestiveThemeEnabled = false;
        await Task.Delay(60);
        vm.ApplySnapshot(runtime.SampleFrame());

        runtime.SampleFrame().Settings.FestiveThemeEnabled.Should().BeFalse();
        vm.IsHolidaySeason.Should().BeTrue();
        vm.IsHolidayTheme.Should().BeFalse();
        vm.GalleryTitle.Should().Be("All styles");
        raised.Should().Contain([nameof(StageViewModel.IsHolidayTheme), nameof(StageViewModel.GalleryTitle), nameof(StageViewModel.ShowHolidayDecor)]);
    }

    [Fact]
    public async Task ViewModel_ReducedMotion_FreezesDecor()
    {
        await using var runtime = await CreateStartedControllerAsync(AppSettings.Default with { ReducedMotion = true });
        using var vm = new StageViewModel(runtime, clock: new FixedClock(new DateTimeOffset(2026, 12, 25, 9, 0, 0, TimeSpan.Zero)));
        vm.ApplySnapshot(runtime.SampleFrame());

        vm.IsHolidayMotionReduced.Should().BeTrue();
    }

    private static async Task<OverlayRuntimeController> CreateStartedControllerAsync(AppSettings? initialSettings = null)
    {
        var media = Substitute.For<IMediaSessionProvider>();
        var lyrics = Substitute.For<ILyricsOrchestrator>();
        var store = Substitute.For<ISettingsStore>();
        store.LoadAsync(Arg.Any<CancellationToken>()).Returns(initialSettings ?? AppSettings.Default);
        store.SaveAsync(Arg.Any<AppSettings>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var offsetStore = Substitute.For<ITrackOffsetStore>();
        offsetStore.TryGetOffsetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((TimeSpan?)null);
        var controller = new OverlayRuntimeController(
            media,
            lyrics,
            new GloveSemanticVisualMatcher(),
            store,
            new TimingOffsetService(offsetStore),
            new DemoSongProvider(new LyricsParser(), new TitleNormalizer()));
        await controller.StartAsync();
        await controller.SetDemoModeAsync(true);
        return controller;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
