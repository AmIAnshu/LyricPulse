using LyricPulse.App.Tray;
using LyricPulse.Core.Abstractions;
using LyricPulse.Core.Audio;
using LyricPulse.Core.Lyrics;
using LyricPulse.Core.Models;
using LyricPulse.Core.Runtime;
using LyricPulse.Rendering.Fonts;
using LyricPulse.Rendering.Host;
using LyricPulse.Rendering.Legibility;
using LyricPulse.Rendering.Shaders;
using LyricPulse.Rendering.Styles;
using LyricPulse.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;

namespace LyricPulse.App;

/// <summary>
/// Fast headless startup verification runner invoked by <c>LyricPulse.App.exe --smoke-test</c>.
/// Validates Win32 platform options, DI wiring, all 5 bundled fonts, all 3 SkSL shaders,
/// 12-line Neon Horizon visual matching, non-empty transparent pixel output for all 17 styles,
/// and adaptive tray icon synthesis.
/// </summary>
internal static class SmokeTestRunner
{
    public static async Task<int> RunAsync(IServiceProvider services, LaunchOptions? launchOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var win32Options = Program.CreateWin32PlatformOptions(launchOptions);
        if (win32Options.RenderingMode is null || win32Options.RenderingMode.Count == 0 ||
            win32Options.CompositionMode is null || win32Options.CompositionMode.Count == 0)
        {
            await Console.Error.WriteLineAsync("[FAIL] Win32PlatformOptions resolved empty rendering or composition mode list.").ConfigureAwait(false);
            return 1;
        }

        // Verify settings store loads cleanly without throwing, then use deterministic AppSettings.Default
        // for visual smoke verification so a user's persisted ReducedMotion=true cannot silently bypass checks.
        var settingsStore = services.GetRequiredService<ISettingsStore>();
        _ = await settingsStore.LoadAsync().ConfigureAwait(false);
        var deterministicSettings = AppSettings.Default with
        {
            LyricsVisible = true,
            ReducedMotion = false,
            EdgeGlowMode = EdgeGlowMode.Off,
            StageBackdropMode = StageBackdropMode.AmbientPartyMesh
        };

        var fonts = services.GetRequiredService<FontAssetRegistry>();
        var allFonts = Enum.GetValues<LyricFontId>();
        foreach (var fontId in allFonts)
        {
            using var probeFont = fonts.GetOrCreateFont(fontId, 32f);
            if (probeFont is null)
            {
                await Console.Error.WriteLineAsync($"[FAIL] Font asset failed to load: {fontId}").ConfigureAwait(false);
                return 2;
            }
        }

        var shaders = services.GetRequiredService<ShaderLibrary>();
        if (!shaders.AreAllShadersReady)
        {
            await Console.Error.WriteLineAsync($"[FAIL] SkSL shader compilation failed: bulge='{shaders.BulgeCompileError}', blur='{shaders.MotionBlurCompileError}', partyMesh='{shaders.PartyMeshCompileError}'").ConfigureAwait(false);
            return 2;
        }

        var visualMatcher = services.GetRequiredService<IWordVisualMatcher>();
        await visualMatcher.InitializeAsync().ConfigureAwait(false);

        var demoProvider = services.GetRequiredService<DemoSongProvider>();
        var annotatedDemo = visualMatcher.AnnotateDocument(demoProvider.GetDemoDocument(), deterministicSettings.VisualPreference);

        var runtime = services.GetRequiredService<OverlayRuntimeController>();
        await runtime.SetDemoModeAsync(true).ConfigureAwait(false);
        var demoSnapshot = runtime.SampleFrame();

        using var router = new LyricStyleRouter();
        using var surfacePool = new OffscreenSurfacePool();
        using var legibility = new LegibilityPipeline();

        // 1. Explicitly prove all 3 SkSL shaders execute (not silently bypassed)
        if (!VerifyAllThreeShadersExecute(shaders))
        {
            await Console.Error.WriteLineAsync("[FAIL] One or more SkSL shaders bypassed or failed execution during smoke test.").ConfigureAwait(false);
            return 2;
        }

        // 2. Render all 17 styles on a transparent DesktopOverlay surface across two word timestamps
        //    so springs/velocity activate and foreground lyric pixels are verified without backdrop masking.
        var allStyles = Enum.GetValues<OverlayStyleId>();
        var renderInfo = new SKImageInfo(640, 240, SKColorType.Bgra8888, SKAlphaType.Premul);

        foreach (var styleId in allStyles)
        {
            var phaseSec = LyricStyleRouter.GetGalleryPreviewPhaseOffsetSeconds(styleId);
            var step1Snap = demoSnapshot with
            {
                EffectivePosition = TimeSpan.FromSeconds(phaseSec),
                ActiveSlice = ActiveLyricSlice.Resolve(annotatedDemo, TimeSpan.FromSeconds(phaseSec)),
                Settings = deterministicSettings with { ActiveStyle = styleId },
                IsOsReducedMotion = false,
                AudioMetrics = AudioSpectrumAnalyzer.ComputeSyntheticPulse(phaseSec, isPlaying: true, partyEnergy: 1.15f)
            };

            var packet1 = OverlayFrameAdapter.FromPlaybackSnapshot(
                step1Snap,
                viewportWidthDip: 640f,
                viewportHeightDip: 240f,
                renderScaling: 1.0f,
                renderTimeSeconds: phaseSec,
                deltaSeconds: 1f / 60f,
                surfaceMode: StageRenderSurfaceMode.DesktopOverlay);
            router.AdvancePhysics(in packet1);

            var phase2Sec = phaseSec + 0.45;
            var step2Snap = step1Snap with
            {
                EffectivePosition = TimeSpan.FromSeconds(phase2Sec),
                ActiveSlice = ActiveLyricSlice.Resolve(annotatedDemo, TimeSpan.FromSeconds(phase2Sec)),
                AudioMetrics = AudioSpectrumAnalyzer.ComputeSyntheticPulse(phase2Sec, isPlaying: true, partyEnergy: 1.15f)
            };

            var packet2 = OverlayFrameAdapter.FromPlaybackSnapshot(
                step2Snap,
                viewportWidthDip: 640f,
                viewportHeightDip: 240f,
                renderScaling: 1.0f,
                renderTimeSeconds: phase2Sec,
                deltaSeconds: 1f / 60f,
                surfaceMode: StageRenderSurfaceMode.DesktopOverlay);
            router.AdvancePhysics(in packet2);

            using var surface = SKSurface.Create(renderInfo);
            surface.Canvas.Clear(SKColors.Transparent);

            var ctx = new StyleRenderContext(
                Canvas: surface.Canvas,
                GrContext: null,
                Fonts: fonts,
                Shaders: shaders,
                SurfacePool: surfacePool,
                Legibility: legibility,
                Packet: packet2,
                IsGpuBackend: false,
                ShadersEnabled: true,
                AllowCpuShaders: true);

            router.Render(in ctx);
            using var snapImg = surface.Snapshot();
            if (snapImg.Width != 640 || snapImg.Height != 240)
            {
                await Console.Error.WriteLineAsync($"[FAIL] Smoke render for {styleId} returned unexpected dimensions.").ConfigureAwait(false);
                return 3;
            }

            using var bmp = SKBitmap.FromImage(snapImg);
            var litPixels = 0;
            for (var y = 0; y < bmp.Height; y += 4)
            {
                for (var x = 0; x < bmp.Width; x += 4)
                {
                    if (bmp.GetPixel(x, y).Alpha > 24)
                    {
                        litPixels++;
                    }
                }
            }

            if (litPixels < 15)
            {
                await Console.Error.WriteLineAsync($"[FAIL] Smoke render for {styleId} produced blank transparent output ({litPixels} lit pixels).").ConfigureAwait(false);
                return 3;
            }
        }

        foreach (var state in Enum.GetValues<TrayIconVisualState>())
        {
            var ico = TrayIconFactory.RenderMultiSizeIcoBytes(state, isLightTaskbar: false);
            if (ico.Length < 400)
            {
                await Console.Error.WriteLineAsync($"[FAIL] Tray multi-size ICO synthesis failed for state {state}.").ConfigureAwait(false);
                return 4;
            }
        }

        using var stageVm = new StageViewModel(runtime);
        stageVm.ApplySnapshot(demoSnapshot);
        if (stageVm.StyleCards.Count != allStyles.Length || stageVm.StudioPresets.Length != 4)
        {
            await Console.Error.WriteLineAsync($"[FAIL] StageViewModel failed {allStyles.Length}-style / 4-preset initialization.").ConfigureAwait(false);
            return 5;
        }

        var trayState = TrayMenuState.FromSnapshot(demoSnapshot);
        await Console.Out.WriteLineAsync(
            $"[PASS] LyricPulse Win11 smoke test succeeded | Render={win32Options.RenderingMode[0]} | Comp={win32Options.CompositionMode[0]} | Fonts={allFonts.Length} | Shaders=3/3 Executed | DemoLines={annotatedDemo.Lines.Length} | Styles={allStyles.Length}/{allStyles.Length} | StageCards={stageVm.StyleCards.Count} | TrayHeader='{trayState.HeaderPrimaryLine}'").ConfigureAwait(false);
        return 0;
    }

