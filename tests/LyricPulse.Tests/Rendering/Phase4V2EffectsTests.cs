using System.Collections.Immutable;
using AwesomeAssertions;
using LyricPulse.Core.Audio;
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

public sealed class Phase4V2EffectsTests
{
    private static AudioFrameMetrics CreateLiveAudioMetrics()
    {
        var bands = new float[AudioFrameMetrics.BandCount];
        for (var i = 0; i < bands.Length; i++)
        {
            bands[i] = Math.Clamp(0.35f + (0.55f * MathF.Sin((i * 0.45f) + 0.3f)), 0.15f, 0.95f);
        }

        return new AudioFrameMetrics(
            BassEnergy: 0.78f,
            MidEnergy: 0.56f,
            TrebleEnergy: 0.42f,
            OverallLevel: 0.64f,
            BeatPulse: 0.85f,
            IsLiveAudioActive: true,
            SpectrumBands: ImmutableArray.Create(bands));
    }

    private static FrameRenderPacket CreatePacket(
        AppSettings settings,
        StageRenderSurfaceMode surfaceMode,
        AudioFrameMetrics? audio = null,
        bool bottomFadeToBlack = false)
    {
        var doc = new DemoSongProvider(new LyricsParser(), new TitleNormalizer()).GetDemoDocument();
        var pos = TimeSpan.FromSeconds(3.2);
        var snap = new OverlayPlaybackSnapshot(
            Track: doc.Track,
            Document: doc,
            LyricsStatus: LyricsStatus.Synced,
            PlaybackState: MediaPlaybackState.Playing,
            PlayerKind: MediaPlayerKind.Spotify,
            SourceAppUserModelId: "Spotify.exe",
            RawPosition: pos,
            EffectivePosition: pos,
            ActiveSlice: ActiveLyricSlice.Resolve(doc, pos),
            ActivePalette: AlbumAccentPalette.DemoNeonHorizon,
            TargetPalette: AlbumAccentPalette.DemoNeonHorizon,
            TimingOffset: new TimingOffsetState(doc.Track.CacheKey, TimeSpan.Zero, false),
            Settings: settings,
            IsPlaying: true,
            IsDemoMode: true,
            IsFullscreenHidden: false,
            PausedSinceUtc: null,
            LastOffsetNudgeUtc: null,
            TrackGeneration: 1,
            SeekGeneration: 0,
            IsOsReducedMotion: false,
            OffsetGeneration: 0,
            IsStageWindowOpen: true,
            AudioMetrics: audio);

        return OverlayFrameAdapter.FromPlaybackSnapshot(
            snap,
            viewportWidthDip: 640f,
            viewportHeightDip: 360f,
            renderScaling: 1.0f,
            renderTimeSeconds: 2.4,
            deltaSeconds: 1f / 60f,
            surfaceMode: surfaceMode,
            bottomFadeToBlack: bottomFadeToBlack);
    }

    private static int CountLitPixels(SKBitmap bitmap, out long signature)
    {
        var count = 0;
        long sig = 17;
        for (var y = 0; y < bitmap.Height; y += 2)
        {
            for (var x = 0; x < bitmap.Width; x += 2)
            {
                var px = bitmap.GetPixel(x, y);
                if (px.Alpha > 8)
                {
                    count++;
                    sig = unchecked((sig * 31) + (x * 7) + (y * 13) + px.Red + px.Green + px.Blue);
                }
            }
        }

        signature = sig;
        return count;
    }

    [Fact]
    public void EdgeGlowRenderer_AllFourModes_RenderStagePerimeter_AndRespectDesktopOverlayAndBottomFade()
    {
        using var edgeGlow = new EdgeGlowRenderer();
        using var fonts = new FontAssetRegistry();
        using var shaders = new ShaderLibrary();
        using var pool = new OffscreenSurfacePool();
        using var legibility = new LegibilityPipeline();

        var info = new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul);
        var audio = CreateLiveAudioMetrics();

        // Off emits zero pixels
        using (var surf = SKSurface.Create(info))
        {
            surf.Canvas.Clear(SKColors.Transparent);
            var pkt = CreatePacket(AppSettings.Default with { EdgeGlowMode = EdgeGlowMode.Off }, StageRenderSurfaceMode.StageCanvas, audio);
            var ctx = new StyleRenderContext(surf.Canvas, null, fonts, shaders, pool, legibility, pkt, false, false);
            edgeGlow.Render(in ctx);
            using var bmp = SKBitmap.FromImage(surf.Snapshot());
            CountLitPixels(bmp, out _).Should().Be(0);
        }

