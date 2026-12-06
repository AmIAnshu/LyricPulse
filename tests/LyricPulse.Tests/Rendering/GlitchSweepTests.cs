using AwesomeAssertions;
using LyricPulse.Core.Audio;
using LyricPulse.Core.Color;
using LyricPulse.Core.Lyrics;
using LyricPulse.Core.Models;
using LyricPulse.Core.Runtime;
using LyricPulse.Rendering.Fonts;
using LyricPulse.Rendering.Host;
using LyricPulse.Rendering.Legibility;
using LyricPulse.Rendering.Shaders;
using LyricPulse.Rendering.Styles;
using SkiaSharp;
using Xunit;

namespace LyricPulse.Tests.Rendering;

/// <summary>
/// Whole-app render glitch sweep: every style on every surface across the full demo timeline, with seeks,
/// pauses, frame hitches, Reduced Motion and odd viewports. Catches exceptions, non-finite geometry leaking
/// into pixels, DesktopOverlay corner bleed and lyrics vanishing mid-line.
/// </summary>
public sealed class GlitchSweepTests
{
    private static readonly LyricsDocument Demo = new DemoSongProvider(new LyricsParser(), new TitleNormalizer()).GetDemoDocument();

    public static TheoryData<OverlayStyleId, StageRenderSurfaceMode, bool> Matrix()
    {
        var data = new TheoryData<OverlayStyleId, StageRenderSurfaceMode, bool>();
        foreach (var style in Enum.GetValues<OverlayStyleId>())
        {
            foreach (var mode in new[] { StageRenderSurfaceMode.DesktopOverlay, StageRenderSurfaceMode.StageCanvas, StageRenderSurfaceMode.GalleryCard, StageRenderSurfaceMode.ObsBroadcast })
            {
                data.Add(style, mode, false);
                data.Add(style, mode, true);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void FullTimelineWithSeeksPausesAndHitches_RendersCleanly(OverlayStyleId style, StageRenderSurfaceMode mode, bool reducedMotion)
    {
        using var rig = new Rig(mode == StageRenderSurfaceMode.GalleryCard ? 320f : 640f, mode == StageRenderSurfaceMode.GalleryCard ? 200f : 300f);
        var settings = AppSettings.Default with { ActiveStyle = style, ReducedMotion = reducedMotion };

        // Forward play at 60 fps with a few hitches, a backwards seek, a pause and a far forward seek.
        var timeline = new List<(double Position, double Dt, bool Playing)>();
        for (var t = 0.0; t < 12.0; t += 1.0 / 60.0)
        {
            timeline.Add((t, 1.0 / 60.0, true));
        }

        timeline.Add((12.5, 0.5, true));          // hitch
        timeline.Add((4.0, 1.0 / 60.0, true));    // seek back
        for (var i = 0; i < 30; i++)
        {
            timeline.Add((4.0, 1.0 / 60.0, false)); // paused
        }

        timeline.Add((33.9, 1.0 / 60.0, true));   // seek forward to the outro
        for (var t = 33.9; t < 36.5; t += 1.0 / 30.0)
        {
            timeline.Add((t, 1.0 / 30.0, true));
        }

        var renderTime = 5.0;
        var frame = 0;
        foreach (var (position, dt, playing) in timeline)
        {
            renderTime += dt;
            var draw = frame % 9 == 0 || frame == timeline.Count - 1;
            var act = () => rig.Step(settings, mode, position, dt, renderTime, playing, draw);
            act.Should().NotThrow($"{style}/{mode} at {position:0.00}s");

            if (draw && mode == StageRenderSurfaceMode.DesktopOverlay)
            {
                rig.AssertCornersTransparent($"{style} desktop corners at {position:0.00}s");
            }

            frame++;
        }
    }

    [Theory]
    [InlineData(1f, 1f)]
    [InlineData(12f, 900f)]
    [InlineData(120f, 900f)]
    [InlineData(200f, 80f)]
    [InlineData(260f, 60f)]
    [InlineData(3840f, 2160f)]
    public void ExtremeViewports_NeverThrow(float width, float height)
    {
        foreach (var style in Enum.GetValues<OverlayStyleId>())
        {
            using var rig = new Rig(width, height, maxSurface: 640);
            var settings = AppSettings.Default with { ActiveStyle = style };
            for (var i = 0; i < 6; i++)
            {
                var position = 3.0 + (i * 0.4);
                var act = () => rig.Step(settings, StageRenderSurfaceMode.StageCanvas, position, 0.4, 10 + i, true, draw: true);
                act.Should().NotThrow($"{style} at {width}x{height}");
            }
        }
    }

    [Fact]
    public void ActiveLineMidSong_IsVisibleOnDesktopForEveryStyle()
    {
        foreach (var style in Enum.GetValues<OverlayStyleId>())
        {
            using var rig = new Rig(640f, 240f);
            var settings = AppSettings.Default with { ActiveStyle = style };
            for (var i = 0; i < 90; i++)
            {
                var position = 11.0 + (i / 60.0);
                rig.Step(settings, StageRenderSurfaceMode.DesktopOverlay, position, 1.0 / 60.0, 20 + (i / 60.0), true, draw: i == 89);
            }

            rig.CountLitPixels().Should().BeGreaterThan(60, $"{style} must show the line being sung at 12.5 s");
        }
    }

    private sealed class Rig : IDisposable
    {
        private readonly FontAssetRegistry _fonts = new();
        private readonly ShaderLibrary _shaders = new();
        private readonly OffscreenSurfacePool _pool = new();
        private readonly LegibilityPipeline _legibility = new();
        private readonly LyricStyleRouter _router = new();
        private readonly float _width;
        private readonly float _height;
        private readonly SKBitmap _bitmap;
        private readonly SKSurface _surface;

        public Rig(float width, float height, int maxSurface = 4096)
        {
            _width = width;
            _height = height;
            var w = Math.Clamp((int)MathF.Ceiling(width), 1, maxSurface);
            var h = Math.Clamp((int)MathF.Ceiling(height), 1, maxSurface);
            _bitmap = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
            _surface = SKSurface.Create(_bitmap.Info, _bitmap.GetPixels(), _bitmap.RowBytes);
        }

        public void Step(AppSettings settings, StageRenderSurfaceMode mode, double position, double dt, double renderTime, bool playing, bool draw)
        {
            var pos = TimeSpan.FromSeconds(Math.Max(0.0, position));
            var snap = new OverlayPlaybackSnapshot(
                Track: Demo.Track,
                Document: Demo,
                LyricsStatus: LyricsStatus.Synced,
                PlaybackState: playing ? MediaPlaybackState.Playing : MediaPlaybackState.Paused,
                PlayerKind: MediaPlayerKind.Spotify,
                SourceAppUserModelId: "Spotify.exe",
                RawPosition: pos,
                EffectivePosition: pos,
                ActiveSlice: ActiveLyricSlice.Resolve(Demo, pos),
                ActivePalette: AlbumAccentPalette.DemoNeonHorizon,
                TargetPalette: AlbumAccentPalette.DemoNeonHorizon,
                TimingOffset: new TimingOffsetState(Demo.Track.CacheKey, TimeSpan.Zero, false),
                Settings: settings,
                IsPlaying: playing,
                IsDemoMode: true,
                IsFullscreenHidden: false,
                PausedSinceUtc: playing ? null : DateTimeOffset.UtcNow.AddSeconds(-1),
                LastOffsetNudgeUtc: null,
                TrackGeneration: 1,
                SeekGeneration: 0,
                IsOsReducedMotion: false,
                OffsetGeneration: 0,
                IsStageWindowOpen: true,
                AudioMetrics: new AudioFrameMetrics(0.6f, 0.4f, 0.3f, 0.5f, 0.7f, true, [0.2f, 0.5f, 0.8f, 0.4f, 0.6f, 0.3f, 0.7f, 0.1f]));

            var packet = OverlayFrameAdapter.FromPlaybackSnapshot(snap, _width, _height, 1.0f, renderTime, (float)dt, surfaceMode: mode);
            _router.AdvancePhysics(in packet);
            if (!draw)
            {
                return;
            }

            _surface.Canvas.Clear(SKColors.Transparent);
            var save = _surface.Canvas.Save();
            _surface.Canvas.ClipRect(new SKRect(0, 0, _bitmap.Width, _bitmap.Height));
            var ctx = new StyleRenderContext(_surface.Canvas, null, _fonts, _shaders, _pool, _legibility, packet, false, true, true);
            _router.Render(in ctx);
            _surface.Canvas.RestoreToCount(save);
            _surface.Flush();
        }

        public void AssertCornersTransparent(string because)
        {
            var w = _bitmap.Width - 1;
            var h = _bitmap.Height - 1;
            _bitmap.GetPixel(0, 0).Alpha.Should().Be(0, because);
            _bitmap.GetPixel(w, 0).Alpha.Should().Be(0, because);
            _bitmap.GetPixel(0, h).Alpha.Should().Be(0, because);
            _bitmap.GetPixel(w, h).Alpha.Should().Be(0, because);
        }

        public int CountLitPixels()
        {
            var count = 0;
            for (var y = 0; y < _bitmap.Height; y += 2)
            {
                for (var x = 0; x < _bitmap.Width; x += 2)
                {
                    if (_bitmap.GetPixel(x, y).Alpha > 24)
                    {
                        count++;
                    }
                }
            }

            return count;
        }

        public void Dispose()
        {
            _surface.Dispose();
            _bitmap.Dispose();
            _router.Dispose();
            _legibility.Dispose();
            _pool.Dispose();
            _shaders.Dispose();
            _fonts.Dispose();
        }
    }
}
