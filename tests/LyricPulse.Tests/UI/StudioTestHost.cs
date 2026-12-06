using LyricPulse.Core.Abstractions;
using LyricPulse.Core.Lyrics;
using LyricPulse.Core.Models;
using LyricPulse.Core.Runtime;
using LyricPulse.Core.Visuals;
using LyricPulse.UI.ViewModels;
using NSubstitute;

namespace LyricPulse.Tests.UI;

/// <summary>Shared runtime + clock scaffolding for the Studio revamp view-model tests.</summary>
internal static class StudioTestHost
{
    /// <summary>Settings for a profile that has already seen the first-run tip, so the HUD is not pinned by it.</summary>
    public static AppSettings SeenTipSettings => AppSettings.Default with { HasSeenWelcomeTip = true };

    public static async Task<OverlayRuntimeController> CreateStartedControllerAsync(
        AppSettings? initialSettings = null,
        bool demo = true,
        IMediaSessionProvider? media = null)
    {
        media ??= Substitute.For<IMediaSessionProvider>();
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
        if (demo)
        {
            await controller.SetDemoModeAsync(true);
        }

        return controller;
    }

    /// <summary>Lets fire-and-forget settings writes land, then pumps the latest snapshot into the view model.</summary>
    public static async Task SettleAsync(StageViewModel vm, OverlayRuntimeController runtime)
    {
        await Task.Delay(80);
        vm.ApplySnapshot(runtime.SampleFrame());
    }
}

/// <summary>Deterministic, manually advanced clock.</summary>
internal sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public void Advance(TimeSpan delta) => _now += delta;
}
