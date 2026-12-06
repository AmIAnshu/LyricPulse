using System.Collections.Immutable;
using AwesomeAssertions;
using LyricPulse.App.Tray;
using LyricPulse.Core.Audio;
using LyricPulse.Core.Color;
using LyricPulse.Core.Lyrics;
using LyricPulse.Core.Models;
using LyricPulse.Core.Runtime;
using LyricPulse.Core.Visuals;
using LyricPulse.Rendering.Color;
using LyricPulse.Rendering.Fonts;
using LyricPulse.Rendering.Host;
using LyricPulse.Rendering.Legibility;
using LyricPulse.Rendering.Shaders;
using LyricPulse.Rendering.Styles;
using LyricPulse.UI.ViewModels;
using SkiaSharp;
using Xunit;

namespace LyricPulse.Tests.Rendering;

/// <summary>
/// Style #12 Dome Grid: whip-pan camera physics, velocity-coupled motion blur direction,
/// album-adaptive spotlight/ink contrast, dome lens geometry, phrase layout, DesktopOverlay corner
/// transparency, registration, and Beta channel isolation.
/// </summary>
public sealed class DomeGridStyleTests
{
    private const float Dt = 1f / 60f;

    // ---------------------------------------------------------------- camera whip + blur

    [Fact]
    public void Camera_WhipPan_ReachesTargetFast_WithSmallOvershoot_AndSettles()
    {
        var camera = new DomeGridCamera();
        camera.SnapTo(new SKPoint(0f, 0f), zoom: 1f, tiltDegrees: 0f);
        camera.SetTarget(new SKPoint(800f, 0f), zoom: 1f, tiltDegrees: 0f);

        var peakSpeed = 0f;
        var maxX = 0f;
        var xAt250Ms = 0f;
        var elapsed = 0f;
        for (var i = 0; i < 120; i++)
        {
            camera.Step(Dt);
            elapsed += Dt;
            peakSpeed = MathF.Max(peakSpeed, camera.Velocity.Length);
            maxX = MathF.Max(maxX, camera.Position.X);
            if (MathF.Abs(elapsed - 0.25f) < Dt * 0.5f)
            {
                xAt250Ms = camera.Position.X;
            }
        }

        xAt250Ms.Should().BeGreaterThan(800f * 0.85f, "a whip pan must cover most of the distance within 250 ms");
        peakSpeed.Should().BeGreaterThan(1500f, "whip pans sweep briskly across open grid space");
        maxX.Should().BeLessThan(800f * 1.05f, "damped spring overshoot stays under 5%");
        camera.Position.X.Should().BeApproximately(800f, 4f);
        camera.IsAtRest.Should().BeTrue();
    }

    [Fact]
    public void Camera_MotionBlurVector_OpposesCameraTravel_AndFallsIntoDeadZoneAtRest()
    {
        var camera = new DomeGridCamera();
        camera.SnapTo(new SKPoint(0f, 0f), zoom: 1.5f, tiltDegrees: 0f);
        camera.SetTarget(new SKPoint(1200f, 300f), zoom: 1.5f, tiltDegrees: 0f);

        for (var i = 0; i < 6; i++)
        {
            camera.Step(Dt);
        }

        var screenVelocity = camera.ScreenVelocityDip;
        screenVelocity.X.Should().BeLessThan(0f, "content streaks opposite to a rightward camera whip");
        screenVelocity.Y.Should().BeLessThan(0f, "content streaks opposite to a downward camera whip");

        var blur = MotionBlurMath.ComputeClampedVelocity(
            new SKPoint(screenVelocity.X * 1.25f, screenVelocity.Y * 1.25f),
            DomeGridStyleRenderer.ShutterFactor,
            1.25f,
            out var inDeadZone);
        inDeadZone.Should().BeFalse();
        blur.X.Should().BeLessThan(0f);
        MathF.Abs(blur.X).Should().BeGreaterThan(MathF.Abs(blur.Y), "blur follows the dominant pan axis");

        for (var i = 0; i < 180; i++)
        {
            camera.Step(Dt);
        }

        MotionBlurMath.ComputeClampedVelocity(camera.ScreenVelocityDip, DomeGridStyleRenderer.ShutterFactor, 1f, out var restDeadZone);
        restDeadZone.Should().BeTrue("a settled camera must not smear text");
    }

    [Fact]
    public void Camera_ScreenVelocity_RotatesWithCameraTilt()
    {
        var camera = new DomeGridCamera();
        camera.SnapTo(new SKPoint(0f, 0f), zoom: 1f, tiltDegrees: 90f);
        camera.SetTarget(new SKPoint(1000f, 0f), zoom: 1f, tiltDegrees: 90f);
        camera.Step(Dt);
        camera.Step(Dt);

        // Camera rolled 90 degrees: world +X travel appears vertical on screen.
        var v = camera.ScreenVelocityDip;
        MathF.Abs(v.Y).Should().BeGreaterThan(MathF.Abs(v.X) * 10f);
    }

