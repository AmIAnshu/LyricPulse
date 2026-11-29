using System.Xml.Linq;
using Avalonia;
using AwesomeAssertions;
using LyricPulse.App;
using LyricPulse.App.Platform;
using LyricPulse.Core.Abstractions;
using LyricPulse.Core.Audio;
using LyricPulse.Core.Lyrics;
using LyricPulse.Core.Media;
using LyricPulse.Core.Models;
using LyricPulse.Core.Runtime;
using LyricPulse.Core.Visuals;
using LyricPulse.Rendering.Fonts;
using LyricPulse.Rendering.Host;
using LyricPulse.Rendering.Legibility;
using LyricPulse.Rendering.Shaders;
using LyricPulse.Rendering.Styles;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace LyricPulse.Tests.Platform;

public sealed class Windows11UpgradeTests
{
    [Fact]
    public void Program_SkiaGpuBudgetAndWin32PlatformOptions_MatchWindows11DefaultsAndCliOverrides()
    {
        Program.MaxSkiaGpuResourceBytes.Should().BeGreaterThanOrEqualTo(256L * 1024L * 1024L);

        var defaultLaunch = LaunchOptions.Parse([]);
        defaultLaunch.StartInDemoMode.Should().BeFalse();
        defaultLaunch.RunSmokeTest.Should().BeFalse();
        defaultLaunch.PreferDirectComposition.Should().BeFalse();
        defaultLaunch.PreferWgl.Should().BeFalse();
        defaultLaunch.ForceSoftwareRendering.Should().BeFalse();

        var defaultWin32 = Program.CreateWin32PlatformOptions(defaultLaunch);
        defaultWin32.DpiAwareness.Should().Be(Win32DpiAwareness.PerMonitorDpiAware);
        defaultWin32.RenderingMode.Should().Equal(
            Win32RenderingMode.AngleEgl,
            Win32RenderingMode.Wgl,
            Win32RenderingMode.Software);
        defaultWin32.CompositionMode.Should().Equal(
            Win32CompositionMode.WinUIComposition,
            Win32CompositionMode.DirectComposition,
            Win32CompositionMode.RedirectionSurface);
        defaultWin32.WinUICompositionBackdropCornerRadius.Should().Be(0f);

        var directComp = Program.CreateWin32PlatformOptions(LaunchOptions.Parse(["--direct-comp"]));
        directComp.CompositionMode![0].Should().Be(Win32CompositionMode.DirectComposition);

        var wgl = Program.CreateWin32PlatformOptions(LaunchOptions.Parse(["--wgl"]));
        wgl.RenderingMode![0].Should().Be(Win32RenderingMode.Wgl);

        var software = Program.CreateWin32PlatformOptions(LaunchOptions.Parse(["--software"]));
        software.RenderingMode.Should().Equal(Win32RenderingMode.Software);
        software.CompositionMode![0].Should().Be(Win32CompositionMode.WinUIComposition);
    }

    [Fact]
    public void AppManifest_DeclaresWindows11MaxVersionTestedLeastPrivilegePerMonitorV2SegmentHeapAndLongPathAware()
    {
        var repoRoot = FindRepoRoot();
        var manifestPath = Path.Combine(repoRoot, "src", "LyricPulse.App", "app.manifest");
        File.Exists(manifestPath).Should().BeTrue($"expected manifest at {manifestPath}");

        var doc = XDocument.Load(manifestPath);
        var identity = doc.Descendants().Single(e => e.Name.LocalName == "assemblyIdentity");
        identity.Attribute("version")?.Value.Should().Be("1.3.0.0");

        var execLevel = doc.Descendants().Single(e => e.Name.LocalName == "requestedExecutionLevel");
        execLevel.Attribute("level")?.Value.Should().Be("asInvoker");
        execLevel.Attribute("uiAccess")?.Value.Should().Be("false");

        var maxVersion = doc.Descendants().Single(e => e.Name.LocalName == "maxversiontested");
        maxVersion.Attribute("Id")?.Value.Should().Be("10.0.26100.0");

        doc.Descendants().Single(e => e.Name.LocalName == "dpiAwareness").Value.Should().Be("PerMonitorV2");
        doc.Descendants().Single(e => e.Name.LocalName == "longPathAware").Value.Should().Be("true");
        doc.Descendants().Single(e => e.Name.LocalName == "heapType").Value.Should().Be("SegmentHeap");
    }

