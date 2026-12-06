using System.Text.Json;
using AwesomeAssertions;
using LyricPulse.Core.Models;
using LyricPulse.Core.Runtime;
using LyricPulse.Core.Serialization;
using LyricPulse.UI.Controls;
using LyricPulse.UI.ViewModels;
using Xunit;

namespace LyricPulse.Tests.UI;

public sealed class HolidayThemeTests
{
    private static readonly DateTimeOffset ChristmasEve = new(2026, 12, 24, 20, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MidAugust = new(2026, 8, 15, 12, 0, 0, TimeSpan.Zero);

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

    [Theory]
    [InlineData(FestiveThemeMode.Auto, 12, 25, true)]
    [InlineData(FestiveThemeMode.Auto, 8, 15, false)]
    [InlineData(FestiveThemeMode.On, 8, 15, true)]
    [InlineData(FestiveThemeMode.On, 12, 25, true)]
    [InlineData(FestiveThemeMode.Off, 12, 25, false)]
    [InlineData(FestiveThemeMode.Off, 8, 15, false)]
    public void ShouldShow_HonorsAutoOnOff(FestiveThemeMode mode, int month, int day, bool expected)
    {
        HolidaySeason.ShouldShow(new DateTime(2026, month, day, 9, 0, 0), mode).Should().Be(expected);
    }

    [Fact]
    public void FestiveTheme_DefaultsToAuto()
    {
        AppSettings.Default.FestiveThemeMode.Should().Be(FestiveThemeMode.Auto);
    }

    [Fact]
    public void LegacyOptOut_MigratesToOff_AndIsNotWrittenBack()
    {
        var legacy = JsonSerializer.Deserialize(
            """{"schemaVersion":1,"festiveThemeEnabled":false}""",
            LyricPulseJsonContext.Default.AppSettings)!;
        var migrated = legacy.ValidateAndNormalize();
        migrated.FestiveThemeMode.Should().Be(FestiveThemeMode.Off);

        var json = JsonSerializer.Serialize(migrated, LyricPulseJsonContext.Default.AppSettings);
        json.Should().NotContain("festiveThemeEnabled");
        json.Should().Contain("\"festiveThemeMode\":\"Off\"");

        var legacyOn = JsonSerializer.Deserialize(
            """{"schemaVersion":1,"festiveThemeEnabled":true}""",
            LyricPulseJsonContext.Default.AppSettings)!.ValidateAndNormalize();
        legacyOn.FestiveThemeMode.Should().Be(FestiveThemeMode.Auto);
    }

    [Fact]
    public async Task ViewModel_InSeason_ShowsFestiveCopyAndDecor()
    {
        await using var runtime = await StudioTestHost.CreateStartedControllerAsync();
        using var vm = new StageViewModel(runtime, clock: new ManualClock(ChristmasEve));
        vm.ApplySnapshot(runtime.SampleFrame());

        vm.IsHolidaySeason.Should().BeTrue();
        vm.IsHolidayTheme.Should().BeTrue();
        vm.IsFestiveAuto.Should().BeTrue();
        vm.ShowHolidayDecor.Should().BeTrue();
        vm.HolidayGreeting.Should().Be("Happy Holidays");
        vm.GalleryTitle.Should().Be("Holiday Style Gallery");
        vm.FullscreenButtonLabel.Should().Be("Enter Fullscreen Holiday Party (F11)");
        vm.ShowAllStylesLabel.Should().Be("Unwrap All Styles");
        vm.SelectedBadgeLabel.Should().Be("Selected");
        vm.EmptyPinnedMessage.Should().Contain("System Tray");
        vm.FestiveModeCaption.Should().Contain("1 Dec");

        // Decorations never clutter the Fullscreen lyric stage.
        vm.IsFullscreen = true;
        vm.ShowHolidayDecor.Should().BeFalse();
        vm.IsHolidayTheme.Should().BeTrue();
    }

    [Fact]
    public async Task ViewModel_OutOfSeason_KeepsStandardCopy()
    {
        await using var runtime = await StudioTestHost.CreateStartedControllerAsync();
        using var vm = new StageViewModel(runtime, clock: new ManualClock(MidAugust));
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
    public async Task ViewModel_OnMode_PreviewsTheSkinOutOfSeason()
    {
        await using var runtime = await StudioTestHost.CreateStartedControllerAsync();
        using var vm = new StageViewModel(runtime, clock: new ManualClock(MidAugust));
        vm.ApplySnapshot(runtime.SampleFrame());

        vm.SelectFestiveModeCommand.Execute("On");
        await StudioTestHost.SettleAsync(vm, runtime);

        runtime.SampleFrame().Settings.FestiveThemeMode.Should().Be(FestiveThemeMode.On);
        vm.IsFestiveOn.Should().BeTrue();
        vm.IsHolidaySeason.Should().BeFalse();
        vm.IsHolidayTheme.Should().BeTrue();
        vm.ShowHolidayDecor.Should().BeTrue();
    }

    [Fact]
    public async Task ViewModel_OffMode_PersistsAndRevertsCopy()
    {
        await using var runtime = await StudioTestHost.CreateStartedControllerAsync();
        using var vm = new StageViewModel(runtime, clock: new ManualClock(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero)));
        vm.ApplySnapshot(runtime.SampleFrame());
        vm.IsHolidayTheme.Should().BeTrue();

        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.SelectFestiveModeCommand.Execute(FestiveThemeMode.Off);
        await StudioTestHost.SettleAsync(vm, runtime);

        runtime.SampleFrame().Settings.FestiveThemeMode.Should().Be(FestiveThemeMode.Off);
        vm.IsFestiveOff.Should().BeTrue();
        vm.IsHolidaySeason.Should().BeTrue();
        vm.IsHolidayTheme.Should().BeFalse();
        vm.GalleryTitle.Should().Be("All styles");
        raised.Should().Contain([nameof(StageViewModel.IsHolidayTheme), nameof(StageViewModel.GalleryTitle), nameof(StageViewModel.ShowHolidayDecor)]);
    }

    [Fact]
    public async Task ViewModel_ReducedMotion_FreezesDecor()
    {
        await using var runtime = await StudioTestHost.CreateStartedControllerAsync(AppSettings.Default with { ReducedMotion = true });
        using var vm = new StageViewModel(runtime, clock: new ManualClock(ChristmasEve));
        vm.ApplySnapshot(runtime.SampleFrame());

        vm.IsHolidayMotionReduced.Should().BeTrue();
    }

    [Fact]
    public void SnowField_KeepsTheLyricBandClear_AndFreezesUnderReducedMotion()
    {
        WinterSnowField.ReadabilityFade(0.52).Should().BeLessThanOrEqualTo(0.35, "flakes thin out where lyrics sit");
        WinterSnowField.ReadabilityFade(0.04).Should().BeGreaterThan(0.9);
        WinterSnowField.ReadabilityFade(0.97).Should().BeGreaterThan(0.9);

        WinterSnowField.SwayAmplitude(1.0).Should().BeGreaterThan(WinterSnowField.SwayAmplitude(0.0), "beats push the wind");
        WinterSnowField.SwayAmplitude(5.0).Should().Be(WinterSnowField.SwayAmplitude(1.0), "beat energy is clamped");

        var field = new WinterSnowField(seed: 1225);
        field.Resize(1180, 820);
        field.Count(WinterSnowLayer.Bokeh).Should().BeInRange(4, 14);
        field.Count(WinterSnowLayer.Crystal).Should().BeGreaterThan(field.Count(WinterSnowLayer.Bokeh));

        var frozenA = field.Sample(seconds: 1.0, beatEnergy: 0.8, animate: false);
        var frozenB = field.Sample(seconds: 9.0, beatEnergy: 0.1, animate: false);
        frozenA.Should().Equal(frozenB, "Reduced Motion renders one still frame");

        var moving = field.Sample(seconds: 9.0, beatEnergy: 0.1, animate: true);
        moving.Should().NotEqual(frozenA);
        moving.Should().OnlyContain(f => f.X >= -40 && f.X <= 1220 && f.Y >= -40 && f.Y <= 860);
    }
}
