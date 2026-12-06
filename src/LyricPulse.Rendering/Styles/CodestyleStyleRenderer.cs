using System.Globalization;
using System.Text;
using LyricPulse.Core.Models;
using LyricPulse.Rendering.Color;
using LyricPulse.Rendering.Fonts;
using LyricPulse.Rendering.Host;
using LyricPulse.Rendering.Legibility;
using LyricPulse.Rendering.Motion;
using SkiaSharp;

namespace LyricPulse.Rendering.Styles;

/// <summary>
/// Style #3 — Codestyle: live-typed monospace lyrics (<c>Cascadia Mono</c> -&gt; <c>Consolas</c>)
/// with tabular gutter line numbers (<c>01</c>, <c>02</c>), syntax token coloring, grapheme-safe
/// character typing reveal under a blinking <c>#EF4444</c> cursor (530ms cadence), stable 3-row
/// height (zero mid-line vertical snap), cached blur/round-rect resources, and zero post-process shaders.
/// </summary>
public sealed class CodestyleStyleRenderer : IKineticStyleRenderer
{
    public const double CursorBlinkPeriodSeconds = 1.06; // 530ms on / 530ms off
    public const double TypingRevealFraction = 0.78;     // Rest complete for final 22% of beat

    public static readonly SKColor CursorRed = new(0xEF, 0x44, 0x44, 0xFF); // #EF4444
    private static readonly SKPoint[] CardCornerRadii = [new(14f, 14f), new(14f, 14f), new(14f, 14f), new(14f, 14f)];