    private static bool VerifyAllThreeShadersExecute(ShaderLibrary shaders)
    {
        var info = new SKImageInfo(128, 128, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var src = SKSurface.Create(info);
        using var dst = SKSurface.Create(info);
        src.Canvas.Clear(SKColors.Transparent);
        using (var p = new SKPaint { Color = SKColors.White, IsAntialias = true })
        {
            src.Canvas.DrawRect(32, 48, 64, 32, p);
        }

        var rect = new SKRect(0, 0, 128, 128);
        var bulgeOk = shaders.ApplyEllipticalBulge(dst.Canvas, src, rect, 128, 128, 1.0f, 0.24f, isGpuBackend: false, reducedMotion: false, allowCpuForTesting: true);
        var blurOk = shaders.ApplyDirectionalMotionBlur(dst.Canvas, src, rect, 128, 128, 1.0f, new SKPoint(0f, 1800f), 0.48f, isGpuBackend: false, reducedMotion: false, allowCpuForTesting: true);
        var meshOk = shaders.DrawAmbientPartyMesh(dst.Canvas, rect, 1.0f, 1.5f, 1.1f, DemoSongProvider.DemoPalette, isGpuBackend: false, reducedMotion: false, allowCpuForTesting: true, bassEnergy: 0.4f);

        return bulgeOk && blurOk && meshOk;
    }
}
