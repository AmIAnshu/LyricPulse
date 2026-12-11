using System.Collections.Immutable;
using AwesomeAssertions;
using LyricPulse.Core.Audio;
using LyricPulse.Core.Color;
using LyricPulse.Core.Lyrics;
using LyricPulse.Core.Models;
using LyricPulse.Core.Runtime;
using LyricPulse.Rendering.Color;
using LyricPulse.Rendering.Fonts;
using LyricPulse.Rendering.Host;
using LyricPulse.Rendering.Legibility;
using LyricPulse.Rendering.Shaders;
using LyricPulse.Rendering.Styles;
using LyricPulse.Rendering.Styles.LyricFlow;
using SkiaSharp;
using Xunit;

namespace LyricPulse.Tests.Rendering;

public sealed class LyricFlowStyleTests
{
    private static readonly LyricsParser Parser = new();

    private static LyricsDocument Parse(string lrc) =>
        Parser.ParseLrc(DemoDocument.Track, lrc, LyricsSourceKind.LocalSidecar, "Test", isFromCache: false);

    private static LyricsDocument DemoDocument { get; } =
        new DemoSongProvider(new LyricsParser(), new TitleNormalizer()).GetDemoDocument();

    // ---- Tunnel timing ---------------------------------------------------------------------------------------

    [Fact]
    public void Tunnel_HandsOffAtWordStarts_GroupsBackingVocals_AndStripsSpeakerCues()
    {
        using var harness = new FlowHarness();
        var grouped = Parse("[00:00.00]<00:00.00>First second <00:01.00>Third\n[00:03.00]Last line");
        harness.Sample(grouped, 0.10).Active!.Value.Text.Should().Be("First second");
        foreach (var seconds in new[] { 0.10, 0.50, 0.99, 1.0, 1.04 })
        {
            var slice = ActiveLyricSlice.Resolve(grouped, TimeSpan.FromSeconds(seconds));
            harness.Sample(grouped, seconds).Active!.Value.Text.Should().Be(StyleLayoutHelper.ResolveWordTriad(slice).Active!.Text);
        }

        var backing = Parse("[00:00.00]<00:00.00>Lead <00:00.40>(stay <00:00.65>with <00:00.90>me) <00:01.25>now " +
            "<00:01.60>[hold <00:01.85>on] <00:02.20>please");
        harness.Sample(backing, 0.399).Active!.Value.Text.Should().Be("Lead");
        harness.Sample(backing, 0.40).Active!.Value.Text.Should().Be("(stay with me)");
        harness.Sample(backing, 1.20).Active!.Value.Text.Should().Be("(stay with me)");
        harness.Sample(backing, 1.25).Active!.Value.Text.Should().Be("now");
        harness.Sample(backing, 1.85).Active!.Value.Text.Should().Be("[hold on]");
        harness.Sample(backing, 2.20).Active!.Value.Text.Should().Be("please");

        var duet = Parse("[00:00.00]<00:00.00>Sender: <00:00.10>Are <00:00.40>you <00:00.75>here?\n" +
            "[00:01.20]<00:01.20>Receiver: <00:01.28>Yes <00:01.55>I <00:01.85>am");
        harness.Sample(duet, 1.50).Active!.Value.Text.Should().Be("Yes");
    }