        // SoftAmbient, BeatPulse, NeonRim render perimeter glow on StageCanvas
        foreach (var mode in new[] { EdgeGlowMode.SoftAmbient, EdgeGlowMode.BeatPulse, EdgeGlowMode.NeonRim })
        {
            using var surf = SKSurface.Create(info);
            surf.Canvas.Clear(SKColors.Transparent);
            var pkt = CreatePacket(
                AppSettings.Default with { EdgeGlowMode = mode, EdgeGlowIntensity = 1.0f },
                StageRenderSurfaceMode.StageCanvas,
                audio,
                bottomFadeToBlack: false);
            var ctx = new StyleRenderContext(surf.Canvas, null, fonts, shaders, pool, legibility, pkt, false, false);
            edgeGlow.Render(in ctx);
            using var bmp = SKBitmap.FromImage(surf.Snapshot());
            bmp.GetPixel(1, 1).Alpha.Should().BeGreaterThan(0);
            bmp.GetPixel(320, 358).Alpha.Should().BeGreaterThan(0);
            bmp.GetPixel(320, 180).Alpha.Should().Be(0); // Center remains unobstructed
        }

        // BottomFadeToBlack suppresses bottom rim on NeonRim
        using (var fadeSurf = SKSurface.Create(info))
        {
            fadeSurf.Canvas.Clear(SKColors.Transparent);
            var pkt = CreatePacket(
                AppSettings.Default with { EdgeGlowMode = EdgeGlowMode.NeonRim, EdgeGlowIntensity = 1.0f },
                StageRenderSurfaceMode.StageCanvas,
                audio,
                bottomFadeToBlack: true);
            var ctx = new StyleRenderContext(fadeSurf.Canvas, null, fonts, shaders, pool, legibility, pkt, false, false);
            edgeGlow.Render(in ctx);
            using var bmp = SKBitmap.FromImage(fadeSurf.Snapshot());
            bmp.GetPixel(320, 359).Alpha.Should().Be(0);
        }