    [Fact]
    public void Win32DwmConstantsAndChromeGuards_HandleZeroHandlesSafely()
    {
        Win32Native.DWMWA_SYSTEMBACKDROP_TYPE.Should().Be(38u);
        Win32Native.DWMWCP_DONOTROUND.Should().Be(1);
        Win32Native.DWMWCP_ROUND.Should().Be(2);
        Win32Native.DWMSBT_NONE.Should().Be(1);
        Win32Native.PBT_APMRESUMESUSPEND.Should().Be(0x0007);
        Win32Native.PBT_POWERSETTINGCHANGE.Should().Be(0x8013);

        var interop = new Win32OverlayInterop();
        var act = () =>
        {
            interop.ApplyClickThroughOverlayStyles(0);
            Win32OverlayInterop.ApplyStageWindowDarkChrome(0);
            Win32OverlayInterop.ApplyStageWindowDarkChrome(0, isFullscreenOrMaximized: true);
        };
        act.Should().NotThrow();
    }

    [Fact]
    public async Task BuildServiceProvider_WiresAudioSpectrumProviderIntoOverlayRuntimeController()
    {
        await using var sp = Program.BuildServiceProvider(forHeadlessSmokeTest: true);
        var audioProvider = sp.GetRequiredService<IAudioSpectrumProvider>();
        audioProvider.Should().NotBeNull();

        var runtime = sp.GetRequiredService<OverlayRuntimeController>();
        await runtime.SetDemoModeAsync(true);
        var snap = runtime.SampleFrame();
        snap.EffectiveAudioMetrics.OverallLevel.Should().BeGreaterThan(0.05f);
        snap.EffectiveAudioMetrics.SafeBands.Should().HaveCount(AudioFrameMetrics.BandCount);
    }

    [Fact]
    public void LyricCanvasControl_WithAllowCpuShaders_EnablesShadersReportsCpuFallbackTelemetryAndPurgesOnDpiChange()
    {
        using var fonts = new FontAssetRegistry();
        using var shaders = new ShaderLibrary();
        using var pool = new OffscreenSurfacePool();
        var telemetry = new FrameBudgetTelemetry();
        var spy = new SpySceneRenderer();

        var reducedMotion = false;
        using var control = new LyricCanvasControl(
            fonts,
            shaders,
            telemetry,
            spy,
            packetFactory: (w, h, scale, time, dt) => FrameRenderPacket.CreateDefault(w, h, scale, time, dt) with
            {
                ReducedMotion = reducedMotion
            },
            surfacePool: pool,
            ownsRenderer: false,
            allowCpuShaders: true);

        using var surface = SKSurface.Create(new SKImageInfo(320, 180, SKColorType.Bgra8888, SKAlphaType.Premul));

        // 1. Software fallback (grContext == null) still enables shaders when allowCpuShaders == true
        control.RenderToCanvas(surface.Canvas, grContext: null, 320f, 180f, scaling: 1.0f);
        spy.LastIsGpuBackend.Should().BeFalse();
        spy.LastAllowCpuShaders.Should().BeTrue();
        spy.LastShadersEnabled.Should().BeTrue();
        telemetry.ShaderState.Should().Be(ShaderPipelineState.ActiveCpuFallback);

        // Rent a surface at 1.0x DPI, then transition to 1.5x Windows 11 DPI -> pool must purge stale surface
        _ = pool.RentSurface(OffscreenSurfaceSlot.Bulge, grContext: null, 200, 120);
        pool.GetAllocatedSlotSize(OffscreenSurfaceSlot.Bulge).Should().Be((256, 128));
        pool.IsSlotGpuBacked(OffscreenSurfaceSlot.Bulge).Should().BeFalse();
        pool.HasGpuSurfaces.Should().BeFalse();

        control.RenderToCanvas(surface.Canvas, grContext: null, 320f, 180f, scaling: 1.5f);
        pool.GetAllocatedSlotSize(OffscreenSurfaceSlot.Bulge).Should().Be((0, 0));

        // 2. Explicit user ReducedMotion still disables shaders cleanly
        reducedMotion = true;
        control.RenderToCanvas(surface.Canvas, grContext: null, 320f, 180f, scaling: 1.5f);
        spy.LastShadersEnabled.Should().BeFalse();
        telemetry.ShaderState.Should().Be(ShaderPipelineState.DisabledReducedMotion);
    }