    private readonly AestheticsOverlayRenderer _aesthetics = new();
    private readonly SKPaint _cardBgPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _cardBorderPaint = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.0f };
    private readonly SKPaint _cursorPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _cursorGlowPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _underlinePaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKRoundRect _clipRoundRect = new();
    private readonly SKImageFilter _cursorBlur = SKImageFilter.CreateBlur(6.0f, 6.0f);
    private readonly StringBuilder _lineScratch = new(128);

    private SpringState _lineScrollOffsetY = SpringState.AtRest(0f);
    private float _lineFadeIn = 1.0f;
    private double _blinkClockSec;
    private int _lastLineIndex = -1;
    private bool _disposed;

    public OverlayStyleId StyleId => OverlayStyleId.Codestyle;

    public void ResetState()
    {
        _lineScrollOffsetY = SpringState.AtRest(0f);
        _lineFadeIn = 1.0f;
        _blinkClockSec = 0.0;
        _lastLineIndex = -1;
        _aesthetics.ResetDot();
    }

    public bool Advance(in FrameRenderPacket packet, in LifecycleFrameState lifecycle)
    {
        var slice = StyleLayoutHelper.ResolveSlice(packet);
        if (slice.CurrentLine is null)
        {
            return false;
        }

        var dt = LayoutMath.Clamp(packet.DeltaSeconds, 0f, SpringState.MaxDeltaSeconds);
        var fontSize = ResolveMonoFontSize(packet);
        var linePitch = fontSize * 1.38f;

        if (slice.ActiveLineIndex != _lastLineIndex)
        {
            var wasInitialized = _lastLineIndex >= 0;
            _lastLineIndex = slice.ActiveLineIndex;

            if (packet.ReducedMotion)
            {
                _lineScrollOffsetY = SpringState.AtRest(0f);
                _lineFadeIn = 0f;
            }
            else
            {
                if (wasInitialized)
                {
                    _lineScrollOffsetY = new SpringState(Value: linePitch, Velocity: 0f, Target: 0f);
                }

                _lineFadeIn = 1f;
            }
        }

        if (!packet.ReducedMotion)
        {
            _blinkClockSec = (_blinkClockSec + dt) % CursorBlinkPeriodSeconds;
            _lineScrollOffsetY = _lineScrollOffsetY.Step(SpringTokens.LineShift, dt);
        }
        else
        {
            _lineScrollOffsetY = SpringState.AtRest(0f);
            _lineFadeIn = Math.Min(1f, _lineFadeIn + (dt / 0.14f));
        }

        var isPlaying = packet.PlaybackSnapshot?.IsPlaying ?? (packet.SceneSnapshot.PlaybackState == MediaPlaybackState.Playing);
        var (anchorX, anchorY) = StyleLayoutHelper.ComputeAnchorPoint(packet, 0.50f, 0.52f);
        var words = slice.CurrentLine.Words;
        var activeIdx = words.IsEmpty ? 0 : LayoutMath.Clamp(slice.ActiveWordIndex, 0, words.Length - 1);
        var wordFrac = words.IsEmpty || words.Length <= 1 ? 0.5f : (activeIdx / (float)(words.Length - 1));
        var approxDotX = anchorX + ((wordFrac - 0.5f) * Math.Min(packet.ViewportWidthDip * 0.45f, 420f));
        var approxDotY = anchorY;
        var dotActive = packet.ShowFollowingDot && _aesthetics.AdvanceDot((slice.ActiveLineIndex, activeIdx), approxDotX, approxDotY, dt, packet.ReducedMotion);

        return !_lineScrollOffsetY.IsAtRest ||
               dotActive ||
               _lineFadeIn < 0.999f ||
               (isPlaying && !packet.ReducedMotion);
    }

    public void Render(in StyleRenderContext context, in LifecycleFrameState lifecycle)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var packet = context.Packet;
        var slice = StyleLayoutHelper.ResolveSlice(packet);
        if (slice.CurrentLine is null)
        {
            return;
        }

        var fontSize = ResolveMonoFontSize(packet);
        var monoFont = context.Fonts.GetOrCreateFont(LyricFontId.SystemMono, fontSize, enforceMinOverlayFloor: !packet.IsCompactCard);
        var linePitch = fontSize * 1.38f;
        var maxBlockWidth = Math.Min(packet.ViewportWidthDip * (packet.IsCompactCard ? 0.90f : 0.78f), packet.SurfaceMode == StageRenderSurfaceMode.StageCanvas ? 1320f : 920f);

        var gutterStr = FormatLineNumber(slice.ActiveLineIndex + 1);
        const string prefixStr = "> ";
        var activeFullLine = BuildFullLineText(slice.CurrentLine);
        var prevText = slice.PreviousLine is not null ? $"// {slice.PreviousLine.RawText}" : string.Empty;
        var showNext = slice.NextLine is not null &&
                       (slice.LineProgress >= 0.68 || (slice.TimeUntilNextLine?.TotalMilliseconds ?? 9999) <= 500);
        var nextText = showNext && slice.NextLine is not null ? $"   {slice.NextLine.RawText}" : string.Empty;

        // Measure all visible lines so long previous comments are never sliced off mid-word
        var activeMeasure = TextShaperService.MeasureWidth(gutterStr + "  " + prefixStr + activeFullLine, monoFont, context.Fonts);
        var prevMeasure = string.IsNullOrEmpty(prevText) ? 0f : TextShaperService.MeasureWidth(prevText, monoFont, context.Fonts);
        var nextMeasure = string.IsNullOrEmpty(nextText) ? 0f : TextShaperService.MeasureWidth(nextText, monoFont, context.Fonts);
        var maxContentMeasure = Math.Max(activeMeasure, Math.Max(prevMeasure, nextMeasure));

        var fitScale = TextShaperService.ComputeAutoFitScale(maxContentMeasure + 48f, maxBlockWidth, 0.96f);
        var scaledFontSize = fontSize * fitScale;
        var scaledLinePitch = linePitch * fitScale;
        var minBlockW = packet.IsCompactCard ? 160f : 300f;
        var blockWidth = LayoutMath.Clamp((maxContentMeasure * fitScale) + 56f, minBlockW, maxBlockWidth);

        // Fixed 3-row vertical budget keeps active line anchored stably when ghost next line fades in
        var padX = packet.IsCompactCard ? 12f : 20f;
        var padY = packet.IsCompactCard ? 10f : 16f;
        var blockHeight = (3f * scaledLinePitch) + (padY * 2f);

        var (anchorX, anchorY) = StyleLayoutHelper.ComputeAnchorPoint(packet, stageAnchorX: 0.50f, stageAnchorY: 0.52f);
        var margin = packet.IsCompactCard ? 8f : 16f;
        var left = LayoutMath.Clamp(anchorX - (blockWidth * 0.5f), margin, Math.Max(margin, packet.ViewportWidthDip - blockWidth - margin));
        var top = LayoutMath.Clamp(anchorY - (blockHeight * 0.5f), margin, Math.Max(margin, packet.ViewportHeightDip - blockHeight - margin));
        var cardRect = new SKRect(left, top, left + blockWidth, top + blockHeight);

        DrawCodeCardBackdrop(context.Canvas, cardRect, packet);

        var clipSave = context.Canvas.Save();
        try
        {
            _clipRoundRect.SetRectRadii(cardRect, CardCornerRadii);
            context.Canvas.ClipRoundRect(_clipRoundRect, antialias: true);

            var scrollY = packet.ReducedMotion ? 0f : _lineScrollOffsetY.Value * fitScale;
            var contentLeft = cardRect.Left + padX;
            var availableTextWidthDip = Math.Max(60f, blockWidth - (padX * 2f));
            var activeRowTopY = cardRect.Top + padY + scaledLinePitch + scrollY;
            var lineAlpha = packet.ReducedMotion ? (0.90f + (0.10f * Ease.Highlight(_lineFadeIn))) : 1.0f;

            // Row 0 (Past line): dim comment syntax "// <previous line>"
            if (!string.IsNullOrEmpty(prevText))
            {
                var fittedPrev = TrimToFitWidth(prevText, monoFont, fitScale, availableTextWidthDip, context.Fonts);
                var prevBaseline = cardRect.Top + padY + (scaledFontSize * 0.88f) + scrollY;
                DrawScaledMonoText(
                    context,
                    monoFont,
                    fittedPrev,
                    contentLeft,
                    prevBaseline,
                    fitScale,
                    packet.Palette.AccentColor3,
                    opacity: 0.48f * lineAlpha);
            }

            // Row 1 (Active line): stably anchored middle row
            var activeBaseline = activeRowTopY + (scaledFontSize * 0.88f);
            DrawActiveTypedLine(
                context,
                monoFont,
                slice,
                contentLeft,
                activeBaseline,
                fitScale,
                lineAlpha,
                packet.ReducedMotion);

            // Row 2 (Upcoming line): faint autocomplete ghost hint (never shifts Row 1!)
            if (!string.IsNullOrEmpty(nextText))
            {
                var fittedNext = TrimToFitWidth(nextText, monoFont, fitScale, availableTextWidthDip, context.Fonts);
                var nextBaseline = activeRowTopY + scaledLinePitch + (scaledFontSize * 0.88f);
                DrawScaledMonoText(
                    context,
                    monoFont,
                    fittedNext,
                    contentLeft,
                    nextBaseline,
                    fitScale,
                    packet.Palette.AccentColor3,
                    opacity: 0.28f * lineAlpha);
            }
        }
        finally
        {
            context.Canvas.RestoreToCount(clipSave);
        }

        StyleLayoutHelper.DrawSecondarySubline(
            in context,
            slice.CurrentLine,
            cardRect.MidX,
            cardRect.Bottom + Math.Max(16f, scaledFontSize * 0.72f),
            scaledFontSize * 1.4f);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _aesthetics.Dispose();
        _clipRoundRect.Dispose();
        _cursorBlur.Dispose();
        _cardBgPaint.Dispose();
        _cardBorderPaint.Dispose();
        _cursorPaint.Dispose();
        _cursorGlowPaint.Dispose();
        _underlinePaint.Dispose();
    }

    private void DrawCodeCardBackdrop(SKCanvas canvas, SKRect rect, FrameRenderPacket packet)
    {
        if (packet.SurfaceMode != StageRenderSurfaceMode.DesktopOverlay && !packet.HighContrastScrim)
        {
            // Frameless floating terminal typography on Stage Canvas / Gallery Card (subtle ambient wash)
            _cardBgPaint.Color = new SKColor(0x0B, 0x0C, 0x16, 64);
            canvas.DrawRoundRect(rect, 14f, 14f, _cardBgPaint);
            return;
        }

        if (packet.HighContrastScrim)
        {
            _cardBgPaint.Color = LegibilityStyleSpec.HighContrastScrimColor;
        }
        else
        {
            var alpha = packet.ScrimIntensity switch
            {
                ScrimIntensity.Off => 0.0f,
                ScrimIntensity.Subtle => 0.42f,
                ScrimIntensity.Balanced => 0.64f,
                ScrimIntensity.Strong => 0.78f,
                _ => 0.64f
            };

            if (alpha <= 0.001f)
            {
                return;
            }

            _cardBgPaint.Color = new SKColor(0x0B, 0x0C, 0x16, (byte)LayoutMath.Clamp(MathF.Round(alpha * 255f), 0f, 255f));
        }

        canvas.DrawRoundRect(rect, 14f, 14f, _cardBgPaint);

        _cardBorderPaint.Color = new SKColor(0xFF, 0xFF, 0xFF, packet.HighContrastScrim ? (byte)0x26 : (byte)28);
        canvas.DrawRoundRect(rect, 14f, 14f, _cardBorderPaint);
    }

    private void DrawActiveTypedLine(
        in StyleRenderContext context,
        SKFont monoFont,
        Core.Runtime.ActiveLyricSlice slice,
        float startX,
        float baselineY,
        float scale,
        float lineAlpha,
        bool reducedMotion)
    {
        var packet = context.Packet;
        var currentX = startX;

        var gutter = FormatLineNumber(slice.ActiveLineIndex + 1) + "  ";
        DrawScaledMonoText(context, monoFont, gutter, currentX, baselineY, scale, packet.Palette.AccentColor3, 0.48f * lineAlpha);
        currentX += TextShaperService.MeasureWidth(gutter, monoFont, context.Fonts) * scale;

        const string prefix = "> ";
        DrawScaledMonoText(context, monoFont, prefix, currentX, baselineY, scale, packet.Palette.AccentColor2, 0.80f * lineAlpha);
        currentX += TextShaperService.MeasureWidth(prefix, monoFont, context.Fonts) * scale;

        var words = slice.CurrentLine!.Words;
        if (words.IsEmpty)
        {
            DrawScaledMonoText(context, monoFont, slice.CurrentLine.RawText, currentX, baselineY, scale, packet.Palette.AccentColor1, lineAlpha);
            currentX += TextShaperService.MeasureWidth(slice.CurrentLine.RawText, monoFont, context.Fonts) * scale;
            DrawCursor(context.Canvas, currentX + 3f, baselineY, monoFont.Size * scale, isTypingActively: false, reducedMotion, lineAlpha);
            return;
        }

        var activeIdx = slice.ActiveWordIndex >= 0 && slice.ActiveWordIndex < words.Length
            ? slice.ActiveWordIndex
            : 0;

        var spaceWidth = TextShaperService.MeasureWidth(" ", monoFont, context.Fonts) * scale;
        var isTypingActively = false;

        for (var i = 0; i <= activeIdx; i++)
        {
            var word = words[i];
            if (i > 0 && words[i - 1].IsSpaceSeparated)
            {
                currentX += spaceWidth;
            }

            if (i < activeIdx)
            {
                var isKeyword = StyleLayoutHelper.IsConnectorWord(word.Text);
                var tokenColor = isKeyword ? packet.Palette.AccentColor2 : packet.Palette.AccentColor1;
                var tokenOpacity = (isKeyword ? 0.84f : 0.88f) * lineAlpha;
                DrawScaledMonoText(context, monoFont, word.Text, currentX, baselineY, scale, tokenColor, tokenOpacity);
                currentX += TextShaperService.MeasureWidth(word.Text, monoFont, context.Fonts) * scale;
            }
            else
            {
                string revealedText;
                if (reducedMotion)
                {
                    revealedText = word.Text;
                }
                else
                {
                    var normalizedTyping = LayoutMath.Clamp(slice.WordProgress / TypingRevealFraction, 0.0, 1.0);
                    isTypingActively = normalizedTyping < 0.999 &&
                                       (packet.PlaybackSnapshot?.IsPlaying ?? true);

                    var graphemeCount = StyleLayoutHelper.CountGraphemes(word.Text);
                    var revealedElements = LayoutMath.Clamp((int)Math.Ceiling(normalizedTyping * graphemeCount), 1, Math.Max(1, graphemeCount));
                    revealedText = revealedElements >= graphemeCount
                        ? word.Text
                        : StyleLayoutHelper.SliceByGraphemes(word.Text, revealedElements);
                }

                var wordWidth = TextShaperService.MeasureWidth(revealedText, monoFont, context.Fonts) * scale;
                var scaledH = monoFont.Size * scale;
                if (packet.ShowColorSweepLayer)
                {
                    var sweepRect = new SKRect(currentX, baselineY - (scaledH * 0.84f), currentX + Math.Max(wordWidth, 6f), baselineY + (scaledH * 0.14f));
                    _aesthetics.DrawWordColorSweep(context.Canvas, sweepRect, slice.WordProgress, packet, lineAlpha * 0.85f);
                }

                DrawScaledMonoText(context, monoFont, revealedText, currentX, baselineY, scale, packet.Palette.AccentColor1, lineAlpha);

                _underlinePaint.Color = packet.Palette.AccentColor2.ToSkColorWithAlpha(0.55f * lineAlpha);
                context.Canvas.DrawRect(currentX, baselineY + 4f, Math.Max(wordWidth, 2f), 2f, _underlinePaint);

                currentX += wordWidth;
            }
        }

        DrawCursor(context.Canvas, currentX + 3f, baselineY, monoFont.Size * scale, isTypingActively, reducedMotion, lineAlpha);
        _aesthetics.DrawFollowingDot(context.Canvas, packet, currentX + 5f, baselineY - (monoFont.Size * scale * 0.96f), LayoutMath.Clamp(monoFont.Size * scale * 0.11f, 2.5f, 5.5f), lineAlpha);
    }

    private void DrawCursor(
        SKCanvas canvas,
        float x,
        float baselineY,
        float scaledFontSize,
        bool isTypingActively,
        bool reducedMotion,
        float opacity)
    {
        var cursorVisible = reducedMotion || isTypingActively || _blinkClockSec < (CursorBlinkPeriodSeconds * 0.5);
        if (!cursorVisible)
        {
            return;
        }

        var caretW = Math.Max(2.5f, scaledFontSize * 0.12f);
        var caretH = scaledFontSize * 1.06f;
        var caretTop = baselineY - (scaledFontSize * 0.86f);
        var rect = new SKRect(x, caretTop, x + caretW, caretTop + caretH);

        _cursorGlowPaint.Color = CursorRed.WithAlpha((byte)LayoutMath.Clamp(MathF.Round(140f * opacity), 0f, 255f));
        _cursorGlowPaint.ImageFilter = _cursorBlur;
        try
        {
            canvas.DrawRoundRect(rect, 1.5f, 1.5f, _cursorGlowPaint);
        }
        finally
        {
            _cursorGlowPaint.ImageFilter = null;
        }

        _cursorPaint.Color = CursorRed.WithAlpha((byte)LayoutMath.Clamp(MathF.Round(255f * opacity), 0f, 255f));
        canvas.DrawRoundRect(rect, 1.5f, 1.5f, _cursorPaint);
    }

    private static void DrawScaledMonoText(
        in StyleRenderContext context,
        SKFont monoFont,
        string text,
        float x,
        float baselineY,
        float scale,
        RgbColor fillColor,
        float opacity)
    {
        if (string.IsNullOrEmpty(text) || opacity <= 0.004f)
        {
            return;
        }

        var save = context.Canvas.Save();
        try
        {
            context.Canvas.Translate(x, baselineY);
            context.Canvas.Scale(scale, scale);
            context.Legibility.DrawLegibleText(
                context.Canvas,
                text,
                0f,
                0f,
                SKTextAlign.Left,
                monoFont,
                LyricFontId.SystemMono,
                fillColor,
                opacity: opacity,
                fonts: context.Fonts);
        }
        finally
        {
            context.Canvas.RestoreToCount(save);
        }
    }

    private static string TrimToFitWidth(
        string text,
        SKFont font,
        float scale,
        float maxWidthDip,
        FontAssetRegistry fonts)
    {
        if (TextShaperService.MeasureWidth(text, font, fonts) * scale <= maxWidthDip)
        {
            return text;
        }

        var totalGraphemes = StyleLayoutHelper.CountGraphemes(text);
        if (totalGraphemes <= 4)
        {
            return text;
        }

        var lo = 1;
        var hi = totalGraphemes - 1;
        var best = 1;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            var candidate = StyleLayoutHelper.SliceByGraphemes(text, mid) + "\u2026";
            if (TextShaperService.MeasureWidth(candidate, font, fonts) * scale <= maxWidthDip)
            {
                best = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return StyleLayoutHelper.SliceByGraphemes(text, best).TrimEnd() + "\u2026";
    }

    internal string BuildFullLineText(LyricLine line)
    {
        if (line.Words.IsEmpty)
        {
            return line.RawText;
        }

        _lineScratch.Clear();
        for (var i = 0; i < line.Words.Length; i++)
        {
            if (i > 0 && line.Words[i - 1].IsSpaceSeparated)
            {
                _lineScratch.Append(' ');
            }

            _lineScratch.Append(line.Words[i].Text);
        }

        return _lineScratch.ToString();
    }

    private static float ResolveMonoFontSize(FrameRenderPacket packet) =>
        packet.IsCompactCard
            ? LayoutMath.Clamp(packet.EffectiveHeroFontSizeDip * 0.62f, 10f, 26f)
            : LayoutMath.Clamp(packet.EffectiveHeroFontSizeDip * 0.62f, 18f, 68f);

    private static string FormatLineNumber(int oneBasedIndex) =>
        Math.Max(1, oneBasedIndex).ToString("00", CultureInfo.InvariantCulture);
}