    [Fact]
    public void Tunnel_CameraDolliesWordsInFromTheMist_ActiveLands_AndDepartingRushesPast()
    {
        using var harness = new FlowHarness();
        var doc = Parse("[00:00.00]<00:00.00>one <00:01.00>two <00:02.00>three <00:03.00>four <00:04.00>five\n[00:08.00]end");

        // Just after "two" starts: it is still gliding in from the first depth slot, "one" begins to depart.
        var arriving = harness.Sample(doc, 1.02);
        arriving.Active!.Value.Text.Should().Be("two");
        arriving.Active.Value.Depth.Should().BeInRange(0.6f, 1f);
        arriving.Departing!.Value.Text.Should().Be("one");
        arriving.Departing.Value.Depart.Should().BeInRange(0f, 0.1f);
        arriving.Up1!.Value.Text.Should().Be("three");
        arriving.Up1.Value.Depth.Should().BeGreaterThan(1.6f);
        arriving.CursorSpeed.Should().BeGreaterThan(0.5f, "the camera is mid-dolly");

        // Landed: active on the focal plane, upcoming one, two and three slots back, receding into the mist.
        var landed = harness.Sample(doc, 1.5);
        landed.Active!.Value.Depth.Should().BeApproximately(0f, 0.01f);
        landed.Up1!.Value.Depth.Should().BeApproximately(1f, 0.01f);
        landed.Up2!.Value.Text.Should().Be("four");
        landed.Up2.Value.Depth.Should().BeApproximately(2f, 0.01f);
        landed.Up3!.Value.Text.Should().Be("five");
        harness.Sample(doc, 1.32).Departing!.Value.Depart.Should().BeInRange(0.4f, 0.7f);
        harness.Sample(doc, 1.7).Departing.Should().BeNull();

        // While a word holds the camera keeps creeping forward, so nothing ever sits dead still...
        var held = harness.Sample(doc, 1.95);
        held.Active!.Value.Depth.Should().BeInRange(-LyricFlowTunnel.CreepAmount, -0.005f);
        held.CursorSpeed.Should().BeGreaterThan(0f);

        // ...and the hand-off to the next word is continuous: no depth pops at a word start.
        var before = harness.Sample(doc, 1.999).Up1!.Value;
        var after = harness.Sample(doc, 2.001).Active!.Value;
        after.Text.Should().Be(before.Text);
        after.Depth.Should().BeApproximately(before.Depth, 0.02f);

        // Out of a break the next word flies in from deep in the mist as its entry nears.
        var gap = Parse("[00:03.00]<00:03.00>Hi <00:03.50>there\n[00:09.00]end");
        harness.Sample(gap, 0.5).Up1.Should().BeNull("words stay hidden while the cover owns the stage");
        var far = harness.Sample(gap, 2.0).Up1!.Value.Depth;
        var near = harness.Sample(gap, 2.8).Up1!.Value.Depth;
        far.Should().BeGreaterThan(1.6f);
        near.Should().BeInRange(1f, far - 0.5f);
        harness.Sample(gap, 2.0).NextStartIn.Should().BeApproximately(1f, 0.01f);

        // Pseudo-perspective: recede smaller, dimmer and hazier; departing grows to 2.4x as it fades.
        TunnelProjection.Scale(0f).Should().Be(1f);
        TunnelProjection.Scale(1f).Should().BeApproximately(0.68f, 0.01f);
        TunnelProjection.Scale(3f).Should().BeInRange(0.39f, 0.42f);
        TunnelProjection.Scale(5f).Should().BeLessThan(0.26f);
        TunnelProjection.Scale(-0.1f).Should().BeGreaterThan(1f);
        TunnelProjection.Opacity(1f).Should().BeApproximately(0.52f, 0.01f);
        TunnelProjection.Opacity(3f).Should().BeApproximately(0.22f, 0.01f);
        TunnelProjection.Opacity(TunnelProjection.FarDepth).Should().Be(0f);
        TunnelProjection.Fog(0.5f).Should().Be(0f);
        TunnelProjection.Fog(4.5f).Should().Be(1f);
        TunnelProjection.Offset(2f, 1f).Y.Should().BeLessThan(TunnelProjection.Offset(1f, 1f).Y);
        Math.Abs(TunnelProjection.Offset(4.8f, 1f).X).Should().BeLessThan(Math.Abs(TunnelProjection.Offset(1.5f, 1f).X), "far words converge on the vanishing point");
        TunnelProjection.Depart(1f).Scale.Should().BeApproximately(TunnelProjection.DepartScale, 0.001f);
        TunnelProjection.Depart(0.25f).Drop.Should().BeGreaterThan(0.1f, "it clears the focal zone early");
        TunnelProjection.Depart(1f).Opacity.Should().Be(0f);

        // A long pause: the word holds, lingers, then departs on its own; the next words wait in depth.
        var pause = Parse("[00:00.00]<00:00.00>Wait\n[00:06.00]<00:06.00>Go <00:06.50>now");
        var end = pause.Lines[0].Words[^1].EndTime.TotalSeconds;
        harness.Sample(pause, end + 0.2).Active!.Value.Text.Should().Be("Wait");
        var gone = harness.Sample(pause, end + LyricFlowTunnel.LingerSeconds + 0.1);
        gone.Active.Should().BeNull();
        gone.Departing!.Value.Text.Should().Be("Wait");
        harness.Sample(pause, 6.05).Active!.Value.Text.Should().Be("Go");
    }