    [Fact]
    public async Task AllElevenStyles_RenderVisibleForegroundPixelsOnTransparentSurfaceAndExecuteAllThreeSkslShaders()
    {
        using var fonts = new FontAssetRegistry();
        using var shaders = new ShaderLibrary();
        using var pool = new OffscreenSurfacePool();
        using var legibility = new LegibilityPipeline();
        using var router = new LyricStyleRouter();

        using var matcher = new GloveSemanticVisualMatcher();
        await matcher.InitializeAsync();
        var demoDoc = matcher.AnnotateDocument(
            new DemoSongProvider(new LyricsParser(), new TitleNormalizer()).GetDemoDocument(),
            VisualPreference.Balanced);

        // 1. Prove all 3 SkSL shaders actually execute with Clamp tile mode & iSize guard (no silent bypass)
        var shaderInfo = new SKImageInfo(160, 160, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var src = SKSurface.Create(shaderInfo))
        using (var dst = SKSurface.Create(shaderInfo))
        {
            src.Canvas.Clear(SKColors.Transparent);
            using (var white = new SKPaint { Color = SKColors.White, IsAntialias = true })
            {
                src.Canvas.DrawRect(48, 68, 64, 24, white);
            }

            var rect = new SKRect(0, 0, 160, 160);
            shaders.ApplyEllipticalBulge(dst.Canvas, src, rect, 160, 160, 1.0f, 0.24f, isGpuBackend: false, reducedMotion: false, allowCpuForTesting: true)
                .Should().BeTrue();
            shaders.ApplyDirectionalMotionBlur(dst.Canvas, src, rect, 160, 160, 1.0f, new SKPoint(0f, 1800f), 0.48f, isGpuBackend: false, reducedMotion: false, allowCpuForTesting: true)
                .Should().BeTrue();
            shaders.DrawAmbientPartyMesh(dst.Canvas, rect, 1.0f, 1.25f, 1.15f, DemoSongProvider.DemoPalette, isGpuBackend: false, reducedMotion: false, allowCpuForTesting: true, bassEnergy: 0.5f)
                .Should().BeTrue();

            // Verify AmbientPartyMesh actually drew colored pixels
            using var meshBmp = SKBitmap.FromImage(dst.Snapshot());
            meshBmp.GetPixel(80, 80).Alpha.Should().Be(255);
        }

        // 2. Verify every single style renders visible foreground pixels on a transparent DesktopOverlay canvas
        //    across two distinct word timestamps (driving real scroll velocity and shaders without backdrop masking).
        var info = new SKImageInfo(480, 270, SKColorType.Bgra8888, SKAlphaType.Premul);
        foreach (var styleId in Enum.GetValues<OverlayStyleId>())
        {
            var phase1 = LyricStyleRouter.GetGalleryPreviewPhaseOffsetSeconds(styleId);
            var phase2 = phase1 + 0.45;
            var settings = AppSettings.Default with
            {
                ActiveStyle = styleId,
                LyricsVisible = true,
                ReducedMotion = false,
                EdgeGlowMode = EdgeGlowMode.Off
            };

            var snap1 = BuildDemoSnapshot(demoDoc, phase1, settings);
            var packet1 = OverlayFrameAdapter.FromPlaybackSnapshot(
                snap1, 480f, 270f, 1.5f, phase1, 1f / 60f, surfaceMode: StageRenderSurfaceMode.DesktopOverlay);
            router.AdvancePhysics(in packet1);

            var snap2 = BuildDemoSnapshot(demoDoc, phase2, settings);
            var packet2 = OverlayFrameAdapter.FromPlaybackSnapshot(
                snap2, 480f, 270f, 1.5f, phase2, 1f / 60f, surfaceMode: StageRenderSurfaceMode.DesktopOverlay);
            router.AdvancePhysics(in packet2);

            using var surface = SKSurface.Create(info);
            surface.Canvas.Clear(SKColors.Transparent);

            var ctx = new StyleRenderContext(
                Canvas: surface.Canvas,
                GrContext: null,
                Fonts: fonts,
                Shaders: shaders,
                SurfacePool: pool,
                Legibility: legibility,
                Packet: packet2,
                IsGpuBackend: false,
                ShadersEnabled: true,
                AllowCpuShaders: true);

            router.Render(in ctx);

            using var bitmap = SKBitmap.FromImage(surface.Snapshot());
            var litPixels = 0;
            for (var y = 0; y < bitmap.Height; y += 4)
            {
                for (var x = 0; x < bitmap.Width; x += 4)
                {
                    if (bitmap.GetPixel(x, y).Alpha > 24)
                    {
                        litPixels++;
                    }
                }
            }

            litPixels.Should().BeGreaterThan(20, $"style {styleId} must draw visible foreground pixels on transparent overlay");
        }
    }

