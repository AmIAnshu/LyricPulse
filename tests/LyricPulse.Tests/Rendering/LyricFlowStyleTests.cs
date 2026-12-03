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

public sealed class LyricFlowStyleTests
{
    [Fact]
    public void Render_UsesSongPositionAcrossHandoffAndSeek()
    {
        var document = new DemoSongProvider(new LyricsParser(), new TitleNormalizer()).GetDemoDocument();
        using var renderer = new LyricFlowStyleRenderer();
        using var fonts = new FontAssetRegistry();
        using var shaders = new ShaderLibrary();
        using var pool = new OffscreenSurfacePool();
        using var legibility = new LegibilityPipeline();

        foreach (var mode in new[] { StageRenderSurfaceMode.StageCanvas, StageRenderSurfaceMode.GalleryCard })
        {
            var frame = Draw(5.72, 0, mode, reduced: false);
            Assert.Equal(frame, Draw(5.72, 60, mode, reduced: false));
            Assert.False(frame.AsSpan().SequenceEqual(Draw(5.96, 60, mode, reduced: false)));
            Assert.False(frame.AsSpan().SequenceEqual(Draw(5.72, 60, mode, reduced: true)));
            renderer.ResetState();
            Assert.Equal(frame, Draw(5.72, 120, mode, reduced: false));
        }

        var twoWords = new LyricsParser().ParseLrc(document.Track,
            "[00:00.00]<00:00.00>MOVE <00:00.70>FAST\n[00:02.00]Next line",
            LyricsSourceKind.LocalSidecar, "Test", isFromCache: false);
        var first = HighlightCenter(Draw(0.18, 0, StageRenderSurfaceMode.StageCanvas, reduced: false, twoWords));
        var second = HighlightCenter(Draw(0.88, 0, StageRenderSurfaceMode.StageCanvas, reduced: false, twoWords));
        var staticFirst = HighlightCenter(Draw(0.18, 0, StageRenderSurfaceMode.StageCanvas, reduced: true, twoWords));
        var staticSecond = HighlightCenter(Draw(0.88, 0, StageRenderSurfaceMode.StageCanvas, reduced: true, twoWords));
        Assert.InRange(first, 295, 345);
        Assert.InRange(second, 295, 345);
        Assert.InRange(staticFirst, 295, 345);
        Assert.InRange(staticSecond, 295, 345);

        // A provider's multi-word cue keeps the same start and handoff as Fisheye.
        var grouped = new LyricsParser().ParseLrc(document.Track,
            "[00:00.00]<00:00.00>First second <00:01.00>Third\n[00:03.00]Last line",
            LyricsSourceKind.LocalSidecar, "Test", isFromCache: false);
        var start = Sample(grouped, 0.10);
        var arrival = Sample(grouped, 1.00);
        var midFlight = Sample(grouped, 1.04);
        var landed = Sample(grouped, 1.18);
        Assert.Equal("First second", start.Text);
        foreach (var seconds in new[] { 0.10, 0.50, 0.99, 1.0, 1.04 })
        {
            var slice = ActiveLyricSlice.Resolve(grouped, TimeSpan.FromSeconds(seconds));
            Assert.Equal(StyleLayoutHelper.ResolveWordTriad(slice).Active!.Text, Sample(grouped, seconds).Text);
        }
        Assert.Equal("Third", arrival.Text);
        Assert.Equal("Third", midFlight.Text);
        Assert.True(arrival.Zoom < midFlight.Zoom);
        Assert.True(arrival.Lens > landed.Lens);
        Assert.Equal(0f, midFlight.Tilt);
        Assert.Equal(0f, landed.Tilt);
        Assert.Equal("Third", Sample(grouped, 1.0).Text);
        Assert.True(Math.Abs(Sample(grouped, 3.02).Tilt) > 4f);
        Assert.Equal(0f, Sample(grouped, 3.26).Tilt);

        var cadence = new LyricsParser().ParseLrc(document.Track,
            "[00:00.00]<00:00.00>Quick <00:00.10>Held\n[00:02.10]Next line",
            LyricsSourceKind.LocalSidecar, "Test", isFromCache: false);
        Assert.True(Sample(cadence, 0.045).Zoom > Sample(cadence, 0.115).Zoom);
        Assert.True(Sample(cadence, 0.65).Zoom > Sample(cadence, 0.30).Zoom);
        Assert.Equal("Quick", Sample(cadence, 0.099).Text);
        Assert.Equal("Held", Sample(cadence, 0.10).Text);

        var gap = new LyricsParser().ParseLrc(document.Track, "[00:00.00]<00:00.00>Wait\n[00:03.00]Go",
            LyricsSourceKind.LocalSidecar, "Test", isFromCache: false);
        var wordEnd = gap.Lines[0].Words[^1].EndTime.TotalSeconds;
        Assert.Equal("Wait", Sample(gap, wordEnd + 0.18).Text);
        Assert.Equal(Sample(gap, wordEnd + 0.10), Sample(gap, wordEnd + 0.18));
        Assert.Null(SampleOrNone(gap, wordEnd + 0.25));
        Assert.Equal("Go", Sample(gap, 3).Text);

        var backingVocals = new LyricsParser().ParseLrc(document.Track,
            "[00:00.00]<00:00.00>Lead <00:00.40>(stay <00:00.65>with <00:00.90>me) <00:01.25>now " +
            "<00:01.60>[hold <00:01.85>on] <00:02.20>please",
            LyricsSourceKind.LocalSidecar, "Test", isFromCache: false);
        Assert.Equal("Lead", Sample(backingVocals, 0.399).Text);
        Assert.Equal("(stay with me)", Sample(backingVocals, 0.40).Text);
        Assert.Equal("(stay with me)", Sample(backingVocals, 0.65).Text);
        Assert.Equal("(stay with me)", Sample(backingVocals, 1.20).Text);
        Assert.Equal("now", Sample(backingVocals, 1.25).Text);
        Assert.Equal("[hold on]", Sample(backingVocals, 1.60).Text);
        Assert.Equal("[hold on]", Sample(backingVocals, 1.85).Text);
        Assert.Equal("please", Sample(backingVocals, 2.20).Text);

        var duet = new LyricsParser().ParseLrc(document.Track,
            "[00:00.00]<00:00.00>Sender: <00:00.10>Are <00:00.40>you <00:00.75>here?\n" +
            "[00:01.20]<00:01.20>Receiver: <00:01.28>Yes <00:01.55>I <00:01.85>am\n" +
            "[00:02.20]<00:02.20>I <00:02.55>stayed\n" +
            "[00:02.94][Sender]\n[00:03.10]<00:03.10>Good",
            LyricsSourceKind.LocalSidecar, "Test", isFromCache: false);
        Assert.Equal("Yes", Sample(duet, 1.50).Text);
        Assert.True(Sample(duet, 1.50).PulseOpacity > 0.10f);
        Assert.InRange(Sample(duet, 2.35).PulseOpacity, 0.01f, 0.085f);
        Assert.Equal(0f, Sample(duet, 2.64).PulseOpacity);
        Assert.Equal("Good", Sample(duet, 3.32).Text);
        Assert.True(Sample(duet, 3.32).PulseOpacity > 0.10f);

        var inferred = new LyricsParser().ParseLrc(document.Track,
            "[00:00.00]Are you here?\n[00:01.25]Yes I am\n[00:02.50]Still here",
            LyricsSourceKind.LocalSidecar, "Test", isFromCache: false);
        Assert.True(Sample(inferred, 1.51).PulseOpacity > 0.10f);
        Assert.InRange(Sample(inferred, 2.70).PulseOpacity, 0.01f, 0.085f);
        Assert.Equal(0f, Sample(inferred, 2.93).PulseOpacity);

        LyricFlowStyleRenderer.WordFrame Sample(LyricsDocument lyrics, double seconds) => SampleOrNone(lyrics, seconds)!.Value;

        LyricFlowStyleRenderer.WordFrame? SampleOrNone(LyricsDocument lyrics, double seconds) =>
            renderer.SampleFrame(FrameRenderPacket.CreateDefault(640, 360) with
            {
                ReducedMotion = false,
                SceneSnapshot = LyricSceneSnapshot.Empty with { Document = lyrics, EffectivePosition = TimeSpan.FromSeconds(seconds) },
            });

        byte[] Draw(double songSeconds, double renderSeconds, StageRenderSurfaceMode mode, bool reduced, LyricsDocument? lyrics = null)
        {
            var compact = mode == StageRenderSurfaceMode.GalleryCard;
            var width = compact ? 240 : 640;
            var height = compact ? 140 : 360;
            var packet = FrameRenderPacket.CreateDefault(width, height, renderTimeSeconds: renderSeconds) with
            {
                ReducedMotion = reduced,
                SurfaceMode = mode,
                Palette = AlbumAccentPalette.Default with { AccentColor1 = new RgbColor(255, 0, 0) },
                SceneSnapshot = LyricSceneSnapshot.Empty with
                {
                    Document = lyrics ?? document,
                    EffectivePosition = TimeSpan.FromSeconds(songSeconds),
                    PlaybackState = MediaPlaybackState.Paused,
                },
            };

            using var surface = SKSurface.Create(new SKImageInfo(width, height));
            surface.Canvas.Clear(SKColors.Transparent);
            var context = new StyleRenderContext(surface.Canvas, null, fonts, shaders, pool, legibility, packet, false, false,
                AllowCpuShaders: true);
            renderer.Render(in context, default);
            using var image = surface.Snapshot();
            using var bitmap = SKBitmap.FromImage(image);
            Assert.Contains(bitmap.Pixels, pixel => pixel.Alpha > 200);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            return encoded.ToArray();
        }
    }

    private static double HighlightCenter(byte[] frame)
    {
        using var bitmap = SKBitmap.Decode(frame);
        var pixels = bitmap.Pixels;
        return pixels.Select((color, index) => (color, index))
            .Where(pixel => pixel.color.Alpha > 200 && pixel.color.Red - pixel.color.Green > 30)
            .Average(pixel => pixel.index % bitmap.Width);
    }
}