    [Fact]
    public void Tunnel_RepeatedWordsCascadeAsAlternatingEchoes()
    {
        using var harness = new FlowHarness();
        var doc = Parse("[00:00.00]<00:00.00>got <00:00.40>to <00:00.80>try, <00:01.10>try, <00:01.40>try, <00:01.70>again\n[00:04.00]end");
        var frame = harness.Sample(doc, 0.5);
        frame.Up1!.Value.Text.Should().Be("try,");
        frame.Up2!.Value.Text.Should().Be("try,");
        Math.Sign(frame.Up1.Value.Stagger).Should().NotBe(Math.Sign(frame.Up2.Value.Stagger));
        Math.Abs(frame.Up2.Value.Stagger).Should().Be(1.3f);
        Math.Abs(frame.Up3!.Value.Stagger).Should().Be(1.3f);
    }

    // ---- Cover intro and dock ----------------------------------------------------------------------------------

    [Fact]
    public void Cover_SitsCentredBeforeVocals_GlidesSlowlyToTheCornerDock_AndReturnsOnALongBreak()
    {
        using var harness = new FlowHarness();
        var doc = Parse("[00:04.00]<00:04.00>Here <00:04.40>we <00:04.80>go <00:05.20>now\n[00:20.00]<00:20.00>Back");
        harness.Document = doc;

        harness.Run(0.0, 2.5);
        harness.Renderer.DockProgress.Should().Be(0f, "the cover waits dead centre before the first lyric");

        // The swoop starts ahead of the first word and takes its time: a cinematic, overshoot-free glide.
        var maxStep = 0f;
        var maxDock = 0f;
        var last = harness.Renderer.DockProgress;
        for (var t = 2.5; t < 5.0 - 1e-6; t += 1.0 / 60.0)
        {
            harness.Run(t, t + (1.0 / 60.0));
            maxStep = Math.Max(maxStep, Math.Abs(harness.Renderer.DockProgress - last));
            last = harness.Renderer.DockProgress;
            maxDock = Math.Max(maxDock, last);
            if (Math.Abs(t - 3.2) < 0.008)
            {
                harness.Renderer.DockProgress.Should().BeInRange(0.2f, 0.8f, "the glide is under way but unhurried");
            }
        }

        maxStep.Should().BeLessThan(0.03f, "no frame jumps");
        maxDock.Should().BeLessThan(1.01f, "the dock never overshoots");
        harness.Renderer.DockProgress.Should().BeInRange(0.95f, 1.001f);
        harness.Renderer.BurstCount.Should().BeGreaterThan(0, "word one fires a warp burst");

        var docked = LyricFlowStyleRenderer.ResolveCoverRect(1280, 720, compact: false, dock: 1f);
        docked.Width.Should().BeInRange(46f, 54f);
        docked.MidX.Should().BeGreaterThan(1280 * 0.9f);
        docked.MidY.Should().BeGreaterThan(720 * 0.85f);
        var centred = LyricFlowStyleRenderer.ResolveCoverRect(1280, 720, compact: false, dock: 0f);
        centred.MidX.Should().Be(640f);
        centred.Height.Should().BeApproximately(720 * LyricFlowStyleRenderer.CoverCenterFraction, 0.5f);
        // Under 900 DIPs the thumbnail clears the Studio's transport dock.
        LyricFlowStyleRenderer.ResolveCoverRect(800, 600, compact: false, dock: 1f).Bottom.Should().BeLessThan(600 - 110);

        // A long instrumental break: the cover glides back to centre.
        harness.Run(5.0, 14.0);
        harness.Renderer.DockProgress.Should().BeLessThan(0.05f);
    }

    [Fact]
    public void Cover_StaysDockedThroughAShortGap()
    {
        using var harness = new FlowHarness();
        harness.Document = Parse("[00:01.00]<00:01.00>one <00:01.30>two\n[00:04.50]<00:04.50>three <00:04.80>four\n[00:09.00]end");
        harness.Run(0.0, 2.5);
        var lowest = 1f;
        for (var t = 2.5; t < 4.6; t += 0.1)
        {
            harness.Run(t, t + 0.1);
            lowest = Math.Min(lowest, harness.Renderer.DockProgress);
        }

        lowest.Should().BeGreaterThan(0.9f, "a short gap must not bounce the cover back to centre");
    }