    [Fact]
    public void Camera_WhipZoomDip_ShrinksEffectiveZoomOnlyWhileMoving()
    {
        var camera = new DomeGridCamera();
        camera.SnapTo(new SKPoint(0f, 0f), zoom: 2f, tiltDegrees: 0f);
        camera.EffectiveZoom(1280f, 720f).Should().BeApproximately(2f, 0.001f);

        camera.SetTarget(new SKPoint(3000f, 0f), zoom: 2f, tiltDegrees: 0f);
        for (var i = 0; i < 5; i++)
        {
            camera.Step(Dt);
        }

        camera.EffectiveZoom(1280f, 720f).Should().BeLessThan(2f * 0.95f, "fast whips pull the lens back slightly");
        camera.EffectiveZoom(1280f, 720f).Should().BeGreaterThan(2f * 0.55f);
    }

    // ---------------------------------------------------------------- palette

    public static TheoryData<string, AlbumAccentPalette> AlbumPalettes() => new()
    {
        { "bright-yellow", new AlbumAccentPalette(new RgbColor(0xFA, 0xCC, 0x15), new RgbColor(0xF9, 0x73, 0x16), new RgbColor(0xFE, 0xF0, 0x8A), new RgbColor(0x1C, 0x19, 0x17), false, "art-yellow") },
        { "dark-navy", new AlbumAccentPalette(new RgbColor(0x1E, 0x3A, 0x8A), new RgbColor(0x0F, 0x17, 0x2A), new RgbColor(0x31, 0x2E, 0x81), new RgbColor(0x02, 0x06, 0x17), false, "art-navy") },
        { "crimson", new AlbumAccentPalette(new RgbColor(0xDC, 0x26, 0x26), new RgbColor(0x99, 0x1B, 0x1B), new RgbColor(0xFB, 0x71, 0x85), new RgbColor(0x1F, 0x07, 0x0A), false, "art-crimson") },
        { "teal", new AlbumAccentPalette(new RgbColor(0x14, 0xB8, 0xA6), new RgbColor(0x0E, 0x74, 0x90), new RgbColor(0x5E, 0xEA, 0xD4), new RgbColor(0x04, 0x2F, 0x2E), false, "art-teal") },
        { "pure-white", new AlbumAccentPalette(new RgbColor(0xFF, 0xFF, 0xFF), new RgbColor(0xF8, 0xFA, 0xFC), new RgbColor(0xE2, 0xE8, 0xF0), new RgbColor(0x0F, 0x0F, 0x23), false, "art-white") },
        { "pure-black", new AlbumAccentPalette(new RgbColor(0x00, 0x00, 0x00), new RgbColor(0x0A, 0x0A, 0x0A), new RgbColor(0x1A, 0x1A, 0x1A), new RgbColor(0x00, 0x00, 0x00), false, "art-black") },
        { "monochrome", AlbumAccentPalette.MonochromeStudio },
        { "demo", AlbumAccentPalette.DemoNeonHorizon },
    };

    [Theory]
    [MemberData(nameof(AlbumPalettes))]
    public void Palette_AllInks_StayHighContrastAgainstSpotlight(string name, AlbumAccentPalette album)
    {
        var palette = DomeGridPalette.Resolve(album, isDemoTrack: false);

        for (var i = 0; i < DomeGridPalette.InkCount; i++)
        {
            var ink = palette.GetInk(i);
            DomeGridPalette.ContrastRatio(ink, palette.SpotlightCore).Should().BeGreaterThanOrEqualTo(
                4.5, $"{name} ink {i} {ink.ToHex()} vs core {palette.SpotlightCore.ToHex()}");
            DomeGridPalette.ContrastRatio(ink, palette.SpotlightTextZone).Should().BeGreaterThanOrEqualTo(
                3.0, $"{name} ink {i} {ink.ToHex()} vs text zone {palette.SpotlightTextZone.ToHex()}");
        }

        // Three visibly distinct ink tones
        for (var a = 0; a < DomeGridPalette.InkCount; a++)
        {
            for (var b = a + 1; b < DomeGridPalette.InkCount; b++)
            {
                OklabColorMath.DeltaE(
                        OklabColorMath.SrgbToOklab(palette.GetInk(a)),
                        OklabColorMath.SrgbToOklab(palette.GetInk(b)))
                    .Should().BeGreaterThan(0.045, $"{name} inks {a}/{b} must read as different tones");
            }
        }

        // Spotlight is a bright core falling off into dark vignette borders
        DomeGridPalette.RelativeLuminance(palette.SpotlightCore).Should().BeGreaterThan(0.30);
        DomeGridPalette.RelativeLuminance(palette.Vignette).Should().BeLessThan(0.05);
    }

    [Fact]
    public void Palette_DemoAndMonochromeArt_UseReferenceLavenderMood()
    {
        DomeGridPalette.Resolve(AlbumAccentPalette.DemoNeonHorizon, isDemoTrack: true).Should().Be(DomeGridPalette.Reference);
        DomeGridPalette.Resolve(AlbumAccentPalette.MonochromeStudio, isDemoTrack: false).Should().Be(DomeGridPalette.Reference);
        DomeGridPalette.Resolve(AlbumAccentPalette.Default, isDemoTrack: false).Should().Be(DomeGridPalette.Reference);

        var lavender = OklabColorMath.OklabToOklch(OklabColorMath.SrgbToOklab(DomeGridPalette.Reference.SpotlightCore));
        lavender.H.Should().BeInRange(285, 320, "reference spotlight is lavender/violet");
    }