    [Fact]
    public async Task ObsBroadcastSurface_DoesNotClearUnderlyingChromaKeyBackdrop()
    {
        using var fonts = new FontAssetRegistry();
        using var shaders = new ShaderLibrary();
        using var pool = new OffscreenSurfacePool();
        using var legibility = new LegibilityPipeline();
        using var router = new LyricStyleRouter();

        using var matcher = new GloveSemanticVisualMatcher();
        await matcher.InitializeAsync();
        var demoDoc = matcher.AnnotateDocument(
            new DemoSongProvider(new LyricsParser(), new TitleNormalizer()).GetDemoDocument(),
            VisualPreference.Balanced);

        var settings = AppSettings.Default with { ActiveStyle = OverlayStyleId.Fisheye, LyricsVisible = true, EdgeGlowMode = EdgeGlowMode.Off };
        var snap = BuildDemoSnapshot(demoDoc, 4.0, settings);
        var packet = OverlayFrameAdapter.FromPlaybackSnapshot(
            snap, 320f, 180f, 1.0f, 4.0, 1f / 60f, surfaceMode: StageRenderSurfaceMode.ObsBroadcast);
        router.AdvancePhysics(in packet);

        using var surface = SKSurface.Create(new SKImageInfo(320, 180, SKColorType.Bgra8888, SKAlphaType.Premul));
        // Pre-fill surface with OBS green chroma-key (#00FF00) simulating ChromaBackdrop underneath LyricCanvasControl
        surface.Canvas.Clear(new SKColor(0, 255, 0, 255));

        var ctx = new StyleRenderContext(
            surface.Canvas, null, fonts, shaders, pool, legibility, packet,
            IsGpuBackend: false, ShadersEnabled: true, AllowCpuShaders: true);
        router.Render(in ctx);

        using var bmp = SKBitmap.FromImage(surface.Snapshot());
        // Corner pixel must still be opaque green chroma-key (never cleared to transparent by LyricStyleRouter)
        var corner = bmp.GetPixel(4, 4);
        corner.Alpha.Should().Be(255);
        corner.Green.Should().BeGreaterThanOrEqualTo(250);
        corner.Red.Should().BeLessThanOrEqualTo(5);
    }