    [Fact]
    public void Cover_PausedPlaybackReturnsTheCoverToCentre()
    {
        using var harness = new FlowHarness();
        harness.Document = Parse("[00:00.00]<00:00.00>Here <00:00.40>we <00:00.80>go <00:01.20>now\n[00:09.00]end");
        harness.Run(0.0, 1.0);
        harness.Renderer.DockProgress.Should().BeGreaterThan(0.9f);
        harness.State = MediaPlaybackState.Paused;
        harness.Run(1.0, 3.0, advanceSong: false);
        harness.Renderer.DockProgress.Should().BeLessThan(0.05f);
    }

    // ---- Album theme -------------------------------------------------------------------------------------------

    [Fact]
    public void Tint_MonochromeAndMissingCoversGetChampagne_ColourfulCoversLendTheirHue()
    {
        using (var demo = new FlowHarness { DemoMode = true })
        {
            demo.Run(0.0, 0.1);
            demo.Renderer.Tint.IsChampagne.Should().BeTrue();
        }

        using (var none = new FlowHarness())
        {
            none.Run(0.0, 0.1);
            none.Renderer.Tint.IsChampagne.Should().BeTrue();
            none.Renderer.HasCoverTexture.Should().BeFalse();
        }

        using (var grey = new FlowHarness())
        {
            grey.UseCover(CreateCover("grey", c =>
            {
                c.Clear(new SKColor(40, 40, 40));
                using var paint = new SKPaint { Color = new SKColor(225, 225, 225) };
                c.DrawCircle(128, 110, 60, paint);
            }));
            grey.Run(0.0, 0.1);
            grey.Renderer.HasCoverTexture.Should().BeTrue();
            grey.Renderer.Tint.IsChampagne.Should().BeTrue("a black-and-white cover keeps the warm silver look");
        }

        using var red = new FlowHarness();
        red.UseCover(CreateCover("red", c =>
        {
            c.Clear(new SKColor(30, 6, 10));
            using var paint = new SKPaint { Color = new SKColor(230, 30, 50) };
            c.DrawRect(30, 30, 196, 196, paint);
        }));
        red.Run(0.0, 0.1);
        var tint = red.Renderer.Tint;
        tint.IsChampagne.Should().BeFalse();
        ((int)tint.Rim.R).Should().BeGreaterThan(tint.Rim.G + 25);
        ((int)tint.Glow.R).Should().BeGreaterThan(tint.Glow.B + 20);

        // The perimeter neon on the stage carries the cover's hue.
        using var frame = red.RenderStage(1.0);
        var edge = frame.GetPixel(red.Width / 2, red.Height - 2);
        ((int)edge.Red).Should().BeGreaterThan(edge.Blue + 20);
    }

    [Fact]
    public void Perimeter_RespectsEdgeGlowOff_AndReplacesTheGlobalRim()
    {
        using var on = new FlowHarness();
        on.Run(0.0, 0.5);
        using var lit = on.RenderStage(0.5);

        using var off = new FlowHarness { Settings = AppSettings.Default with { EdgeGlowMode = EdgeGlowMode.Off } };
        off.Run(0.0, 0.5);
        using var dark = off.RenderStage(0.5);

        Luma(lit.GetPixel(on.Width / 2, on.Height - 2)).Should().BeGreaterThan(Luma(dark.GetPixel(off.Width / 2, off.Height - 2)) + 40);
        (on.Renderer is IOwnsPerimeterGlow).Should().BeTrue();
    }