    [Fact]
    public void Palette_ChromaticAlbumArt_TintsSpotlightToAlbumHue()
    {
        var crimson = new AlbumAccentPalette(new RgbColor(0xDC, 0x26, 0x26), new RgbColor(0x99, 0x1B, 0x1B), new RgbColor(0xFB, 0x71, 0x85), new RgbColor(0x1F, 0x07, 0x0A), false, "art-crimson");
        var palette = DomeGridPalette.Resolve(crimson, isDemoTrack: false);
        palette.Should().NotBe(DomeGridPalette.Reference);

        var albumHue = OklabColorMath.OklabToOklch(OklabColorMath.SrgbToOklab(crimson.AccentColor1)).H;
        var spotHue = OklabColorMath.OklabToOklch(OklabColorMath.SrgbToOklab(palette.SpotlightCore)).H;
        OklabColorMath.AngularDistanceDegrees(albumHue, spotHue).Should().BeLessThan(25);
    }

    [Fact]
    public void Palette_DesktopVariant_UsesLightInksForHaloedOverlayText()
    {
        var desktop = DomeGridPalette.Reference.ToDesktopVariant();
        for (var i = 0; i < DomeGridPalette.InkCount; i++)
        {
            DomeGridPalette.RelativeLuminance(desktop.GetInk(i)).Should().BeGreaterThan(0.45);
        }
    }

    // ---------------------------------------------------------------- lens + layout

    [Fact]
    public void DomeLens_IsMonotonic_AndProducesAffineWordMatrices()
    {
        var lens = new DomeLens(1280f, 720f);
        var previous = -1f;
        for (var x = 640f; x <= 1280f + 400f; x += 10f)
        {
            var warped = lens.Warp(new SKPoint(x, 360f)).X;
            warped.Should().BeGreaterThan(previous, "the dome must never fold back over itself");
            previous = warped;
        }

        // Center is magnified relative to the edges (convex dome).
        var nearCenter = lens.Warp(new SKPoint(660f, 360f)).X - lens.Warp(new SKPoint(640f, 360f)).X;
        var nearEdge = lens.Warp(new SKPoint(1270f, 360f)).X - lens.Warp(new SKPoint(1250f, 360f)).X;
        nearCenter.Should().BeGreaterThan(nearEdge * 1.15f);

        var m = lens.LocalAffine(new SKPoint(1100f, 150f));
        m.Persp0.Should().Be(0f);
        m.Persp1.Should().Be(0f);
        m.Persp2.Should().Be(1f);
    }

    [Fact]
    public void Layout_StaggersPhraseWords_WithoutOverlap_AndPlayfulTilts()
    {
        var doc = new DemoSongProvider(new LyricsParser(), new TitleNormalizer()).GetDemoDocument();
        var layout = DomeGridLayout.Build(doc.Lines, 48f, static (text, size) => text.Length * size * 0.58f);

        layout.Phrases.Should().HaveCount(doc.Lines.Length);
        foreach (var phrase in layout.Phrases.Where(p => !p.Words.IsEmpty))
        {
            phrase.Words.Count(w => w.IsHero).Should().Be(1, "each phrase has one oversized hero word");
            phrase.Words.Select(w => w.InkIndex).Should().OnlyContain(i => i >= 0 && i < DomeGridPalette.InkCount);
            phrase.Words.Should().OnlyContain(w => MathF.Abs(w.TiltDegrees) <= DomeGridLayout.MaxTiltDegrees + 0.001f);
            phrase.Words.Select(w => w.Scale).Distinct().Count().Should().BeGreaterThan(1, "varied word scales");

            for (var a = 0; a < phrase.Words.Length; a++)
            {
                for (var b = a + 1; b < phrase.Words.Length; b++)
                {
                    phrase.Words[a].Bounds.IntersectsWith(phrase.Words[b].Bounds).Should().BeFalse(
                        $"line {phrase.LineIndex}: '{phrase.Words[a].DisplayText}' overlaps '{phrase.Words[b].DisplayText}'");
                }
            }
        }

        // Consecutive phrases live in separate open regions of the grid so the camera whips between them.
        for (var i = 1; i < layout.Phrases.Length; i++)
        {
            layout.Phrases[i].Bounds.IntersectsWith(layout.Phrases[i - 1].Bounds).Should().BeFalse();
        }

        // Deterministic for seeks / Gallery previews.
        var again = DomeGridLayout.Build(doc.Lines, 48f, static (text, size) => text.Length * size * 0.58f);
        again.Phrases.Select(p => p.Bounds).Should().Equal(layout.Phrases.Select(p => p.Bounds));
    }