    [Fact]
    public void AudioSpectrumAnalyzer_Supports24Bit32Bit384kHzSilenceDecayAndChannelGuards()
    {
        const int sampleRate = 48_000;
        const int frames = 1024;

        // Supports Windows 11 USB Audio Class 2.0 384 kHz DAC sample rates
        var highRateAnalyzer = new AudioSpectrumAnalyzer(sampleRateHz: 384_000);
        highRateAnalyzer.SampleRateHz.Should().Be(384_000);

        // 32-bit signed PCM bass sine (70 Hz)
        var analyzer32 = new AudioSpectrumAnalyzer(sampleRateHz: sampleRate);
        var pcm32 = new int[frames * 2];
        for (var i = 0; i < frames; i++)
        {
            var s = (int)(Math.Sin((2.0 * Math.PI * 70.0 * i) / sampleRate) * 1_600_000_000.0);
            pcm32[i * 2] = s;
            pcm32[(i * 2) + 1] = s;
        }

        analyzer32.PushInterleavedInt32Samples(pcm32, channels: 2);
        var metrics32 = analyzer32.ComputeMetrics(0.1, isPlaying: true, partyEnergy: 1.0f);
        metrics32.IsLiveAudioActive.Should().BeTrue();
        metrics32.BassEnergy.Should().BeGreaterThan(metrics32.TrebleEnergy);
        metrics32.OverallLevel.Should().BeGreaterThan(0.05f);

        // Pushing silence frames (Windows 11 AUDCLNT_BUFFERFLAGS_SILENT) decays live FFT smoothly toward zero
        analyzer32.PushSilenceFrames(AudioSpectrumAnalyzer.FftSize);
        var decayed = analyzer32.ComputeMetrics(0.2, isPlaying: true, partyEnergy: 1.0f, dtSecondsOverride: 0.25f);
        for (var step = 0; step < 8; step++)
        {
            decayed = analyzer32.ComputeMetrics(0.2 + (step * 0.1), isPlaying: true, partyEnergy: 1.0f, dtSecondsOverride: 0.2f);
        }

        decayed.OverallLevel.Should().BeLessThan(metrics32.OverallLevel * 0.25f);

        // 24-bit packed little-endian PCM treble sine (4800 Hz, positive & negative sign extension)
        var analyzer24 = new AudioSpectrumAnalyzer(sampleRateHz: sampleRate);
        var pcm24 = new byte[frames * 2 * 3];
        for (var i = 0; i < frames; i++)
        {
            var val = (int)(Math.Sin((2.0 * Math.PI * 4800.0 * i) / sampleRate) * 6_500_000.0);
            var b0 = (byte)(val & 0xFF);
            var b1 = (byte)((val >> 8) & 0xFF);
            var b2 = (byte)((val >> 16) & 0xFF);

            var offset = i * 6;
            pcm24[offset] = b0;
            pcm24[offset + 1] = b1;
            pcm24[offset + 2] = b2;
            pcm24[offset + 3] = b0;
            pcm24[offset + 4] = b1;
            pcm24[offset + 5] = b2;
        }

        analyzer24.PushInterleavedInt24Samples(pcm24, channels: 2);
        var metrics24 = analyzer24.ComputeMetrics(0.1, isPlaying: true, partyEnergy: 1.0f);
        metrics24.IsLiveAudioActive.Should().BeTrue();
        metrics24.TrebleEnergy.Should().BeGreaterThan(metrics24.BassEnergy);
        metrics24.SafeBands.Max().Should().BeGreaterThan(0.20f);

        // Malformed oversized channel count (would overflow channels * 3 without guard) must safely no-op
        var act = () => analyzer24.PushInterleavedInt24Samples(pcm24, channels: int.MaxValue);
        act.Should().NotThrow();
    }

    [Fact]
    public void MonotonicPlaybackClock_PreservesFrozenPauseAcrossPollsAndResumesWithoutJumpingThroughPause()
    {
        const long freq = 10_000_000;
        long nowTicks = 100 * freq;
        var utc = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        var initialTimelineUtc = utc;
        var clock = new MonotonicPlaybackClock(() => nowTicks, freq, () => utc);

        // Start playing at 0s, advance 30s
        clock.UpdateFromTimeline("track-w11", TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromMinutes(4), 1.0, isPlaying: true, initialTimelineUtc);
        nowTicks += 30 * freq;
        utc = utc.AddSeconds(30);

        // Pause with stale GSMTC (0s, initialTimelineUtc) -> freezes at 30s
        var paused = clock.UpdateFromTimeline("track-w11", TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromMinutes(4), 1.0, isPlaying: false, initialTimelineUtc);
        paused.Kind.Should().Be(ClockUpdateKind.PausedFreeze);
        clock.GetInterpolatedPosition().Should().BeCloseTo(TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(5));

        // 780ms later, periodic GSMTC poll repeats same stale (0s, initialTimelineUtc) while paused -> MUST stay at 30s (NOT snap to 0s!)
        nowTicks += (long)(0.78 * freq);
        utc = utc.AddMilliseconds(780);
        var pollWhilePaused = clock.UpdateFromTimeline("track-w11", TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromMinutes(4), 1.0, isPlaying: false, initialTimelineUtc);
        pollWhilePaused.Kind.Should().Be(ClockUpdateKind.IgnoredJitter);
        clock.GetInterpolatedPosition().Should().BeCloseTo(TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(5));

        // 20 seconds later, user resumes before Spotify pushes a fresh TimelineProperties -> MUST resume at 30s (NOT extrapolate +20s to 50.78s!)
        nowTicks += 20 * freq;
        utc = utc.AddSeconds(20);
        clock.UpdateFromTimeline("track-w11", TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromMinutes(4), 1.0, isPlaying: true, initialTimelineUtc);
        clock.GetInterpolatedPosition().Should().BeCloseTo(TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(5));

        // 2 seconds after resume -> now cleanly at 32s
        nowTicks += 2 * freq;
        clock.GetInterpolatedPosition().Should().BeCloseTo(TimeSpan.FromSeconds(32), TimeSpan.FromMilliseconds(5));
    }

