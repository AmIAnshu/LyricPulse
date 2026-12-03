using System.Collections.Immutable;
using System.Text;
using LyricPulse.Core.Lyrics;
using LyricPulse.Core.Models;
using LyricPulse.Core.Runtime;
using LyricPulse.Rendering.Color;
using LyricPulse.Rendering.Fonts;
using LyricPulse.Rendering.Host;
using LyricPulse.Rendering.Shaders;
using SkiaSharp;

namespace LyricPulse.Rendering.Styles;

public sealed class LyricFlowStyleRenderer : IKineticStyleRenderer
{
    private static readonly TimeSpan WordLinger = TimeSpan.FromMilliseconds(240);
    internal readonly record struct WordFrame(string Text, float Zoom, float Tilt, float Lens,
        float PulsePhase, float PulseOpacity, WordVisualMatch? Visual);

    private readonly Dictionary<LyricLine, ImmutableArray<LyricWord>> _words = [];
    private readonly SKPaint _pulsePaint = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    private readonly SKPaint _phraseFill = new() { IsAntialias = true };
    private readonly SKPaint _phraseBorder = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1f };

    private readonly ReactiveVisualIconRenderer? _icons;

    public LyricFlowStyleRenderer(bool withVisuals = false)
    {
        _icons = withVisuals ? new ReactiveVisualIconRenderer() : null;
    }

    public OverlayStyleId StyleId => _icons is null ? OverlayStyleId.LyricFlow : OverlayStyleId.LyricFlowVisual;

    public void ResetState() => _words.Clear();

    public void Dispose()
    {
        ResetState();
        _pulsePaint.Dispose();
        _phraseFill.Dispose();
        _phraseBorder.Dispose();
        _icons?.Dispose();
    }

    public bool Advance(in FrameRenderPacket packet, in LifecycleFrameState lifecycle) =>
        !packet.ReducedMotion && packet.SceneSnapshot.PlaybackState == MediaPlaybackState.Playing;

    public void Render(in StyleRenderContext context, in LifecycleFrameState lifecycle)
    {
        var packet = context.Packet;
        var width = packet.ViewportWidthDip;
        var height = packet.ViewportHeightDip;
        if (width <= 0f || height <= 0f || SampleFrame(packet) is not { } frame)
        {
            return;
        }

        var compact = packet.IsCompactCard || packet.SurfaceMode == StageRenderSurfaceMode.DesktopOverlay;
        var (anchorX, anchorY) = StyleLayoutHelper.ComputeAnchorPoint(packet, 0.50f, 0.50f);
        var x = Math.Clamp(anchorX, width * 0.22f, width * 0.78f);
        var y = Math.Clamp(anchorY, height * 0.23f, height * 0.77f);
        var roomX = 2f * Math.Min(x, width - x);
        var roomY = 2f * Math.Min(y, height - y);
        if (frame.PulseOpacity > 0.002f)
        {
            var radiusX = roomX * (0.18f + 0.19f * frame.PulsePhase);
            var radiusY = roomY * (0.095f + 0.15f * frame.PulsePhase);
            _pulsePaint.Color = packet.Palette.AccentColor3.ToSkColorWithAlpha(frame.PulseOpacity * 0.30f);
            _pulsePaint.StrokeWidth = compact ? 4f : 7f;
            context.Canvas.DrawOval(x, y, radiusX, radiusY, _pulsePaint);
            _pulsePaint.Color = packet.Palette.AccentColor2.ToSkColorWithAlpha(frame.PulseOpacity);
            _pulsePaint.StrokeWidth = compact ? 1f : 1.8f;
            context.Canvas.DrawOval(x, y, radiusX, radiusY, _pulsePaint);
        }

        if (frame.Text is ['(', ..] && frame.Text.Contains(')') ||
            frame.Text is ['[', ..] && frame.Text.Contains(']'))
        {
            DrawBracketedPhrase(context, frame, x, y, roomX, roomY, compact);
            return;
        }

        var size = Math.Clamp(Math.Min(width * 0.17f, height * 0.31f) *
            Math.Clamp(packet.EffectiveHeroFontSizeDip / 44f, 0.78f, 1.25f), 12f, compact ? 55f : 150f);
        var font = context.Fonts.GetOrCreateFont(packet.ActiveFontId, size, enforceMinOverlayFloor: false);
        var textWidth = Math.Max(1f, TextShaperService.MeasureWidth(frame.Text, font, context.Fonts));
        var textHeight = font.Metrics.Descent - font.Metrics.Ascent;
        // Keep enough room for the peak zoom so long words can still grow into place.
        var peak = packet.ReducedMotion ? 1f : 1.18f;
        var fit = Math.Min(1f, Math.Min(roomX * 0.83f / textWidth,
            roomY * 0.70f / (textHeight + textWidth * 0.12f)) / peak) * frame.Zoom;
        DrawWord(context, frame, font, new SKPoint(x, y), fit, textWidth, textHeight);
        if (_icons is not null && frame.Visual is { } visual)
        {
            var iconSize = Math.Clamp(size * fit * 0.44f, 10f, compact ? 24f : 53f);
            var iconY = Math.Min(y + textHeight * fit * 0.53f + iconSize * 0.68f, height - iconSize * 0.65f);
            _icons.DrawVisual(in context, visual, x, iconY, iconSize, 0.96f, isActive: true);
        }
    }

    private void DrawBracketedPhrase(in StyleRenderContext context, WordFrame frame, float x, float y,
        float roomX, float roomY, bool compact)
    {
        var size = Math.Clamp(Math.Min(context.Packet.ViewportWidthDip * 0.054f, context.Packet.ViewportHeightDip * 0.115f) *
            Math.Clamp(context.Packet.EffectiveHeroFontSizeDip / 44f, 0.8f, 1.25f), 12f, compact ? 25f : 49f);
        var font = context.Fonts.GetOrCreateFont(LyricFontId.SystemUi, size, enforceMinOverlayFloor: false);
        var padX = size * 0.74f;
        var padY = size * 0.38f;
        var maxTextWidth = Math.Max(size, roomX * 0.80f - 2f * padX);
        var textLines = new List<string>();
        var current = string.Empty;
        var widest = 0f;
        foreach (var word in frame.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = current.Length == 0 ? word : current + " " + word;
            if (current.Length != 0 && TextShaperService.MeasureWidth(candidate, font, context.Fonts) > maxTextWidth)
            {
                textLines.Add(current);
                widest = Math.Max(widest, TextShaperService.MeasureWidth(current, font, context.Fonts));
                current = word;
            }
            else
            {
                current = candidate;
            }
        }

        textLines.Add(current);
        widest = Math.Max(widest, TextShaperService.MeasureWidth(current, font, context.Fonts));
        if (textLines.Count == 2)
        {
            // Avoid a single short word dangling on the second row when a more even break fits.
            var split = textLines[0].LastIndexOf(' ');
            while (split > 0)
            {
                var upper = textLines[0][..split];
                var lower = textLines[0][(split + 1)..] + " " + textLines[1];
                var balancedWidth = Math.Max(TextShaperService.MeasureWidth(upper, font, context.Fonts),
                    TextShaperService.MeasureWidth(lower, font, context.Fonts));
                if (balancedWidth >= widest)
                {
                    break;
                }

                textLines[0] = upper;
                textLines[1] = lower;
                widest = balancedWidth;
                split = upper.LastIndexOf(' ');
            }
        }

        var lineHeight = size * 1.30f;
        var iconSize = _icons is not null && frame.Visual is not null ? size * 0.82f : 0f;
        var panelWidth = widest + 2f * padX;
        var panelHeight = lineHeight * textLines.Count + 2f * padY + (iconSize > 0f ? iconSize + padY : 0f);
        var settle = Math.Clamp((frame.Zoom - 0.84f) / 0.16f, 0f, 1f);
        var scale = Math.Min(1f, Math.Min(roomX * 0.86f / panelWidth, roomY * 0.78f / panelHeight)) * (0.96f + settle * 0.04f);
        var opacity = 0.82f + settle * 0.18f;
        var rect = new SKRect(-panelWidth / 2f, -panelHeight / 2f, panelWidth / 2f, panelHeight / 2f);
        var radius = Math.Min(size * 0.59f, panelHeight / 2f);
        var palette = context.Packet.Palette;
        var canvas = context.Canvas;
        var save = canvas.Save();
        try
        {
            canvas.Translate(x, y);
            canvas.Scale(scale);
            var top = StyleLayoutHelper.BlendSrgb(new RgbColor(20, 22, 34), palette.AccentColor1, 0.14f);
            using var fill = SKShader.CreateLinearGradient(new SKPoint(rect.Left, rect.Top), new SKPoint(rect.Right, rect.Bottom),
                [top.ToSkColorWithAlpha(opacity * 0.94f), new SKColor(13, 16, 25).WithAlpha((byte)(239f * opacity))],
                null, SKShaderTileMode.Clamp);
            _phraseFill.Shader = fill;
            canvas.DrawRoundRect(rect, radius, radius, _phraseFill);
            _phraseFill.Shader = null;
            _phraseBorder.Color = palette.AccentColor2.ToSkColorWithAlpha(opacity * 0.48f);
            canvas.DrawRoundRect(rect, radius, radius, _phraseBorder);

            var baseline = rect.Top + padY + (lineHeight - font.Metrics.Ascent - font.Metrics.Descent) * 0.5f;
            var textColor = StyleLayoutHelper.BlendSrgb(new RgbColor(240, 242, 255), palette.AccentColor1, 0.18f);
            foreach (var line in textLines)
            {
                context.Legibility.DrawLegibleText(canvas, line, 0f, baseline, SKTextAlign.Center, font,
                    LyricFontId.SystemUi, textColor, opacity, fonts: context.Fonts, includeStrokeHalo: false,
                    includeAmbientShadow: false);
                baseline += lineHeight;
            }

            if (_icons is not null && frame.Visual is { } visual)
            {
                _icons.DrawVisual(in context, visual, 0f, rect.Bottom - padY - iconSize * 0.5f, iconSize, opacity, isActive: true);
            }
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }

    internal WordFrame? SampleFrame(FrameRenderPacket packet)
    {
        var slice = StyleLayoutHelper.ResolveSlice(packet);
        if (slice is { IsInInstrumentalGap: true } || slice.CurrentLine is not { IsInstrumentalBreak: false } line)
        {
            return null;
        }

        var position = packet.PlaybackSnapshot?.EffectivePosition ?? packet.SceneSnapshot.EffectivePosition;
        var document = packet.SceneSnapshot.Document ?? packet.PlaybackSnapshot?.Document;
        var messages = document is null ? [] : MessageThread.ForDocument(document);
        var lineIndex = slice.ActiveLineIndex;
        var haveMessage = (uint)lineIndex < (uint)messages.Length;
        var message = haveMessage ? messages[lineIndex] : default;
        var words = GetWords(line, haveMessage ? message.Text : line.RawText);
        // For timed lyrics, use the same active token as Fisheye.
        var index = line.Words.IsDefaultOrEmpty
            ? FindWord(words, position)
            : Math.Max(0, slice.ActiveWordIndex);
        // A new token takes over at its original start time, even during this visual hold.
        if ((uint)index >= (uint)words.Length || string.IsNullOrWhiteSpace(words[index].Text) ||
            position > words[index].EndTime + WordLinger)
        {
            return null;
        }

        var word = words[index];
        // Bracketed phrases share one display cue while keeping the provider's token indexes.
        while (index > 0 && ReferenceEquals(words[index - 1], word))
        {
            index--;
        }

        var nextIndex = index + 1;
        while (nextIndex < words.Length && ReferenceEquals(words[nextIndex], word))
        {
            nextIndex++;
        }

        if (packet.ReducedMotion)
        {
            return new WordFrame(word.Text, 1f, 0f, 0f, 0f, 0f, word.Visual);
        }

        var duration = (float)(word.EndTime - word.StartTime).TotalSeconds;
        var dwell = nextIndex < words.Length ? (float)(words[nextIndex].StartTime - word.StartTime).TotalSeconds : duration;
        var age = (float)(position - word.StartTime).TotalSeconds;
        var entryDuration = Math.Clamp(dwell * 0.38f, 0.022f, 0.11f);
        var entry = Math.Clamp(age / entryDuration, 0f, 1f);
        var remaining = 1f - entry;
        var snap = 1f - remaining * remaining * remaining;
        var bounce = entry * remaining * remaining * 0.55f;
        var hold = Math.Clamp((Math.Min(duration, dwell) - 0.30f) / 0.55f, 0f, 1f);
        var heldProgress = Math.Clamp((age - entryDuration) / Math.Max(0.01f, duration - entryDuration), 0f, 1f);
        var sustain = MathF.Sin(heldProgress * MathF.PI) * hold;
        var zoom = 0.84f + snap * 0.16f + bounce + sustain * 0.15f;
        var lens = 0.11f + remaining * 0.19f + sustain * 0.025f;
        var firstVisibleWord = words.First(item => !string.IsNullOrWhiteSpace(item.Text));
        var lineAge = (float)(position - firstVisibleWord.StartTime).TotalSeconds;
        var roll = slice.PreviousLine is null ? 0f : 1f - Math.Clamp(lineAge / 0.24f, 0f, 1f);
        var tilt = (line.Index % 2 == 0 ? 8f : -8f) * roll * roll;
        var cue = lineAge < 0.72f && (message.SpeakerChanged || message.StartsReply) ? 0.20f : 0f;
        var cueAge = lineAge;
        if (cue == 0f)
        {
            for (var i = index; i >= 0; i--)
            {
                cueAge = (float)(position - words[i].StartTime).TotalSeconds;
                if (cueAge >= 0.46f)
                {
                    break;
                }

                var previousEnd = i > 0 ? words[i - 1].EndTime :
                    slice.PreviousLine is { IsInstrumentalBreak: false } previous ? previous.EndTime : (TimeSpan?)null;
                if ((words[i].StartTime - previousEnd)?.TotalSeconds is >= 0.28 and <= 2.8)
                {
                    cue = 0.11f;
                    break;
                }
            }
        }

        var pulseDuration = cue > 0.11f ? 0.72f : 0.46f;
        if (cue == 0f && lineAge < 0.40f)
        {
            cue = 0.085f;
            cueAge = lineAge;
            pulseDuration = 0.40f;
        }

        var phase = Math.Clamp(cueAge / pulseDuration, 0f, 1f);
        var pulse = cue * Math.Clamp(phase * 12f, 0f, 1f) * (1f - phase);
        return new WordFrame(word.Text, zoom, tilt, lens + pulse * 0.30f, phase, pulse, word.Visual);
    }

    private static int FindWord(ImmutableArray<LyricWord> words, TimeSpan position)
    {
        var low = 0;
        var high = words.Length;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (words[middle].StartTime <= position)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low - 1;
    }

    private ImmutableArray<LyricWord> GetWords(LyricLine line, string? visibleText)
    {
        if (_words.TryGetValue(line, out var words))
        {
            return words;
        }

        if (_words.Count >= 8)
        {
            _words.Clear();
        }

        if (string.IsNullOrWhiteSpace(visibleText))
        {
            words = [];
        }
        else if (line.Words.IsDefaultOrEmpty)
        {
            words = WordTimingInterpolator.SynthesizeWords(visibleText, line.StartTime, line.EndTime, line.EndTime, out _);
        }
        else
        {
            var raw = line.RawText.Trim();
            var prefix = raw[..Math.Max(0, raw.Length - visibleText.Length)].Count(c => !char.IsWhiteSpace(c));
            if (prefix == 0)
            {
                words = line.Words;
            }
            else
            {
                // Remove display-only speaker/section cues without moving the remaining
                // words onto newly interpolated timestamps or changing their indexes.
                var visible = ImmutableArray.CreateBuilder<LyricWord>(line.Words.Length);
                foreach (var word in line.Words)
                {
                    var start = 0;
                    while (start < word.Text.Length && prefix > 0)
                    {
                        if (!char.IsWhiteSpace(word.Text[start++]))
                        {
                            prefix--;
                        }
                    }

                    visible.Add(start == 0 ? word : word with { Text = word.Text[start..].TrimStart() });
                }

                words = visible.MoveToImmutable();
            }
        }

        words = GroupBracketedPhrases(words);
        _words.Add(line, words);
        return words;
    }

    private static ImmutableArray<LyricWord> GroupBracketedPhrases(ImmutableArray<LyricWord> words)
    {
        var brackets = new Stack<char>();
        ImmutableArray<LyricWord>.Builder? grouped = null;
        var first = -1;
        for (var i = 0; i < words.Length; i++)
        {
            foreach (var character in words[i].Text)
            {
                if (character is '(' or '[')
                {
                    if (brackets.Count == 0)
                    {
                        first = i;
                    }

                    brackets.Push(character == '(' ? ')' : ']');
                }
                else if (character is ')' or ']' && brackets.Count > 0)
                {
                    if (brackets.Pop() != character)
                    {
                        brackets.Clear();
                        first = -1;
                    }
                    else if (brackets.Count == 0 && first < i)
                    {
                        grouped ??= words.ToBuilder();
                        var text = new StringBuilder(words[first].Text);
                        for (var j = first + 1; j <= i; j++)
                        {
                            if (words[j - 1].IsSpaceSeparated)
                            {
                                text.Append(' ');
                            }

                            text.Append(words[j].Text);
                        }

                        var phrase = words[first] with { Text = text.ToString(), EndTime = words[i].EndTime };
                        for (var j = first; j <= i; j++)
                        {
                            grouped[j] = phrase;
                        }
                    }
                }
            }
        }

        return grouped?.MoveToImmutable() ?? words;
    }

    private static void DrawWord(in StyleRenderContext context, WordFrame frame, SKFont font, SKPoint center, float fit,
        float wordWidth, float wordHeight)
    {
        var canvas = context.Canvas;
        var saved = canvas.Save();
        try
        {
            canvas.Translate(center.X, center.Y);
            canvas.RotateDegrees(frame.Tilt);
            canvas.Scale(fit);
            var useLens = frame.Lens > 0f && context.Shaders.IsBulgeReady && (context.ShadersEnabled || context.AllowCpuShaders);
            if (!useLens)
            {
                canvas.Scale(1f + frame.Lens * 0.30f, 1f + frame.Lens * 0.16f);
                DrawGlyph(canvas, context, frame, font);
                return;
            }

            var layerW = wordWidth * 1.75f + font.Size * 0.36f;
            var layerH = wordHeight * 1.88f;
            var dpi = Math.Clamp(context.Packet.RenderScaling * fit, 0.5f, 2.5f);
            dpi = Math.Min(dpi, OffscreenSurfacePool.MaxSurfaceDimensionPx / Math.Max(layerW, layerH));
            var physW = (int)MathF.Ceiling(layerW * dpi);
            var physH = (int)MathF.Ceiling(layerH * dpi);
            var layer = context.SurfacePool.RentSurface(OffscreenSurfaceSlot.Bulge, context.GrContext, physW, physH);
            layer.Canvas.Clear(SKColors.Transparent);
            var offSave = layer.Canvas.Save();
            layer.Canvas.Translate(physW * 0.5f, physH * 0.5f);
            layer.Canvas.Scale(dpi);
            DrawGlyph(layer.Canvas, context, frame, font);
            layer.Canvas.RestoreToCount(offSave);

            var halfW = physW / (2f * dpi);
            var halfH = physH / (2f * dpi);
            context.Shaders.ApplyEllipticalBulge(canvas, layer, new SKRect(-halfW, -halfH, halfW, halfH), physW, physH,
                dpi, frame.Lens, isGpuBackend: context.IsGpuBackend, allowCpuForTesting: context.AllowCpuShaders);
        }
        finally
        {
            canvas.RestoreToCount(saved);
        }
    }

    private static void DrawGlyph(SKCanvas canvas, in StyleRenderContext context, WordFrame frame, SKFont font)
    {
        var color = StyleLayoutHelper.BlendSrgb(new RgbColor(250, 248, 255), context.Packet.Palette.AccentColor1, 0.23f);
        var baseline = -(font.Metrics.Ascent + font.Metrics.Descent) * 0.5f;
        context.Legibility.DrawLegibleText(canvas, frame.Text, 0f, baseline, SKTextAlign.Center, font,
            context.Packet.ActiveFontId, color, fonts: context.Fonts);
    }
}