    // ---------------------------------------------------------------- rendering

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Router_DesktopOverlay_KeepsFourCornersTransparent_AndDrawsHaloedLyrics(bool shaderPipeline)
    {
        using var harness = new RenderHarness { UseShaderPipeline = shaderPipeline };
        var settings = AppSettings.Default with
        {
            ActiveStyle = OverlayStyleId.DomeGrid,
            EdgeGlowMode = EdgeGlowMode.Off,
            AudioVisualizerMode = AudioVisualizerMode.None
        };

        foreach (var seconds in new[] { 1.55, 4.2, 9.9, 31.85 })
        {
            using var bmp = harness.RenderSequence(settings, StageRenderSurfaceMode.DesktopOverlay, seconds);
            CountLitPixels(bmp).Should().BeGreaterThan(200, $"lyrics visible at {seconds}s");
            bmp.GetPixel(0, 0).Alpha.Should().Be(0);
            bmp.GetPixel(bmp.Width - 1, 0).Alpha.Should().Be(0);
            bmp.GetPixel(0, bmp.Height - 1).Alpha.Should().Be(0);
            bmp.GetPixel(bmp.Width - 1, bmp.Height - 1).Alpha.Should().Be(0);
        }
    }

    [Fact]
    public void Router_DesktopOverlay_SmokeStyleTwoFrameJump_StillDrawsLyrics()
    {
        // Mirrors SmokeTestRunner: wide 640x240 strip, two frames 450 ms apart, CPU shader pipeline.
        using var harness = new RenderHarness { UseShaderPipeline = true, Width = 640f, Height = 240f };
        var settings = AppSettings.Default with { ActiveStyle = OverlayStyleId.DomeGrid };
        using var bmp = harness.RenderSequence(settings, StageRenderSurfaceMode.DesktopOverlay, 31.85, frames: 2, stepSeconds: 0.45);
        CountLitPixels(bmp).Should().BeGreaterThan(60);
    }