    [Fact]
    public void HotkeyGestureParser_AcceptsRecordedOemKeyNames()
    {
        HotkeyGestureParser.TryParse("Ctrl+Alt+OemMinus", out var parsed1, out _).Should().BeTrue();
        parsed1.NormalizedGesture.Should().Be("Ctrl+Alt+-");

        HotkeyGestureParser.TryParse("Ctrl+Alt+OemSemicolon", out var parsed2, out _).Should().BeTrue();
        parsed2.NormalizedGesture.Should().Be("Ctrl+Alt+;");

        HotkeyGestureParser.TryParse("Ctrl+Alt+OemQuestion", out var parsed3, out _).Should().BeTrue();
        parsed3.NormalizedGesture.Should().Be("Ctrl+Alt+/");

        HotkeyGestureParser.TryParse("Ctrl+Alt+OemPipe", out var parsed4, out _).Should().BeTrue();
        parsed4.NormalizedGesture.Should().Be("Ctrl+Alt+\\");
    }

    private static OverlayPlaybackSnapshot BuildDemoSnapshot(LyricsDocument doc, double seconds, AppSettings settings)
    {
        var pos = TimeSpan.FromSeconds(seconds);
        return new OverlayPlaybackSnapshot(
            Track: doc.Track,
            Document: doc,
            LyricsStatus: LyricsStatus.Synced,
            PlaybackState: MediaPlaybackState.Playing,
            PlayerKind: default,
            SourceAppUserModelId: "LyricPulse.Demo",
            RawPosition: pos,
            EffectivePosition: pos,
            ActiveSlice: ActiveLyricSlice.Resolve(doc, pos),
            ActivePalette: DemoSongProvider.DemoPalette,
            TargetPalette: DemoSongProvider.DemoPalette,
            TimingOffset: new TimingOffsetState(null, TimeSpan.Zero, false),
            Settings: settings,
            IsPlaying: true,
            IsDemoMode: true,
            IsFullscreenHidden: false,
            PausedSinceUtc: null,
            LastOffsetNudgeUtc: null,
            TrackGeneration: 1,
            SeekGeneration: 0,
            IsOsReducedMotion: false,
            AudioMetrics: AudioSpectrumAnalyzer.ComputeSyntheticPulse(seconds, isPlaying: true, partyEnergy: 1.15f));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "LyricPulse.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate LyricPulse.sln above test output directory.");
    }

    private sealed class SpySceneRenderer : ILyricSceneRenderer
    {
        public OverlayStyleId StyleId => OverlayStyleId.Fisheye;
        public bool LastIsGpuBackend { get; private set; }
        public bool LastShadersEnabled { get; private set; }
        public bool LastAllowCpuShaders { get; private set; }

        public bool AdvancePhysics(in FrameRenderPacket packet) => false;

        public void Render(in StyleRenderContext context)
        {
            LastIsGpuBackend = context.IsGpuBackend;
            LastShadersEnabled = context.ShadersEnabled;
            LastAllowCpuShaders = context.AllowCpuShaders;
        }
    }
}