    [Fact]
    public void Intro_DrawsNoClockOrDate_OnlyTheLitCover()
    {
        using var harness = new FlowHarness { Settings = AppSettings.Default with { EdgeGlowMode = EdgeGlowMode.Off } };
        harness.Document = Parse("[00:20.00]<00:20.00>Later");
        harness.Run(0.0, 0.5);
        using var frame = harness.RenderForegroundOnly(0.5);
        var card = LyricFlowStyleRenderer.ResolveCoverRect(harness.Width, harness.Height, compact: false, dock: 0f);

        // Nothing crisp above the card: no clock, no date, no title text.
        var maxAlpha = 0;
        for (var y = 0; y < (int)(card.Top - (harness.Height * 0.05f)); y++)
        {
            for (var x = 0; x < harness.Width; x++)
            {
                maxAlpha = Math.Max(maxAlpha, frame.GetPixel(x, y).Alpha);
            }
        }

        maxAlpha.Should().BeLessThan(140);
        frame.GetPixel((int)card.MidX, (int)card.MidY).Alpha.Should().Be(255, "the cover card itself is drawn");
    }

    // ---- Visual variant ------------------------------------------------------------------------------------------

    [Fact]
    public void VisualVariant_DrawsTheIconInlineBesideTheWord()
    {
        var star = new WordVisualMatch(VisualKind.FluentIcon, "", "ic_fluent_star_24_filled", "star", 1.0f, true, "⭐");
        var doc = Parse("[00:00.00]<00:00.00>shine <00:01.00>star\n[00:05.00]end");
        var line = doc.Lines[0];
        doc = doc with { Lines = doc.Lines.SetItem(0, line with { Words = line.Words.SetItem(1, line.Words[1] with { Visual = star }) }) };

        using var plain = new FlowHarness { Document = doc };
        using var visual = new FlowHarness(withVisuals: true) { Document = doc };
        plain.Renderer.StyleId.Should().Be(OverlayStyleId.LyricFlow);
        visual.Renderer.StyleId.Should().Be(OverlayStyleId.LyricFlowVisual);
        plain.Run(0.0, 1.6);
        visual.Run(0.0, 1.6);
        using var a = plain.RenderStage(1.6);
        using var b = visual.RenderStage(1.6);

        // Right of the word's centre the visual variant lights extra pixels (the inline icon).
        var focalY = (int)(plain.Height * LyricFlowStyleRenderer.FocalYFraction);
        var extra = 0;
        for (var x = plain.Width / 2; x < plain.Width * 0.85f; x++)
        {
            for (var y = focalY - 40; y < focalY + 40; y++)
            {
                if (Luma(b.GetPixel(x, y)) > Luma(a.GetPixel(x, y)) + 60)
                {
                    extra++;
                }
            }
        }

        extra.Should().BeGreaterThan(40);
    }

    // ---- Accessibility and overlay -----------------------------------------------------------------------------