        // DesktopOverlay skips edge glow completely so transparent corners remain alpha=0
        using (var desktopSurf = SKSurface.Create(info))
        {
            desktopSurf.Canvas.Clear(SKColors.Transparent);
            var pkt = CreatePacket(
                AppSettings.Default with { EdgeGlowMode = EdgeGlowMode.NeonRim, EdgeGlowIntensity = 1.2f },
                StageRenderSurfaceMode.DesktopOverlay,
                audio);
            var ctx = new StyleRenderContext(desktopSurf.Canvas, null, fonts, shaders, pool, legibility, pkt, false, false);
            edgeGlow.Render(in ctx);
            using var bmp = SKBitmap.FromImage(desktopSurf.Snapshot());
            CountLitPixels(bmp, out _).Should().Be(0);
        }
    }

    [Fact]
    public void EdgeGlowRenderer_NeonRush_DrawsChasingBeamsAndRespectsOverlayAndBottomFade()
    {
        using var edgeGlow = new EdgeGlowRenderer();
        using var fonts = new FontAssetRegistry();
        using var shaders = new ShaderLibrary();
        using var pool = new OffscreenSurfacePool();
        using var legibility = new LegibilityPipeline();

        var info = new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul);
        var audio = CreateLiveAudioMetrics();

        // Fullscreen / closed perimeter renders vivid beams while keeping center & interior purely unobstructed
        using (var surf = SKSurface.Create(info))
        {
            surf.Canvas.Clear(SKColors.Transparent);
            var pkt = CreatePacket(
                AppSettings.Default with { EdgeGlowMode = EdgeGlowMode.NeonRush, EdgeGlowIntensity = 1.0f },
                StageRenderSurfaceMode.StageCanvas,
                audio,
                bottomFadeToBlack: false);
            var ctx = new StyleRenderContext(surf.Canvas, null, fonts, shaders, pool, legibility, pkt, false, false);
            edgeGlow.Render(in ctx);
            using var bmp = SKBitmap.FromImage(surf.Snapshot());
            CountLitPixels(bmp, out _).Should().BeGreaterThan(200);
            bmp.GetPixel(320, 180).Alpha.Should().Be(0);
            bmp.GetPixel(220, 180).Alpha.Should().Be(0);
            bmp.GetPixel(420, 180).Alpha.Should().Be(0);
        }

        // Windowed Top-U perimeter preserves bottomFadeToBlack so bottom row remains alpha=0
        using (var fadeSurf = SKSurface.Create(info))
        {
            fadeSurf.Canvas.Clear(SKColors.Transparent);
            var pkt = CreatePacket(
                AppSettings.Default with { EdgeGlowMode = EdgeGlowMode.NeonRush, EdgeGlowIntensity = 1.0f },
                StageRenderSurfaceMode.StageCanvas,
                audio,
                bottomFadeToBlack: true);
            var ctx = new StyleRenderContext(fadeSurf.Canvas, null, fonts, shaders, pool, legibility, pkt, false, false);
            edgeGlow.Render(in ctx);
            using var bmp = SKBitmap.FromImage(fadeSurf.Snapshot());
            bmp.GetPixel(320, 359).Alpha.Should().Be(0);
        }

        // DesktopOverlay skips edge glow completely
        using (var desktopSurf = SKSurface.Create(info))
        {
            desktopSurf.Canvas.Clear(SKColors.Transparent);
            var pkt = CreatePacket(
                AppSettings.Default with { EdgeGlowMode = EdgeGlowMode.NeonRush, EdgeGlowIntensity = 1.2f },
                StageRenderSurfaceMode.DesktopOverlay,
                audio);
            var ctx = new StyleRenderContext(desktopSurf.Canvas, null, fonts, shaders, pool, legibility, pkt, false, false);
            edgeGlow.Render(in ctx);
            using var bmp = SKBitmap.FromImage(desktopSurf.Snapshot());
            CountLitPixels(bmp, out _).Should().Be(0);
        }

        // Adjustable EdgeGlowThickness increases beam footprint while keeping center unobstructed
        int thinCount;
        int thickCount;
        using (var thinSurf = SKSurface.Create(info))
        {
            thinSurf.Canvas.Clear(SKColors.Transparent);
            var pkt = CreatePacket(
                AppSettings.Default with { EdgeGlowMode = EdgeGlowMode.NeonRush, EdgeGlowIntensity = 1.0f, EdgeGlowThickness = 0.45f, EdgeGlowSpeed = 0.50f },
                StageRenderSurfaceMode.StageCanvas,
                audio,
                bottomFadeToBlack: false);
            var ctx = new StyleRenderContext(thinSurf.Canvas, null, fonts, shaders, pool, legibility, pkt, false, false);
            edgeGlow.Render(in ctx);
            using var bmp = SKBitmap.FromImage(thinSurf.Snapshot());
            thinCount = CountLitPixels(bmp, out _);
            bmp.GetPixel(320, 180).Alpha.Should().Be(0);
        }

        using (var thickSurf = SKSurface.Create(info))
        {
            thickSurf.Canvas.Clear(SKColors.Transparent);
            var pkt = CreatePacket(
                AppSettings.Default with { EdgeGlowMode = EdgeGlowMode.NeonRush, EdgeGlowIntensity = 1.0f, EdgeGlowThickness = 2.20f, EdgeGlowSpeed = 0.50f },
                StageRenderSurfaceMode.StageCanvas,
                audio,
                bottomFadeToBlack: false);
            var ctx = new StyleRenderContext(thickSurf.Canvas, null, fonts, shaders, pool, legibility, pkt, false, false);
            edgeGlow.Render(in ctx);
            using var bmp = SKBitmap.FromImage(thickSurf.Snapshot());
            thickCount = CountLitPixels(bmp, out _);
            bmp.GetPixel(320, 180).Alpha.Should().Be(0);
        }

        thickCount.Should().BeGreaterThan(thinCount);

        // Full StageCanvas router pipeline with NeonRush + PureBlack clears backdrop to true #000000 pitch black
        using var router = new LyricStyleRouter();
        using var pitchSurf = SKSurface.Create(info);
        var stagePkt = CreatePacket(
            AppSettings.Default with
            {
                EdgeGlowMode = EdgeGlowMode.NeonRush,
                StageBackdropMode = StageBackdropMode.PureBlack,
                AudioVisualizerMode = AudioVisualizerMode.None,
                ScrimIntensity = ScrimIntensity.Strong
            },
            StageRenderSurfaceMode.StageCanvas,
            audio,
            bottomFadeToBlack: false);
        stagePkt.Palette.ScrimTint.Should().Be(new RgbColor(0, 0, 0));
        var emptyScenePkt = stagePkt with
        {
            PlaybackSnapshot = stagePkt.PlaybackSnapshot! with { PlaybackState = MediaPlaybackState.Stopped }
        };
        router.AdvancePhysics(in emptyScenePkt);
        var routerCtx = new StyleRenderContext(pitchSurf.Canvas, null, fonts, shaders, pool, legibility, emptyScenePkt, false, false);
        router.Render(in routerCtx);
        using var pitchBmp = SKBitmap.FromImage(pitchSurf.Snapshot());
        var centerPx = pitchBmp.GetPixel(320, 180);
        centerPx.Red.Should().Be(0);
        centerPx.Green.Should().Be(0);
        centerPx.Blue.Should().Be(0);
        centerPx.Alpha.Should().Be(255);
    }

    [Fact]
    public void EdgeGlowRenderer_EveryMode_DrawsALitFilamentOnTheBezel_AndNeonRushSendsCometsAroundIt()
    {
        using var fonts = new FontAssetRegistry();
        using var shaders = new ShaderLibrary();
        using var pool = new OffscreenSurfacePool();
        using var legibility = new LegibilityPipeline();
        var info = new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul);
        var audio = CreateLiveAudioMetrics();

        SKBitmap RenderMode(EdgeGlowMode mode, AudioFrameMetrics? metrics = null)
        {
            using var edgeGlow = new EdgeGlowRenderer();
            using var surf = SKSurface.Create(info);
            surf.Canvas.Clear(SKColors.Black);
            var pkt = CreatePacket(AppSettings.Default with { EdgeGlowMode = mode, EdgeGlowIntensity = 1.0f },
                StageRenderSurfaceMode.StageCanvas, metrics ?? audio, bottomFadeToBlack: false);
            var ctx = new StyleRenderContext(surf.Canvas, null, fonts, shaders, pool, legibility, pkt, false, false);
            edgeGlow.Render(in ctx);
            return SKBitmap.FromImage(surf.Snapshot());
        }

        static int Luma(SKColor c) => ((c.Red * 3) + (c.Green * 6) + c.Blue) / 10;

        foreach (var mode in new[] { EdgeGlowMode.SoftAmbient, EdgeGlowMode.BeatPulse, EdgeGlowMode.NeonRim, EdgeGlowMode.NeonRush })
        {
            using var bmp = RenderMode(mode);
            // A bright line right on the bezel, much brighter than a few pixels in: a lit edge, not just a haze.
            var edge = Luma(bmp.GetPixel(200, 0));
            var inside = Luma(bmp.GetPixel(200, 24));
            edge.Should().BeGreaterThan(mode == EdgeGlowMode.SoftAmbient ? 70 : 120, $"{mode} lights the bezel");
            edge.Should().BeGreaterThan(inside + 40, $"{mode} glow decays inward from the filament");
            Luma(bmp.GetPixel(320, 180)).Should().Be(0);
        }

        // NeonRush in a quiet passage: brightness varies around the rim (travelling comets) but never drops to dark.
        // Sampled just inside the bezel, where the light is not clipped to white.
        var quietBands = ImmutableArray.Create(Enumerable.Repeat(0.05f, AudioFrameMetrics.BandCount).ToArray());
        var quiet = new AudioFrameMetrics(0.06f, 0.05f, 0.04f, 0.05f, 0.0f, true, quietBands);
        using var rush = RenderMode(EdgeGlowMode.NeonRush, quiet);
        var samples = new List<int>();
        for (var x = 40; x < 600; x += 8)
        {
            samples.Add(Luma(rush.GetPixel(x, 4)));
            samples.Add(Luma(rush.GetPixel(x, 355)));
        }

        for (var y = 40; y < 320; y += 8)
        {
            samples.Add(Luma(rush.GetPixel(4, y)));
            samples.Add(Luma(rush.GetPixel(635, y)));
        }

        samples.Min().Should().BeGreaterThan(30, "the whole rim stays lit");
        (samples.Max() - samples.Min()).Should().BeGreaterThan(40, "bright comets travel round the rim");
    }

    [Fact]
    public void EdgeGlowRenderer_NeonRush_HasZeroVisibleStripRidgeAndSmoothInwardFalloff()
    {
        using var edgeGlow = new EdgeGlowRenderer();
        using var fonts = new FontAssetRegistry();
        using var shaders = new ShaderLibrary();
        using var pool = new OffscreenSurfacePool();
        using var legibility = new LegibilityPipeline();

        var info = new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul);
        var audio = CreateLiveAudioMetrics();
        var settings = AppSettings.Default with
        {
            EdgeGlowMode = EdgeGlowMode.NeonRush,
            EdgeGlowIntensity = 1.15f,
            EdgeGlowThickness = 1.35f,
            EdgeGlowSpill = 1.10f
        };

        using var surf = SKSurface.Create(info);
        surf.Canvas.Clear(SKColors.Transparent);
        var pkt = CreatePacket(settings, StageRenderSurfaceMode.StageCanvas, audio, bottomFadeToBlack: false);
        var ctx = new StyleRenderContext(surf.Canvas, null, fonts, shaders, pool, legibility, pkt, false, false);
        edgeGlow.Render(in ctx);

        using var bmp = SKBitmap.FromImage(surf.Snapshot());

        // Top edge inward profile: highest at physical bezel (y=0) and strictly decaying inward (no inner bright strip ridge)
        var aTop0 = bmp.GetPixel(320, 0).Alpha;
        var aTop4 = bmp.GetPixel(320, 4).Alpha;
        var aTop12 = bmp.GetPixel(320, 12).Alpha;
        var aTop28 = bmp.GetPixel(320, 28).Alpha;

        aTop0.Should().BeGreaterThan(60, "outer bezel must emit rich ambient plasma glow");
        aTop4.Should().BeLessThanOrEqualTo((byte)(aTop0 + 2), "no bright inner strip ridge should rise inside the viewport");
        aTop12.Should().BeLessThan(aTop4, "inward Gaussian falloff should diffuse smoothly away from the edge");
        aTop28.Should().BeLessThan(aTop12);

        // Left edge inward profile
        var aLeft0 = bmp.GetPixel(0, 180).Alpha;
        var aLeft4 = bmp.GetPixel(4, 180).Alpha;
        var aLeft14 = bmp.GetPixel(14, 180).Alpha;
        var aLeft32 = bmp.GetPixel(32, 180).Alpha;

        aLeft0.Should().BeGreaterThan(60);
        aLeft4.Should().BeLessThanOrEqualTo((byte)(aLeft0 + 2));
        aLeft14.Should().BeLessThan(aLeft4);
        aLeft32.Should().BeLessThan(aLeft14);

        // Screen center stays completely clear
        bmp.GetPixel(320, 180).Alpha.Should().Be(0);
    }

    [Fact]
    public void EdgeGlowRenderer_NeonRush_AutomaticallySurgesIntensityAndReachOnBeats()
    {
        using var quietGlow = new EdgeGlowRenderer();
        using var beatGlow = new EdgeGlowRenderer();
        using var fonts = new FontAssetRegistry();
        using var shaders = new ShaderLibrary();
        using var pool = new OffscreenSurfacePool();
        using var legibility = new LegibilityPipeline();

        var info = new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul);
        var settings = AppSettings.Default with
        {
            EdgeGlowMode = EdgeGlowMode.NeonRush,
            EdgeGlowAnimation = EdgeGlowAnimationMode.MusicSync,
            EdgeGlowIntensity = 1.0f,
            EdgeGlowThickness = 1.25f,
            EdgeGlowSpill = 1.0f
        };

        var quietBands = ImmutableArray.Create(Enumerable.Repeat(0.05f, AudioFrameMetrics.BandCount).ToArray());
        var quietAudio = new AudioFrameMetrics(0.06f, 0.05f, 0.04f, 0.05f, 0.0f, true, quietBands, DropTrigger: 0f, ClimaxIntensity: 0f, IsClimaxActive: false);

        var heavyBands = ImmutableArray.Create(Enumerable.Repeat(0.88f, AudioFrameMetrics.BandCount).ToArray());
        var heavyBeatAudio = new AudioFrameMetrics(0.92f, 0.72f, 0.68f, 0.84f, 0.96f, true, heavyBands, DropTrigger: 0.85f, ClimaxIntensity: 0.80f, IsClimaxActive: true);

        (int LitCount, long TotalAlpha, byte CenterAlpha) MeasureEnergy(EdgeGlowRenderer renderer, AudioFrameMetrics metrics)
        {
            SKBitmap? lastBmp = null;
            for (var step = 0; step < 6; step++)
            {
                lastBmp?.Dispose();
                using var surf = SKSurface.Create(info);
                surf.Canvas.Clear(SKColors.Transparent);
                var pkt = CreatePacket(settings, StageRenderSurfaceMode.StageCanvas, metrics, bottomFadeToBlack: false) with
                {
                    RenderTimeSeconds = 1.0 + (step * 0.016),
                    DeltaSeconds = 0.016f
                };
                var ctx = new StyleRenderContext(surf.Canvas, null, fonts, shaders, pool, legibility, pkt, false, false);
                renderer.Render(in ctx);
                lastBmp = SKBitmap.FromImage(surf.Snapshot());
            }

            using var bmp = lastBmp!;
            var lit = 0;
            long alphaSum = 0;
            for (var y = 0; y < bmp.Height; y += 2)
            {
                for (var x = 0; x < bmp.Width; x += 2)
                {
                    var a = bmp.GetPixel(x, y).Alpha;
                    if (a > 8)
                    {
                        lit++;
                        alphaSum += a;
                    }
                }
            }

            return (lit, alphaSum, bmp.GetPixel(320, 180).Alpha);
        }

        var quietRes = MeasureEnergy(quietGlow, quietAudio);
        var beatRes = MeasureEnergy(beatGlow, heavyBeatAudio);

        beatRes.TotalAlpha.Should().BeGreaterThan((long)(quietRes.TotalAlpha * 1.55), "heavy beats and drops must automatically surge glow intensity");
        beatRes.LitCount.Should().BeGreaterThan((int)(quietRes.LitCount * 1.25), "heavy beats and drops must automatically expand inward plasma reach");
        beatRes.CenterAlpha.Should().Be(0, "even at peak beat overdrive, screen center remains clear");
    }

    [Fact]
    public void AudioVisualizerRenderer_AllFiveModes_RenderDistinctPixels_AndSkipReducedMotionOrDesktopOverlay()
    {
        using var visualizer = new AudioVisualizerRenderer();
        using var fonts = new FontAssetRegistry();
        using var shaders = new ShaderLibrary();
        using var pool = new OffscreenSurfacePool();
        using var legibility = new LegibilityPipeline();

        var info = new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul);
        var audio = CreateLiveAudioMetrics();
        var modes = new[]
        {
            AudioVisualizerMode.SpectrumBars,
            AudioVisualizerMode.RadialHalo,
            AudioVisualizerMode.FluidWave,
            AudioVisualizerMode.ParticleField,
            AudioVisualizerMode.BassHorizon
        };

        var signatures = new HashSet<long>();
        foreach (var mode in modes)
        {
            using var surf = SKSurface.Create(info);
            surf.Canvas.Clear(SKColors.Transparent);
            var pkt = CreatePacket(
                AppSettings.Default with { AudioVisualizerMode = mode, AudioVisualizerIntensity = 1.0f },
                StageRenderSurfaceMode.StageCanvas,
                audio);
            var ctx = new StyleRenderContext(surf.Canvas, null, fonts, shaders, pool, legibility, pkt, false, false);
            visualizer.Render(in ctx);
            using var bmp = SKBitmap.FromImage(surf.Snapshot());
            CountLitPixels(bmp, out var sig).Should().BeGreaterThan(50, $"{mode} must draw visible visualizer graphics");
            signatures.Add(sig);
        }

        signatures.Should().HaveCount(5, "each of the 5 visualizers should produce distinct geometry");

        // Skips ReducedMotion and DesktopOverlay
        foreach (var (rm, surfMode) in new[] { (true, StageRenderSurfaceMode.StageCanvas), (false, StageRenderSurfaceMode.DesktopOverlay) })
        {
            using var surf = SKSurface.Create(info);
            surf.Canvas.Clear(SKColors.Transparent);
            var pkt = CreatePacket(
                AppSettings.Default with { AudioVisualizerMode = AudioVisualizerMode.SpectrumBars, ReducedMotion = rm },
                surfMode,
                audio);
            var ctx = new StyleRenderContext(surf.Canvas, null, fonts, shaders, pool, legibility, pkt, false, false);
            visualizer.Render(in ctx);
            using var bmp = SKBitmap.FromImage(surf.Snapshot());
            CountLitPixels(bmp, out _).Should().Be(0);
        }
    }

    [Fact]
    public void ReactiveVisualIconRenderer_DrawsAllSixteenConceptsAndFallbackOntoExplicitOffscreenCanvas()
    {
        using var renderer = new ReactiveVisualIconRenderer();
        using var fonts = new FontAssetRegistry();
        using var shaders = new ShaderLibrary();
        using var pool = new OffscreenSurfacePool();
        using var legibility = new LegibilityPipeline();

        var concepts = new[]
        {
            "fire", "heart", "heart_broken", "water", "moon", "sun", "star", "lightning",
            "rain", "music", "clock", "crown", "paper_plane", "eye", "diamond", "flower", "guitar"
        };

        var info = new SKImageInfo(96, 96, SKColorType.Bgra8888, SKAlphaType.Premul);
        var pkt = CreatePacket(AppSettings.Default with { VisualPreference = VisualPreference.Balanced }, StageRenderSurfaceMode.StageCanvas, CreateLiveAudioMetrics());

        foreach (var concept in concepts)
        {
            using var mainSurf = SKSurface.Create(info);
            using var offscreenSurf = SKSurface.Create(info);
            mainSurf.Canvas.Clear(SKColors.Transparent);
            offscreenSurf.Canvas.Clear(SKColors.Transparent);

            var ctx = new StyleRenderContext(mainSurf.Canvas, null, fonts, shaders, pool, legibility, pkt, false, false);
            var match = new WordVisualMatch(VisualKind.Emoji, "✨", "fluent", concept, 1.0f, true, "✨");

            renderer.DrawVisual(offscreenSurf.Canvas, in ctx, match, 48f, 48f, 44f, 1.0f, isActive: true);

            using var offBmp = SKBitmap.FromImage(offscreenSurf.Snapshot());
            using var mainBmp = SKBitmap.FromImage(mainSurf.Snapshot());

            CountLitPixels(offBmp, out _).Should().BeGreaterThan(25, $"concept '{concept}' must draw visible pixels onto explicit offscreen canvas");
            CountLitPixels(mainBmp, out _).Should().Be(0, $"concept '{concept}' must not leak onto context.Canvas when passed explicit canvas");
        }
    }

    [Fact]
    public void StageBackdropRenderer_ResolveBackdropPalette_FallsBackOnlyForMonochromeOrEmptyHash()
    {
        var monochrome = AlbumAccentPalette.Default with { IsMonochromeFallback = true, SourceAlbumHash = "abc123" };
        var noHash = AlbumAccentPalette.Default with { IsMonochromeFallback = false, SourceAlbumHash = string.Empty };
        var richAlbum = new AlbumAccentPalette(
            new RgbColor(0x12, 0xAB, 0xEF),
            new RgbColor(0xEE, 0x34, 0x56),
            new RgbColor(0x90, 0xF0, 0x70),
            new RgbColor(0x10, 0x10, 0x20),
            IsMonochromeFallback: false,
            SourceAlbumHash: "deadbeef");

        var resolvedMono = StageBackdropRenderer.ResolveBackdropPalette(OverlayStyleId.Constellation, monochrome, autoSyncColors: true);
        resolvedMono.IsMonochromeFallback.Should().BeFalse();
        resolvedMono.AccentColor1.Should().NotBe(monochrome.AccentColor1);

        var resolvedNoHash = StageBackdropRenderer.ResolveBackdropPalette(OverlayStyleId.Messages, noHash, autoSyncColors: true);
        resolvedNoHash.AccentColor1.Should().NotBe(noHash.AccentColor1);

        var preserved = StageBackdropRenderer.ResolveBackdropPalette(OverlayStyleId.Fisheye, richAlbum, autoSyncColors: true);
        preserved.Should().Be(richAlbum);
    }
}
