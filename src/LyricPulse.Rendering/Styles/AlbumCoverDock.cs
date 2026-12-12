using LyricPulse.Core.Models;
using LyricPulse.Rendering.Color;
using LyricPulse.Rendering.Host;
using LyricPulse.Rendering.Styles.LyricFlow;
using SkiaSharp;

namespace LyricPulse.Rendering.Styles;

/// <summary>
/// The Lyric Flow cover intro, shared by every stage style: before the vocals the album cover sits large in the
/// centre with the song title and artist under it, then glides on a slow, critically damped swoop into a small
/// thumbnail in the corner as the first line nears, and drifts back to the centre on a long break or a pause.
/// The style's lyrics fade in as the cover leaves and fade out as it returns.
/// <para>
/// The router drives it on the full Stage canvas only, never on the desktop overlay, gallery cards or OBS, and
/// not for Code Glow (its terminal intro is its own) or Lyric Flow (which draws the same cover inside its tunnel).
/// It never draws a clock or date. Reduced Motion snaps between the two poses with no glide.
/// </para>
/// </summary>
internal sealed class AlbumCoverDock : IDisposable
{
    private static readonly SKSamplingOptions CoverSampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    private readonly SKPaint _text = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _shadow = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _image = new() { IsAntialias = true };
    private readonly SKMaskFilter _shadowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 6f);
    private readonly SKMaskFilter _cardShadowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 0.07f);
    private readonly SKRoundRect _cardRect = new();
    private readonly FlowWordCache _labelCache = new();

    private SKImage? _cover;
    private string? _artHash;
    private int _artLength;
    private LyricFlowTint _tint = LyricFlowTint.Champagne;
    private LyricFlowTint.CoverStats? _coverStats;
    private AlbumAccentPalette? _tintPalette;
    private bool _tintDemo;
    private bool _tintResolved;
    private SKShader? _auraShader;
    private SKShader? _fallbackShader;

    private float _dock;
    private float _dockVelocity;
    private float _sinceVocal = float.PositiveInfinity;
    private bool _initialized;
    private bool _disposed;

    /// <summary>0 = cover centred, 1 = docked in the corner.</summary>
    internal float DockProgress => _dock;

    /// <summary>How much of the style's lyrics show: none while the cover holds the centre, all once it has left.</summary>
    internal float LyricsVisibility => SmoothUnit(_dock / 0.6f);

    /// <summary>True while the centred cover owns the stage, so nothing else should claim its centre.</summary>
    internal bool HoldsCentre => _dock < 0.5f;

    /// <summary>Whether the cover intro runs for this frame's style and surface.</summary>
    internal static bool AppliesTo(in FrameRenderPacket packet) =>
        packet.SurfaceMode == StageRenderSurfaceMode.StageCanvas
        && packet.EffectiveStyle is not (OverlayStyleId.CodeGlow or OverlayStyleId.LyricFlow)
        && (packet.SceneSnapshot.Document ?? packet.PlaybackSnapshot?.Document) is { Lines.IsDefaultOrEmpty: false };

    /// <summary>Forgets the glide so the next frame snaps to its pose (new style, track or seek).</summary>
    internal void Reset()
    {
        _initialized = false;
        _dockVelocity = 0f;
        _sinceVocal = float.PositiveInfinity;
    }

    /// <summary>Steps the dock spring. Returns true while the cover is still moving.</summary>
    internal bool Advance(in FrameRenderPacket packet)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var dt = float.IsFinite(packet.DeltaSeconds) ? Math.Clamp(packet.DeltaSeconds, 0f, 0.1f) : 0f;
        var playing = packet.SceneSnapshot.PlaybackState == MediaPlaybackState.Playing;
        var (vocal, nextStartIn) = SampleVocals(packet);

        // Same rules as Lyric Flow: dock while vocals run, starting a beat early; return only on a long break or a pause.
        _sinceVocal = vocal ? 0f : _sinceVocal + dt;
        var vocalSoon = nextStartIn <= LyricFlowStyleRenderer.DockLeadSeconds;
        var shortGap = _sinceVocal < LyricFlowStyleRenderer.UndockDelaySeconds || nextStartIn < LyricFlowStyleRenderer.LongBreakSeconds;
        var target = playing && (vocal || vocalSoon || (_dock > 0.5f && shortGap)) ? 1f : 0f;

        if (!_initialized || packet.ReducedMotion)
        {
            // Opening a style mid-song, a seek or Reduced Motion: land on the pose without a glide.
            var moved = _initialized && Math.Abs(_dock - target) > 0.0005f;
            _dock = target;
            _dockVelocity = 0f;
            _initialized = true;
            return moved;
        }

        var steps = Math.Max(1, (int)MathF.Ceiling(dt / 0.008f));
        var h = dt / steps;
        for (var i = 0; i < steps; i++)
        {
            var omega = LyricFlowStyleRenderer.DockOmega;
            var accel = (omega * omega * (target - _dock)) - (2f * LyricFlowStyleRenderer.DockZeta * omega * _dockVelocity);
            _dockVelocity += accel * h;
            _dock += _dockVelocity * h;
        }

        if (!float.IsFinite(_dock) || !float.IsFinite(_dockVelocity))
        {
            _dock = target;
            _dockVelocity = 0f;
        }

        if (Math.Abs(_dock - target) < 0.0005f && Math.Abs(_dockVelocity) < 0.001f)
        {
            _dock = target;
            _dockVelocity = 0f;
            return false;
        }

        return true;
    }

    /// <summary>Whether a vocal line is running, and seconds until the next line starts (infinity when none).</summary>
    internal static (bool Vocal, float NextStartIn) SampleVocals(FrameRenderPacket packet)
    {
        var document = packet.SceneSnapshot.Document ?? packet.PlaybackSnapshot?.Document;
        if (document is null || document.Lines.IsDefaultOrEmpty)
        {
            return (false, float.PositiveInfinity);
        }

        var position = packet.SceneSnapshot.EffectivePosition;
        var vocal = false;
        var next = float.PositiveInfinity;
        foreach (var line in document.Lines)
        {
            if (line.IsInstrumentalBreak || string.IsNullOrWhiteSpace(line.RawText))
            {
                continue;
            }

            if (line.StartTime > position)
            {
                next = (float)(line.StartTime - position).TotalSeconds;
                break;
            }

            if (position < line.EndTime)
            {
                vocal = true;
            }
        }

        return (vocal, next);
    }

    internal void Render(in StyleRenderContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var packet = context.Packet;
        var w = packet.ViewportWidthDip;
        var h = packet.ViewportHeightDip;
        if (w <= 0f || h <= 0f)
        {
            return;
        }

        EnsureCover(packet);
        var canvas = context.Canvas;
        var rect = LyricFlowStyleRenderer.ResolveCoverRect(w, h, packet.IsCompactCard, _dock);
        var side = rect.Width;
        if (side < 4f)
        {
            return;
        }

        var docked = Math.Clamp(_dock, 0f, 1f);

        // Soft album-tinted glow lighting the card from behind, quieter once docked.
        if (_auraShader is not null)
        {
            var save = canvas.Save();
            try
            {
                var glow = side * 1.25f;
                canvas.Translate(rect.MidX, rect.MidY);
                canvas.Scale(glow, glow);
                _fill.Shader = _auraShader;
                _fill.Color = SKColors.White.WithAlpha(ToByte(0.55f * (1f - (0.45f * docked))));
                canvas.DrawRect(-1f, -1f, 2f, 2f, _fill);
            }
            finally
            {
                canvas.RestoreToCount(save);
                _fill.Shader = null;
            }
        }

        var cardSave = canvas.Save();
        try
        {
            canvas.Translate(rect.Left, rect.Top);
            canvas.Scale(side);
            var radius = 0.06f + (0.14f * docked);
            _cardRect.SetRect(new SKRect(0f, 0f, 1f, 1f), radius, radius);

            _fill.MaskFilter = _cardShadowBlur;
            _fill.Color = new SKColor(0, 0, 0, 150);
            canvas.Save();
            canvas.Translate(0f, 0.045f);
            canvas.DrawRoundRect(_cardRect, _fill);
            canvas.Restore();
            _fill.MaskFilter = null;

            canvas.Save();
            canvas.ClipRoundRect(_cardRect, SKClipOperation.Intersect, antialias: true);
            if (_cover is not null)
            {
                canvas.DrawImage(_cover, new SKRect(0f, 0f, 1f, 1f), CoverSampling, _image);
            }
            else
            {
                _fill.Shader = _fallbackShader;
                _fill.Color = SKColors.White;
                canvas.DrawRect(0f, 0f, 1f, 1f, _fill);
                _fill.Shader = null;
            }

            canvas.Restore();

            _stroke.StrokeWidth = 1f / side;
            _stroke.Color = _tint.Rim.ToSkColorWithAlpha(0.30f);
            canvas.DrawRoundRect(_cardRect, _stroke);
        }
        finally
        {
            canvas.RestoreToCount(cardSave);
        }

        DrawLabel(canvas, in context, rect);
    }

    private void DrawLabel(SKCanvas canvas, in StyleRenderContext context, SKRect card)
    {
        var packet = context.Packet;
        var track = packet.PlaybackSnapshot?.Track ?? (packet.SceneSnapshot.Document ?? packet.PlaybackSnapshot?.Document)?.Track;
        if (track is null)
        {
            return;
        }

        var title = FirstNonBlank(track.RawTitle, track.NormalizedTitle);
        var artist = FirstNonBlank(track.RawArtist, track.PrimaryArtist);
        if (title is null && artist is null)
        {
            return;
        }

        var w = packet.ViewportWidthDip;
        var dock = Math.Clamp(_dock, 0f, 1f);

        // Under the centred card: the caption leaves first as the cover lifts off, and settles back last.
        var intro = 1f - SmoothUnit(dock / 0.28f);
        if (intro > 0.01f)
        {
            var size = Math.Clamp(card.Height * 0.10f, 12f, packet.IsCompactCard ? 18f : 32f);
            var maxWidth = Math.Min(w * 0.86f, Math.Max(card.Width * 1.9f, 220f));
            var baseline = card.Bottom + (size * 1.75f) + ((1f - intro) * size * 0.5f);
            DrawLine(canvas, in context, 1, title, card.MidX, baseline, size, maxWidth, intro, 0.5f, _tint.TextCore);
            DrawLine(canvas, in context, 2, artist, card.MidX, baseline + (size * 1.3f), size * 0.66f, maxWidth, intro * 0.62f, 0.5f, _tint.Rim);
        }

        // Docked: a compact now-playing caption beside the thumbnail, fading in once the card has landed.
        var landed = SmoothUnit((dock - 0.8f) / 0.2f);
        if (landed > 0.01f && !packet.IsCompactCard)
        {
            var right = card.Left - 12f;
            var maxWidth = Math.Min(w * 0.3f, 320f);
            DrawLine(canvas, in context, 1, title, right, card.MidY - 1f, 13f, maxWidth, landed * 0.9f, 1f, _tint.TextCore);
            DrawLine(canvas, in context, 2, artist, right, card.MidY + 15f, 11f, maxWidth, landed * 0.55f, 1f, _tint.Rim);
        }
    }

    private void DrawLine(SKCanvas canvas, in StyleRenderContext context, int key, string? text,
        float anchorX, float baseline, float size, float maxWidth, float alpha, float align, RgbColor color)
    {
        if (text is null || alpha <= 0.004f)
        {
            return;
        }

        var shaped = _labelCache.Get(context.Fonts, context.Packet.ActiveFontId, key, text);
        if (shaped.Blob is not { } blob)
        {
            return;
        }

        var k = size / FlowWordCache.ReferenceSize;
        if (shaped.Width * k > maxWidth)
        {
            k = maxWidth / Math.Max(1f, shaped.Width);
        }

        var save = canvas.Save();
        try
        {
            canvas.Translate(anchorX - (shaped.Width * k * align), baseline);
            canvas.Scale(k);
            _shadow.MaskFilter = _shadowBlur;
            _shadow.Color = new SKColor(0, 0, 0, ToByte(alpha * 0.6f));
            canvas.DrawText(blob, 0f, 3f, _shadow);
            _shadow.MaskFilter = null;
            _text.Color = color.ToSkColorWithAlpha(alpha);
            canvas.DrawText(blob, 0f, 0f, _text);
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }

    private void EnsureCover(FrameRenderPacket packet)
    {
        var art = packet.PlaybackSnapshot?.AlbumArt;
        var hasArt = art is not null && !art.ImageBytes.IsEmpty;
        var unchanged = hasArt
            ? string.Equals(_artHash, art!.Sha256Hash, StringComparison.Ordinal) && _artLength == art.ImageBytes.Length
            : _artHash is null;
        if (!unchanged)
        {
            _cover?.Dispose();
            _cover = null;
            _coverStats = null;
            _artHash = hasArt ? art!.Sha256Hash : null;
            _artLength = hasArt ? art!.ImageBytes.Length : 0;
            if (hasArt)
            {
                SKImage? blur = null;
                try
                {
                    (_cover, blur) = SkiaAlbumColorExtractor.DecodeGlassStageTextures(art!.ImageBytes.Span, coverDimension: 256, backdropDimension: 32);
                    _coverStats = LyricFlowTint.Measure(_cover);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OutOfMemoryException)
                {
                    _cover?.Dispose();
                    _cover = null;
                }
                finally
                {
                    blur?.Dispose();
                }
            }

            _tintResolved = false;
        }

        var demo = packet.PlaybackSnapshot?.IsDemoMode ?? false;
        if (_tintResolved && ReferenceEquals(_tintPalette, packet.Palette) && _tintDemo == demo && _auraShader is not null)
        {
            return;
        }

        _tintPalette = packet.Palette;
        _tintDemo = demo;
        _tintResolved = true;
        _tint = LyricFlowTint.Resolve(_coverStats, packet.Palette, demo);
        _auraShader?.Dispose();
        _fallbackShader?.Dispose();
        var t = _tint;
        _auraShader = SKShader.CreateRadialGradient(SKPoint.Empty, 1f,
            [t.Glow.ToSkColorWithAlpha(1f), t.Glow.ToSkColorWithAlpha(0.34f), t.Glow.ToSkColorWithAlpha(0f)], [0f, 0.42f, 1f], SKShaderTileMode.Clamp);
        _fallbackShader = SKShader.CreateLinearGradient(SKPoint.Empty, new SKPoint(1f, 1f),
            [t.Glow.ToSkColor(), t.Horizon.ToSkColor(), StyleLayoutHelper.BlendSrgb(t.Base, t.Horizon, 0.25f).ToSkColor()], [0f, 0.55f, 1f], SKShaderTileMode.Clamp);
    }

    private static string? FirstNonBlank(string? first, string? second) =>
        !string.IsNullOrWhiteSpace(first) ? first.Trim() : !string.IsNullOrWhiteSpace(second) ? second.Trim() : null;

    private static float SmoothUnit(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    private static byte ToByte(float alpha) => (byte)Math.Clamp(MathF.Round(alpha * 255f), 0f, 255f);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cover?.Dispose();
        _auraShader?.Dispose();
        _fallbackShader?.Dispose();
        _labelCache.Dispose();
        _fill.Dispose();
        _stroke.Dispose();
        _text.Dispose();
        _shadow.Dispose();
        _image.Dispose();
        _shadowBlur.Dispose();
        _cardShadowBlur.Dispose();
        _cardRect.Dispose();
    }
}