    [Fact]
    public void ReducedMotion_ShowsAStillComposition()
    {
        using var harness = new FlowHarness { Settings = AppSettings.Default with { ReducedMotion = true } };
        var doc = Parse("[00:00.00]<00:00.00>one <00:01.00>two <00:02.00>three\n[00:06.00]end");
        harness.Document = doc;
        harness.Run(0.0, 1.05);

        harness.Renderer.DockProgress.Should().Be(1f, "Reduced Motion snaps the cover instead of swooping");
        harness.Renderer.Streaks.LiveCount.Should().Be(0);
        var frame = harness.Sample(doc, 1.02);
        frame.Departing.Should().BeNull();
        frame.Active!.Value.Depth.Should().Be(0f);

        using var first = harness.RenderStage(1.05, renderTime: 3.0);
        using var second = harness.RenderStage(1.05, renderTime: 9.0, beat: 1f);
        first.Bytes.AsSpan().SequenceEqual(second.Bytes).Should().BeTrue("nothing animates under Reduced Motion");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DesktopOverlay_KeepsCornersAndEdgesTransparent(bool shaders)
    {
        using var harness = new FlowHarness { UseShaderPipeline = shaders };
        harness.Document = Parse("[00:00.00]<00:00.00>Overflowingly <00:00.30>long <00:00.60>lyric <00:00.90>words\n[00:04.00]end");
        foreach (var seconds in new[] { 0.05, 0.35, 0.5, 0.75, 1.1, 2.0 })
        {
            harness.Run(0.0, seconds);
            using var frame = harness.RenderOverlay(seconds);
            var w = harness.Width - 1;
            var h = harness.Height - 1;
            foreach (var (x, y) in new[] { (0, 0), (w, 0), (0, h), (w, h), (w / 2, 0), (w / 2, h), (0, h / 2), (w, h / 2) })
            {
                frame.GetPixel(x, y).Alpha.Should().Be(0, $"overlay pixel ({x},{y}) at {seconds}s");
            }
        }
    }

    [Fact]
    public void DepartingWord_RendersThroughTheMotionBlurShader()
    {
        using var blurred = new FlowHarness { UseShaderPipeline = true };
        using var plain = new FlowHarness { UseShaderPipeline = false };
        var doc = Parse("[00:00.00]<00:00.00>rush <00:01.00>past <00:02.00>me\n[00:05.00]end");
        blurred.Document = doc;
        plain.Document = doc;
        blurred.Run(0.0, 1.2);
        plain.Run(0.0, 1.2);
        blurred.Sample(doc, 1.2).Departing.Should().NotBeNull();
        using var a = blurred.RenderStage(1.2);
        using var b = plain.RenderStage(1.2);
        a.Bytes.AsSpan().SequenceEqual(b.Bytes).Should().BeFalse();
    }

    [Fact]
    public void Registration_UsesTheCompositeStageAndChampagneFallbackPalette()
    {
        using var router = new LyricStyleRouter();
        router.ResolveRenderer(OverlayStyleId.LyricFlow).Should().BeOfType<LyricFlowStyleRenderer>();
        router.ResolveRenderer(OverlayStyleId.LyricFlowVisual).StyleId.Should().Be(OverlayStyleId.LyricFlowVisual);
        (router.ResolveRenderer(OverlayStyleId.LyricFlow) is IStageCompositeStyle).Should().BeTrue();
        (router.ResolveRenderer(OverlayStyleId.LyricFlow) is IOwnsInstrumentalPresentation).Should().BeTrue();
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------

    private static int Luma(SKColor c) => ((c.Red * 3) + (c.Green * 6) + c.Blue) / 10;

    private static AlbumArtPayload CreateCover(string hash, Action<SKCanvas> paint)
    {
        var info = new SKImageInfo(256, 256, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        paint(surface.Canvas);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return new AlbumArtPayload(hash, data.ToArray());
    }

    internal sealed class RenderedFrame : IDisposable
    {
        public RenderedFrame(SKBitmap bitmap, byte[] bytes)
        {
            Bitmap = bitmap;
            Bytes = bytes;
        }

        public SKBitmap Bitmap { get; }

        public byte[] Bytes { get; }

        public SKColor GetPixel(int x, int y) => Bitmap.GetPixel(x, y);

        public void Dispose() => Bitmap.Dispose();
    }

    internal sealed class FlowHarness : IDisposable
    {
        private const float Dt = 1f / 60f;
        private readonly FontAssetRegistry _fonts = new();
        private readonly ShaderLibrary _shaders = new();
        private readonly OffscreenSurfacePool _pool = new();
        private readonly LegibilityPipeline _legibility = new();
        private AlbumArtPayload? _art;
        private AlbumAccentPalette _palette = AlbumAccentPalette.Default;
        private double _renderTime;

        public FlowHarness(bool withVisuals = false) => Renderer = new LyricFlowStyleRenderer(withVisuals);

        public LyricFlowStyleRenderer Renderer { get; }

        public LyricsDocument Document { get; set; } = DemoDocument;

        public AppSettings Settings { get; set; } = AppSettings.Default with { EdgeGlowMode = EdgeGlowMode.NeonRim };

        public MediaPlaybackState State { get; set; } = MediaPlaybackState.Playing;

        public bool DemoMode { get; init; }

        public bool UseShaderPipeline { get; init; } = true;

        public int Width { get; init; } = 640;

        public int Height { get; init; } = 360;

        private double _songSeconds;

        public void UseCover(AlbumArtPayload art)
        {
            _art = art;
            _palette = new SkiaAlbumColorExtractor().Extract(art);
        }

        public TunnelFrame Sample(LyricsDocument document, double seconds)
        {
            var previous = Document;
            Document = document;
            try
            {
                return Renderer.SampleTunnel(BuildPacket(seconds, StageRenderSurfaceMode.StageCanvas, 0, 0f));
            }
            finally
            {
                Document = previous;
            }
        }

        /// <summary>Advances the renderer at 60 fps from <paramref name="from"/> to <paramref name="to"/> seconds.</summary>
        public void Run(double from, double to, bool advanceSong = true)
        {
            var frames = Math.Max(1, (int)Math.Round((to - from) / Dt));
            for (var i = 1; i <= frames; i++)
            {
                _renderTime += Dt;
                _songSeconds = advanceSong ? from + ((to - from) * i / frames) : _songSeconds;
                var packet = BuildPacket(_songSeconds, StageRenderSurfaceMode.StageCanvas, _renderTime, Dt);
                Renderer.Advance(in packet, default);
            }
        }

        public RenderedFrame RenderStage(double seconds, double? renderTime = null, float beat = 0f)
        {
            var packet = BuildPacket(seconds, StageRenderSurfaceMode.StageCanvas, renderTime ?? _renderTime, Dt, beat);
            return Draw(packet, (in StyleRenderContext context) =>
            {
                context.Canvas.Clear(SKColors.Black);
                var composite = (IStageCompositeStyle)Renderer;
                composite.RenderStageBackdrop(in context);
                composite.RenderStageForeground(in context, new LifecycleFrameState(1f, false, 0f, 0f, null, 0f, false));
            });
        }

        public RenderedFrame RenderForegroundOnly(double seconds)
        {
            var packet = BuildPacket(seconds, StageRenderSurfaceMode.StageCanvas, _renderTime, Dt);
            return Draw(packet, (in StyleRenderContext context) =>
                ((IStageCompositeStyle)Renderer).RenderStageForeground(in context, new LifecycleFrameState(1f, false, 0f, 0f, null, 0f, false)));
        }

        public RenderedFrame RenderOverlay(double seconds)
        {
            var packet = BuildPacket(seconds, StageRenderSurfaceMode.DesktopOverlay, _renderTime, Dt);
            return Draw(packet, (in StyleRenderContext context) => Renderer.Render(in context, default));
        }

        private delegate void DrawAction(in StyleRenderContext context);

        private RenderedFrame Draw(FrameRenderPacket packet, DrawAction draw)
        {
            using var surface = SKSurface.Create(new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            surface.Canvas.Clear(SKColors.Transparent);
            var context = new StyleRenderContext(surface.Canvas, null, _fonts, _shaders, _pool, _legibility, packet,
                IsGpuBackend: false, ShadersEnabled: UseShaderPipeline, AllowCpuShaders: UseShaderPipeline);
            draw(in context);
            using var image = surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return new RenderedFrame(SKBitmap.FromImage(image), data.ToArray());
        }

        private FrameRenderPacket BuildPacket(double seconds, StageRenderSurfaceMode mode, double renderTime, float dt, float beat = 0f)
        {
            var position = TimeSpan.FromSeconds(seconds);
            var audio = beat > 0f ? AudioFrameMetrics.Silent with { BeatPulse = beat, BassEnergy = beat } : AudioFrameMetrics.Silent;
            var snap = new OverlayPlaybackSnapshot(
                Track: Document.Track,
                Document: Document,
                LyricsStatus: LyricsStatus.Synced,
                PlaybackState: State,
                PlayerKind: MediaPlayerKind.Spotify,
                SourceAppUserModelId: "Spotify.exe",
                RawPosition: position,
                EffectivePosition: position,
                ActiveSlice: ActiveLyricSlice.Resolve(Document, position),
                ActivePalette: _palette,
                TargetPalette: _palette,
                TimingOffset: new TimingOffsetState(Document.Track.CacheKey, TimeSpan.Zero, false),
                Settings: Settings,
                IsPlaying: State == MediaPlaybackState.Playing,
                IsDemoMode: DemoMode,
                IsFullscreenHidden: false,
                PausedSinceUtc: null,
                LastOffsetNudgeUtc: null,
                TrackGeneration: 1,
                SeekGeneration: 0,
                IsOsReducedMotion: false,
                OffsetGeneration: 0,
                IsStageWindowOpen: true,
                AudioMetrics: audio,
                AlbumArt: _art);

            return OverlayFrameAdapter.FromPlaybackSnapshot(snap, Width, Height, 1f, renderTime, dt,
                surfaceMode: mode, styleOverride: Renderer.StyleId);
        }

        public void Dispose()
        {
            Renderer.Dispose();
            _legibility.Dispose();
            _pool.Dispose();
            _shaders.Dispose();
            _fonts.Dispose();
        }
    }
}