    [Theory]
    [InlineData(3.0)]   // long intro, camera already parked on the upcoming phrase
    [InlineData(7.7)]   // inside the 450 ms pre-wake window just before the first line
    [InlineData(7.95)]
    public void Router_StageCanvas_DoesNotRevealUpcomingLineBeforeItIsSung(double seconds)
    {
        using var harness = new RenderHarness { Document = CreateIntroGapDocument(), Width = 960f, Height = 540f };
        var settings = AppSettings.Default with { ActiveStyle = OverlayStyleId.DomeGrid, AudioVisualizerMode = AudioVisualizerMode.None };

        using var early = harness.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, seconds, frames: 60);
        CountInkPixels(early).Should().Be(0, "no lyric word may appear before the singer reaches it");
    }

    [Fact]
    public void Router_StageCanvas_RevealsFirstWordOnceSung()
    {
        using var harness = new RenderHarness { Document = CreateIntroGapDocument(), Width = 960f, Height = 540f };
        var settings = AppSettings.Default with { ActiveStyle = OverlayStyleId.DomeGrid, AudioVisualizerMode = AudioVisualizerMode.None };

        using var sung = harness.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 8.6, frames: 60);
        CountInkPixels(sung).Should().BeGreaterThan(200);
    }

    [Fact]
    public void Router_StageCanvas_PaintsSpotlightCoreAndDarkVignette()
    {
        using var harness = new RenderHarness();
        var settings = AppSettings.Default with
        {
            ActiveStyle = OverlayStyleId.DomeGrid,
            StageBackdropMode = StageBackdropMode.AmbientPartyMesh,
            EdgeGlowMode = EdgeGlowMode.NeonRush,
            AudioVisualizerMode = AudioVisualizerMode.None
        };

        using var bmp = harness.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 1.55);
        var corner = bmp.GetPixel(2, 2);
        var core = SampleBrightest(bmp);
        Luma(core).Should().BeGreaterThan(Luma(corner) + 80, "bright spotlight core over dark vignette border (Neon Rush must not black it out)");
        core.Alpha.Should().Be(255);
    }

    [Fact]
    public void Router_ReducedMotion_RendersDeterministically()
    {
        using var harness = new RenderHarness();
        var settings = AppSettings.Default with
        {
            ActiveStyle = OverlayStyleId.DomeGrid,
            ReducedMotion = true,
            StageBackdropMode = StageBackdropMode.AmbientPartyMesh,
            AudioVisualizerMode = AudioVisualizerMode.None,
            EdgeGlowMode = EdgeGlowMode.Off
        };

        using var a = harness.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 4.2, frames: 12);
        using var harness2 = new RenderHarness();
        using var b = harness2.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 4.2, frames: 40);
        a.GetPixelSpan().SequenceEqual(b.GetPixelSpan()).Should().BeTrue("Reduced Motion snaps with no spring settle");
    }

    // ---------------------------------------------------------------- registration

    [Fact]
    public void StyleTwelve_IsRegisteredAcrossRouterCatalogTrayAndDemo()
    {
        ((int)OverlayStyleId.DomeGrid).Should().Be(11);
        using var router = new LyricStyleRouter();
        router.RegisteredStyles.Should().Contain(OverlayStyleId.DomeGrid);
        router.ResolveRenderer(OverlayStyleId.DomeGrid).Should().BeOfType<DomeGridStyleRenderer>();

        StyleCatalog.All.Should().ContainSingle(s => s.StyleId == OverlayStyleId.DomeGrid);
        TrayMenuState.GetStyleDisplayName(OverlayStyleId.DomeGrid).Should().Be("Dome Grid");

        var offset = DemoSongProvider.GetGalleryPreviewPhaseOffset(OverlayStyleId.DomeGrid);
        offset.Should().NotBe(DemoSongProvider.GetGalleryPreviewPhaseOffset(OverlayStyleId.Fisheye));
        LyricStyleRouter.GetGalleryPreviewPhaseOffsetSeconds(OverlayStyleId.DomeGrid).Should().BeApproximately(offset.TotalSeconds, 0.001);
    }

    // ---------------------------------------------------------------- Style #13 Dome Grid Visual

    [Fact]
    public void StyleThirteen_DomeGridVisual_IsRegisteredAcrossRouterCatalogTrayAndDemo()
    {
        ((int)OverlayStyleId.DomeGridVisual).Should().Be(12);
        using var router = new LyricStyleRouter();
        router.RegisteredStyles.Should().Contain(OverlayStyleId.DomeGridVisual);
        router.ResolveRenderer(OverlayStyleId.DomeGridVisual).Should().BeOfType<DomeGridStyleRenderer>()
            .Which.StyleId.Should().Be(OverlayStyleId.DomeGridVisual);
        router.ResolveRenderer(OverlayStyleId.DomeGrid).StyleId.Should().Be(OverlayStyleId.DomeGrid);

        StyleCatalog.All.Should().ContainSingle(s => s.StyleId == OverlayStyleId.DomeGridVisual);
        TrayMenuState.GetStyleDisplayName(OverlayStyleId.DomeGridVisual).Should().Be("Dome Grid Visual");
        DemoSongProvider.GetGalleryPreviewPhaseOffset(OverlayStyleId.DomeGridVisual)
            .Should().Be(DemoSongProvider.GetGalleryPreviewPhaseOffset(OverlayStyleId.DomeGrid));
    }

    [Fact]
    public void Decorations_PlaceOneStickerOnVisualWord_WithoutCoveringAnyWord()
    {
        var doc = CreateVisualDocument();
        var layout = DomeGridLayout.Build(doc.Lines, 48f, static (t, s) => t.Length * s * 0.58f);

        for (var i = 0; i < doc.Lines.Length; i++)
        {
            var phrase = layout.GetPhrase(i)!;
            var decorations = DomeGridDecorations.Plan(phrase, doc.Lines[i], layout.EmSize);
            decorations.Count(d => d.Kind == DomeDecorationKind.Sticker).Should().BeLessThanOrEqualTo(1);
            decorations.Count(d => d.Kind != DomeDecorationKind.Sticker).Should().BeLessThanOrEqualTo(1);

            foreach (var d in decorations)
            {
                StyleLayoutHelper.IsConnectorWord(doc.Lines[i].Words[d.WordIndex].Text).Should().BeFalse();
                if (d.Kind == DomeDecorationKind.Sticker)
                {
                    d.Visual.Should().NotBeNull();
                    doc.Lines[i].Words[d.WordIndex].Visual.Should().NotBeNull();
                    phrase.Words.Should().NotContain(w => w.Bounds.IntersectsWith(d.Bounds), "stickers never cover lyric letters");
                }
            }

            DomeGridDecorations.Plan(phrase, doc.Lines[i], layout.EmSize).Should().Equal(decorations, "planning is deterministic");
        }

        DomeGridDecorations.Plan(layout.GetPhrase(0)!, doc.Lines[0], layout.EmSize)
            .Should().Contain(d => d.Kind == DomeDecorationKind.Sticker, "the line has semantic visual words (fire, night)");
    }

    [Theory]
    [InlineData("We are burning through the town", DomeDecorationKind.Burst)]
    [InlineData("Hold me hold me closer", DomeDecorationKind.Scribble)]
    [InlineData("Walking under quiet skies tonight", DomeDecorationKind.Sparkles)]
    [InlineData("Walking down an empty street", DomeDecorationKind.Swoosh)]
    public void Decorations_ChooseInkGraphicFromLyricMood(string text, DomeDecorationKind expected)
    {
        var track = new TitleNormalizer().CreateIdentity("Fx", "Tester", "Album", TimeSpan.FromSeconds(20));
        var doc = new LyricsParser().ParseLrc(track, $"[00:01.00]{text}\n", LyricsSourceKind.Demo, "Test", isFromCache: false);
        var layout = DomeGridLayout.Build(doc.Lines, 48f, static (t, s) => t.Length * s * 0.58f);

        var graphic = DomeGridDecorations.Plan(layout.GetPhrase(0)!, doc.Lines[0], layout.EmSize)
            .Single(d => d.Kind != DomeDecorationKind.Sticker);
        graphic.Kind.Should().Be(expected);
    }

    [Fact]
    public void VisualStyle_StageCanvas_PaintsStickerOnlyAfterItsWordIsSung()
    {
        var doc = CreateVisualDocument();
        var settings = AppSettings.Default with { ActiveStyle = OverlayStyleId.DomeGridVisual, AudioVisualizerMode = AudioVisualizerMode.None };

        using var beforeHarness = new RenderHarness { Document = doc, Width = 960f, Height = 540f };
        using var before = beforeHarness.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 0.9, frames: 40);
        CountStickerWhitePixels(before).Should().Be(0, "no sticker before the line starts");

        using var afterHarness = new RenderHarness { Document = doc, Width = 960f, Height = 540f };
        using var after = afterHarness.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 4.6, frames: 90);
        CountStickerWhitePixels(after).Should().BeGreaterThan(150, "the die-cut sticker pops in once 'fire' is sung");

        using var plainHarness = new RenderHarness { Document = doc, Width = 960f, Height = 540f };
        using var plain = plainHarness.RenderSequence(settings with { ActiveStyle = OverlayStyleId.DomeGrid }, StageRenderSurfaceMode.StageCanvas, 4.6, frames: 90);
        CountStickerWhitePixels(plain).Should().Be(0, "plain Dome Grid stays sticker-free");
    }

    [Theory]
    [InlineData(false, 2.6)]
    [InlineData(true, 2.6)]
    [InlineData(true, 3.6)]
    public void VisualStyle_DesktopOverlay_KeepsAllFourCornersTransparent(bool shaderPipeline, double seconds)
    {
        using var harness = new RenderHarness { Document = CreateVisualDocument(), UseShaderPipeline = shaderPipeline };
        var settings = AppSettings.Default with { ActiveStyle = OverlayStyleId.DomeGridVisual };
        using var bmp = harness.RenderSequence(settings, StageRenderSurfaceMode.DesktopOverlay, seconds, frames: 60);

        bmp.GetPixel(0, 0).Alpha.Should().Be(0);
        bmp.GetPixel(bmp.Width - 1, 0).Alpha.Should().Be(0);
        bmp.GetPixel(0, bmp.Height - 1).Alpha.Should().Be(0);
        bmp.GetPixel(bmp.Width - 1, bmp.Height - 1).Alpha.Should().Be(0);
        CountLitPixels(bmp).Should().BeGreaterThan(60);
    }

    [Fact]
    public void VisualStyle_ReducedMotion_RendersDeterministically()
    {
        var settings = AppSettings.Default with
        {
            ActiveStyle = OverlayStyleId.DomeGridVisual,
            ReducedMotion = true,
            AudioVisualizerMode = AudioVisualizerMode.None
        };

        using var aHarness = new RenderHarness { Document = CreateVisualDocument() };
        using var a = aHarness.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 3.6, frames: 12);
        using var bHarness = new RenderHarness { Document = CreateVisualDocument() };
        using var b = bHarness.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 3.6, frames: 40);
        a.GetPixelSpan().SequenceEqual(b.GetPixelSpan()).Should().BeTrue("no wobble, twinkle or draw-on in Reduced Motion");
    }

    // ---------------------------------------------------------------- blurred album art backdrop (both styles)

    [Theory]
    [InlineData(OverlayStyleId.DomeGrid)]
    [InlineData(OverlayStyleId.DomeGridVisual)]
    public void Stage_AlbumArt_TintsSpotlightWithCoverColours_WithoutShiftingItsLightness(OverlayStyleId style)
    {
        var settings = AppSettings.Default with { ActiveStyle = style, AudioVisualizerMode = AudioVisualizerMode.None };
        using var plainHarness = new RenderHarness { Width = 640f, Height = 360f };
        using var plain = plainHarness.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 1.55);
        using var artHarness = new RenderHarness { Width = 640f, Height = 360f, AlbumArt = CreateSplitCover() };
        using var withArt = artHarness.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 1.55);

        // Red-left / blue-right cover: the left of the stage turns warmer than the right.
        var (lr, _, lb) = AverageRgb(withArt, new SKRectI(60, 120, 200, 240));
        var (rr, _, rb) = AverageRgb(withArt, new SKRectI(440, 120, 580, 240));
        (lr - lb).Should().BeGreaterThan((rr - rb) + 25, "the cover's colours show through the spotlight");

        // Soft-light keeps the lit text zone's lightness close to the reference, so ink contrast holds.
        var plainLuma = AverageLuma(plain, new SKRectI(260, 130, 380, 230));
        var artLuma = AverageLuma(withArt, new SKRectI(260, 130, 380, 230));
        Math.Abs(artLuma - plainLuma).Should().BeLessThan(32);
    }

    [Fact]
    public void DesktopOverlay_WithAlbumArt_StillKeepsCornersTransparent()
    {
        using var harness = new RenderHarness { AlbumArt = CreateSplitCover(), UseShaderPipeline = true };
        var settings = AppSettings.Default with { ActiveStyle = OverlayStyleId.DomeGridVisual };
        using var bmp = harness.RenderSequence(settings, StageRenderSurfaceMode.DesktopOverlay, 31.85);
        bmp.GetPixel(0, 0).Alpha.Should().Be(0);
        bmp.GetPixel(bmp.Width - 1, bmp.Height - 1).Alpha.Should().Be(0);
    }

    private static AlbumArtPayload CreateSplitCover()
    {
        var info = new SKImageInfo(256, 256, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        using var paint = new SKPaint { Color = new SKColor(0xE1, 0x1D, 0x48) };
        surface.Canvas.DrawRect(new SKRect(0, 0, 128, 256), paint);
        paint.Color = new SKColor(0x1D, 0x4E, 0xD8);
        surface.Canvas.DrawRect(new SKRect(128, 0, 256, 256), paint);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return new AlbumArtPayload("split-cover-test", data.ToArray());
    }

    private static (float R, float G, float B) AverageRgb(SKBitmap bmp, SKRectI area)
    {
        double r = 0, g = 0, b = 0;
        var n = 0;
        for (var y = area.Top; y < area.Bottom; y += 2)
        {
            for (var x = area.Left; x < area.Right; x += 2)
            {
                var p = bmp.GetPixel(x, y);
                r += p.Red;
                g += p.Green;
                b += p.Blue;
                n++;
            }
        }

        return ((float)(r / n), (float)(g / n), (float)(b / n));
    }

    private static float AverageLuma(SKBitmap bmp, SKRectI area)
    {
        var (r, g, b) = AverageRgb(bmp, area);
        return (0.2126f * r) + (0.7152f * g) + (0.0722f * b);
    }

    /// <summary>Plain LRC annotated by the embedded starter lexicon so "fire" / "moon" carry semantic visuals.</summary>
    private static LyricsDocument CreateVisualDocument()
    {
        const string lrc = "[00:01.00]We keep setting fire tonight\n[00:05.00]Under the silver moon\n";
        var track = new TitleNormalizer().CreateIdentity("Visual Song", "Tester", "Album", TimeSpan.FromSeconds(20));
        var doc = new LyricsParser().ParseLrc(track, lrc, LyricsSourceKind.Demo, "Test", isFromCache: false);
        using var matcher = new StarterLexiconVisualMatcher();
        matcher.InitializeAsync().GetAwaiter().GetResult();
        return matcher.AnnotateDocument(doc);
    }

    /// <summary>Near-white pixels: only the die-cut sticker backing is this bright (the spotlight core is lavender).</summary>
    private static int CountStickerWhitePixels(SKBitmap bitmap)
    {
        var count = 0;
        for (var y = 0; y < bitmap.Height; y += 2)
        {
            for (var x = 0; x < bitmap.Width; x += 2)
            {
                var p = bitmap.GetPixel(x, y);
                if (p.Red > 240 && p.Green > 240 && p.Blue > 240)
                {
                    count++;
                }
            }
        }

        return count;
    }

    // ---------------------------------------------------------------- beta channel isolation

    [Theory]
    [InlineData("1.4.0-beta.1", true)]
    [InlineData("1.4.0-beta.1+a4ec142", true)]
    [InlineData("1.4.0-BETA", true)]
    [InlineData("1.3.4", false)]
    [InlineData("1.3.4+abcdef", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    public void AppChannel_DetectsBetaFromInformationalVersion(string? version, bool expectBeta)
    {
        var channel = AppChannel.FromInformationalVersion(version);
        channel.IsBeta.Should().Be(expectBeta);

        if (expectBeta)
        {
            channel.DataFolderName.Should().Be("LyricPulse-Beta");
            channel.SingleInstanceMutexName.Should().Be(@"Local\LyricPulse.Beta.SingleInstance");
            channel.ShowWindowEventName.Should().Be(@"Local\LyricPulse.Beta.ShowWindow");
            channel.StartDemoEventName.Should().Be(@"Local\LyricPulse.Beta.StartDemo");
            channel.WindowTitle.Should().Be("LyricPulse [BETA]");
            channel.SettingsFilePath.Should().EndWith(Path.Combine("LyricPulse-Beta", "settings.json"));
        }
        else
        {
            channel.DataFolderName.Should().Be("LyricPulse");
            channel.SingleInstanceMutexName.Should().Be(@"Local\LyricPulse.SingleInstance");
            channel.WindowTitle.Should().Be("LyricPulse");
            channel.SettingsFilePath.Should().EndWith(Path.Combine("LyricPulse", "settings.json"));
        }
    }

    // ---------------------------------------------------------------- helpers

    private static int CountLitPixels(SKBitmap bitmap)
    {
        var count = 0;
        for (var y = 0; y < bitmap.Height; y += 2)
        {
            for (var x = 0; x < bitmap.Width; x += 2)
            {
                if (bitmap.GetPixel(x, y).Alpha > 18)
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static int Luma(SKColor c) => (c.Red * 3 + c.Green * 6 + c.Blue) / 10;

    /// <summary>Plain LRC with an 8 s intro and an instrumental gap (synthesized word timings, like LRCLIB).</summary>
    private static LyricsDocument CreateIntroGapDocument()
    {
        const string lrc = "[00:08.00]Yeah, ah\n[00:11.00]I keep on walking down this road tonight\n[00:14.00]Nothing gonna stop me now\n[00:26.00]Back again we ride\n";
        var track = new TitleNormalizer().CreateIdentity("Gap Song", "Tester", "Album", TimeSpan.FromSeconds(40));
        return new LyricsParser().ParseLrc(track, lrc, LyricsSourceKind.Demo, "Test", isFromCache: false);
    }

    /// <summary>Pixels painted in the reference maroon or teal word inks (grid lines and vignette use neither).</summary>
    private static int CountInkPixels(SKBitmap bitmap)
    {
        var count = 0;
        foreach (var ink in new[] { DomeGridPalette.Reference.Ink0.ToSkColorWithAlpha(1f), DomeGridPalette.Reference.Ink2.ToSkColorWithAlpha(1f) })
        {
            for (var y = 0; y < bitmap.Height; y += 2)
            {
                for (var x = 0; x < bitmap.Width; x += 2)
                {
                    var p = bitmap.GetPixel(x, y);
                    var d = Math.Abs(p.Red - ink.Red) + Math.Abs(p.Green - ink.Green) + Math.Abs(p.Blue - ink.Blue);
                    if (d < 24)
                    {
                        count++;
                    }
                }
            }
        }

        return count;
    }

    private static SKColor SampleBrightest(SKBitmap bmp)
    {
        var best = SKColors.Black;
        for (var y = 0; y < bmp.Height; y += 4)
        {
            for (var x = 0; x < bmp.Width; x += 4)
            {
                var c = bmp.GetPixel(x, y);
                if (Luma(c) > Luma(best))
                {
                    best = c;
                }
            }
        }

        return best;
    }

    private sealed class RenderHarness : IDisposable
    {
        private readonly FontAssetRegistry _fonts = new();
        private readonly ShaderLibrary _shaders = new();
        private readonly OffscreenSurfacePool _pool = new();
        private readonly LegibilityPipeline _legibility = new();
        private readonly LyricStyleRouter _router = new();
        private LyricsDocument _doc = new DemoSongProvider(new LyricsParser(), new TitleNormalizer()).GetDemoDocument();

        /// <summary>Overrides the demo document (e.g. a plain LRC with an intro and an instrumental gap).</summary>
        public LyricsDocument Document
        {
            get => _doc;
            init => _doc = value;
        }

        /// <summary>Runs the offscreen DirectionalMotionBlur13 + EllipticalBulge pipeline on the CPU backend.</summary>
        public bool UseShaderPipeline { get; init; }

        public float Width { get; init; } = 640f;

        /// <summary>Optional album cover delivered with every snapshot (as a live track would).</summary>
        public AlbumArtPayload? AlbumArt { get; init; }

        public float Height { get; init; } = 360f;

        public SKBitmap RenderSequence(AppSettings settings, StageRenderSurfaceMode mode, double seconds, int frames = 24, double stepSeconds = Dt)
        {
            FrameRenderPacket packet = null!;
            for (var step = 0; step < frames; step++)
            {
                var t = seconds - ((frames - 1 - step) * stepSeconds);
                packet = BuildPacket(settings, mode, TimeSpan.FromSeconds(Math.Max(0.0, t)), renderTime: 10.0 + (step * Dt));
                _router.AdvancePhysics(in packet);
            }

            var info = new SKImageInfo((int)Width, (int)Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info);
            surface.Canvas.Clear(SKColors.Transparent);
            var ctx = new StyleRenderContext(surface.Canvas, null, _fonts, _shaders, _pool, _legibility, packet, false, UseShaderPipeline, UseShaderPipeline);
            _router.Render(in ctx);
            using var image = surface.Snapshot();
            return SKBitmap.FromImage(image);
        }

        private FrameRenderPacket BuildPacket(AppSettings settings, StageRenderSurfaceMode mode, TimeSpan position, double renderTime)
        {
            var snap = new OverlayPlaybackSnapshot(
                Track: _doc.Track,
                Document: _doc,
                LyricsStatus: LyricsStatus.Synced,
                PlaybackState: MediaPlaybackState.Playing,
                PlayerKind: MediaPlayerKind.Spotify,
                SourceAppUserModelId: "Spotify.exe",
                RawPosition: position,
                EffectivePosition: position,
                ActiveSlice: ActiveLyricSlice.Resolve(_doc, position),
                ActivePalette: AlbumAccentPalette.DemoNeonHorizon,
                TargetPalette: AlbumAccentPalette.DemoNeonHorizon,
                TimingOffset: new TimingOffsetState(_doc.Track.CacheKey, TimeSpan.Zero, false),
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
                AudioMetrics: AudioFrameMetrics.Silent,
                AlbumArt: AlbumArt);

            return OverlayFrameAdapter.FromPlaybackSnapshot(
                snap,
                viewportWidthDip: Width,
                viewportHeightDip: Height,
                renderScaling: 1.0f,
                renderTimeSeconds: renderTime,
                deltaSeconds: Dt,
                surfaceMode: mode);
        }

        public void Dispose()
        {
            _router.Dispose();
            _legibility.Dispose();
            _pool.Dispose();
            _shaders.Dispose();
            _fonts.Dispose();
        }
    }
}
