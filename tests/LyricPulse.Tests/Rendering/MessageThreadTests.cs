using LyricPulse.Core.Lyrics;
using LyricPulse.Core.Models;
using LyricPulse.Rendering.Fonts;
using LyricPulse.Rendering.Host;
using LyricPulse.Rendering.Legibility;
using LyricPulse.Rendering.Shaders;
using LyricPulse.Rendering.Styles;
using SkiaSharp;
using Xunit;

namespace LyricPulse.Tests.Rendering;

public sealed class MessageThreadTests
{
    [Theory]
    [InlineData("[00:00]I saw the city,\n[00:03]and all the lights\n[00:06]I was looking for you\n[00:09]Did you see me?\n[00:10]Yes", "RRLRL")]
    [InlineData("[00:00]Can you hear me？\n[00:01]I can hear you\n[00:02]Still here", "RLL")]
    [InlineData("[00:00][Speaker: Alice] Hello?\n[00:02]Still there?\n[00:04][Verse 2: Bob]\n[00:06]I'm here\n[00:08][speaker: alice] Thanks", "RR-LR")]
    [InlineData("[00:00][Receiver] I got your letter\n[00:02][Chorus] It made me smile\n[00:04]Sender: I'm glad", "LLR")]
    [InlineData("[00:00]I waited\n[00:02][Instrumental]\n[00:03]And I waited", "R-L")]
    [InlineData("[00:00]I called you last night\n[00:03]I waited by the phone\n[00:06]I fell asleep", "RRL")]
    [InlineData("[00:00]I called you last night\n[00:03]Sorry, I fell asleep\n[00:06]And I missed your call", "RLL")]
    public void Messages_GroupsTurnsAndHonorsSpeakerCues(string lrc, string expected)
    {
        var messages = MessageThread.ForDocument(Parse(lrc));

        Assert.Equal(expected, new string(messages.ToArray()
            .Select(message => message.Text is null ? '-' : message.Outgoing ? 'R' : 'L').ToArray()));
        Assert.All(messages.ToArray(), message =>
        {
            if (message.Text is { } text)
            {
                Assert.DoesNotContain("[", text, StringComparison.Ordinal);
                Assert.DoesNotContain("Sender:", text, StringComparison.Ordinal);
            }
        });
    }

    [Theory]
    [InlineData(StageRenderSurfaceMode.StageCanvas, 640, 360)]
    [InlineData(StageRenderSurfaceMode.GalleryCard, 260, 150)]
    public void Messages_RendersReceiverTypingThenReplyWithSenderStillVisible(StageRenderSurfaceMode mode, int width, int height)
    {
        using var fonts = new FontAssetRegistry();
        using var shaders = new ShaderLibrary();
        using var pool = new OffscreenSurfacePool();
        using var legibility = new LegibilityPipeline();
        using var renderer = new MessagesStyleRenderer();
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        var doc = Parse("[00:00]Can you hear me?\n[00:03]I can hear you");

        Assert.Equal(0, DrawAt(2.0).IncomingPixels);
        var typing = DrawAt(2.6);
        Assert.True(typing.IncomingPixels > 100);
        Assert.True(typing.OutgoingPixels > 100);

        var reply = DrawAt(3.2);
        Assert.True(reply.IncomingPixels > typing.IncomingPixels);
        Assert.True(reply.OutgoingPixels > 100);

        (int IncomingPixels, int OutgoingPixels) DrawAt(double seconds)
        {
            var packet = FrameRenderPacket.CreateDefault(width, height) with
            {
                SurfaceMode = mode,
                ReducedMotion = true,
                SceneSnapshot = LyricSceneSnapshot.Empty with { Document = doc, EffectivePosition = TimeSpan.FromSeconds(seconds) },
            };
            surface.Canvas.Clear(SKColors.Transparent);
            renderer.Advance(in packet, default);
            var context = new StyleRenderContext(surface.Canvas, null, fonts, shaders, pool, legibility, packet, false, false);
            renderer.Render(in context, default);
            using var image = surface.Snapshot();
            using var bitmap = SKBitmap.FromImage(image);

            var incoming = 0;
            var outgoing = 0;
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var pixel = bitmap.GetPixel(x, y);
                    if (pixel.Alpha > 170 && x < width / 2 && pixel.Red is >= 42 and <= 52 && pixel.Blue is >= 65 and <= 75)
                    {
                        incoming++;
                    }
                    else if (pixel.Alpha > 170 && x >= width / 2 && pixel.Red < 30 && pixel.Blue > 180)
                    {
                        outgoing++;
                    }
                }
            }

            return (incoming, outgoing);
        }
    }

    private static LyricsDocument Parse(string lrc)
    {
        var track = new TitleNormalizer().CreateIdentity("Test Song", "Test Artist", "Album", TimeSpan.FromSeconds(30));
        return new LyricsParser().ParseLrc(track, lrc, LyricsSourceKind.LocalSidecar, "Test", isFromCache: false);
    }
}
