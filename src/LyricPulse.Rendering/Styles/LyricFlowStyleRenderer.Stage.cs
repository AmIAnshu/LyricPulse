using LyricPulse.Core.Models;
using LyricPulse.Rendering.Color;
using LyricPulse.Rendering.Host;
using LyricPulse.Rendering.Styles.LyricFlow;
using SkiaSharp;

namespace LyricPulse.Rendering.Styles;

public sealed partial class LyricFlowStyleRenderer
{
    private static readonly SKSamplingOptions CoverSampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    // Paints and filters: created once, recoloured per draw.
    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _softFill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _text = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _bloom = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _shadow = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
    private readonly SKPaint _beam = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
    private readonly SKPaint _image = new() { IsAntialias = true };
    private readonly SKMaskFilter _bloomBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 13f);
    private readonly SKMaskFilter _shadowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 6f);
    private readonly SKMaskFilter _unitSoftBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 0.035f);
    private readonly SKMaskFilter _cardShadowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 0.07f);
    private readonly SKMaskFilter _beamBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 5f);

    // Depth-of-field levels for distant words, in the 96-unit word space (they shrink with the word).
    private readonly SKMaskFilter[] _fogBlurs =
    [
        SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 0.6f),
        SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 5f),
        SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 11f),
        SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 19f),
    ];

    private const int RingCount = 7;

    // Geometry: unit-space shapes drawn under affine transforms, and the perimeter cached per viewport size.
    private readonly SKPath _cone = BuildCone();
    private readonly SKPath _perimeter = new();
    private readonly SKPath _segment = new();
    private readonly SKPathMeasure _measure = new();
    private readonly SKRoundRect _cardRect = new();
    private SKSize _perimeterSize;
    private float _perimeterLength;

    // Album look: decoded once per cover, shaders rebuilt only when the tint changes.
    private SKImage? _cover;
    private string? _artHash;
    private int _artLength;
    private LyricFlowTint.CoverStats? _coverStats;
    private LyricFlowTint _tint = LyricFlowTint.Champagne;
    private AlbumAccentPalette? _tintPalette;
    private bool _tintDemo;
    private bool _tintResolved;
    private SKShader? _auraShader;
    private SKShader? _horizonShader;
    private SKShader? _coneShader;
    private SKShader? _edgeShader;
    private SKShader? _baseShader;
    private SKShader? _fallbackCoverShader;
    private SKShader? _vignetteShader;

    private static SKPath BuildCone()
    {
        var path = new SKPath();
        path.MoveTo(0.43f, -0.05f);
        path.LineTo(0.57f, -0.05f);
        path.LineTo(0.86f, 1.05f);
        path.LineTo(0.14f, 1.05f);
        path.Close();
        return path;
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
                    (_cover, blur) = SkiaAlbumColorExtractor.DecodeGlassStageTextures(art!.ImageBytes.Span, coverDimension: 256, backdropDimension: 96);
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
        if (_tintResolved && ReferenceEquals(_tintPalette, packet.Palette) && _tintDemo == demo)
        {
            return;
        }

        _tintPalette = packet.Palette;
        _tintDemo = demo;
        _tintResolved = true;
        var tint = LyricFlowTint.Resolve(_coverStats, packet.Palette, demo);
        if (tint != _tint || _auraShader is null)
        {
            _tint = tint;
            RebuildShaders();
        }
    }

    private void RebuildShaders()
    {
        DisposeShaders();
        var t = _tint;
        _auraShader = SKShader.CreateRadialGradient(SKPoint.Empty, 1f,
            [t.Glow.ToSkColorWithAlpha(1f), t.Glow.ToSkColorWithAlpha(0.34f), t.Glow.ToSkColorWithAlpha(0f)], [0f, 0.42f, 1f], SKShaderTileMode.Clamp);
        _horizonShader = SKShader.CreateRadialGradient(SKPoint.Empty, 1f,
            [t.Horizon.ToSkColorWithAlpha(1f), t.Horizon.ToSkColorWithAlpha(0.3f), t.Horizon.ToSkColorWithAlpha(0f)], [0f, 0.45f, 1f], SKShaderTileMode.Clamp);
        _coneShader = SKShader.CreateLinearGradient(SKPoint.Empty, new SKPoint(0f, 1f),
            [t.Glow.ToSkColorWithAlpha(0.62f), t.Glow.ToSkColorWithAlpha(0.20f), t.Glow.ToSkColorWithAlpha(0.06f)], [0f, 0.5f, 1f], SKShaderTileMode.Clamp);
        _edgeShader = SKShader.CreateLinearGradient(SKPoint.Empty, new SKPoint(0f, 1f),
            [t.Rim.ToSkColorWithAlpha(1f), t.Rim.ToSkColorWithAlpha(0.22f), t.Rim.ToSkColorWithAlpha(0f)], [0f, 0.28f, 1f], SKShaderTileMode.Clamp);
        var top = StyleLayoutHelper.BlendSrgb(t.Base, t.Glow, 0.07f);
        var bottom = StyleLayoutHelper.BlendSrgb(t.Base, new RgbColor(0, 0, 0), 0.35f);
        _baseShader = SKShader.CreateLinearGradient(SKPoint.Empty, new SKPoint(0f, 1f),
            [top.ToSkColor(), t.Base.ToSkColor(), bottom.ToSkColor()], [0f, 0.55f, 1f], SKShaderTileMode.Clamp);
        _vignetteShader = SKShader.CreateRadialGradient(SKPoint.Empty, 1f,
            [SKColors.Transparent, SKColors.Black.WithAlpha(60), SKColors.Black.WithAlpha(170)], [0.5f, 0.8f, 1f], SKShaderTileMode.Clamp);
        _fallbackCoverShader = SKShader.CreateLinearGradient(SKPoint.Empty, new SKPoint(1f, 1f),
            [t.Glow.ToSkColor(), t.Horizon.ToSkColor(), StyleLayoutHelper.BlendSrgb(t.Base, t.Horizon, 0.25f).ToSkColor()], [0f, 0.55f, 1f], SKShaderTileMode.Clamp);
    }

    // ---- Backdrop -------------------------------------------------------------------------------------------

    private void DrawAtmosphere(SKCanvas canvas, FrameRenderPacket packet)
    {
        var w = packet.ViewportWidthDip;
        var h = packet.ViewportHeightDip;
        var reduced = packet.ReducedMotion;
        var breath = reduced ? 0f : Math.Clamp(_bass, 0f, 1f);
        var mid = reduced ? 0f : Math.Clamp(packet.EffectiveAudioMetrics.MidEnergy, 0f, 1f);
        var time = reduced ? 0f : (float)packet.RenderTimeSeconds;

        var save = canvas.Save();
        try
        {
            // Deep matte obsidian, faintly tinted by the cover.
            canvas.Scale(w, h);
            _fill.Shader = _baseShader;
            _fill.Color = SKColors.White;
            canvas.DrawRect(0f, 0f, 1f, 1f, _fill);

            // Volumetric spotlight falling from the top, swaying a little and breathing with the bass.
            var sway = reduced ? 0f : 0.018f * MathF.Sin(time * 0.31f);
            _fill.Shader = _coneShader;
            _fill.MaskFilter = _unitSoftBlur;
            _fill.Color = SKColors.White.WithAlpha(ToByte(0.62f + (0.22f * breath)));
            var coneSave = canvas.Save();
            canvas.Translate(sway, 0f);
            canvas.DrawPath(_cone, _fill);
            canvas.RestoreToCount(coneSave);
            _fill.MaskFilter = null;
        }
        finally
        {
            canvas.RestoreToCount(save);
        }

        // Light pools: an aura behind centre stage and a horizon glow along the bottom.
        var radius = Math.Min(w, h) * (0.62f + (0.05f * breath));
        DrawUnitShader(canvas, _auraShader, w * 0.5f, h * 0.47f, radius, radius, 0.30f + (0.14f * breath));
        DrawUnitShader(canvas, _horizonShader, w * 0.5f, h * 1.02f, w * 0.62f, h * 0.30f, 0.24f + (0.14f * mid) + (0.08f * breath));
        DrawUnitShader(canvas, _auraShader, w * 0.16f, h * 0.96f, w * 0.34f, h * 0.24f, 0.16f + (0.08f * breath));

        // Lens vignette: pulls the eye to centre stage and deepens the tunnel.
        DrawUnitShader(canvas, _vignetteShader, w * 0.5f, h * 0.52f, w * 0.74f, h * 0.8f, 1f);
        _fill.Shader = null;
    }

    private void DrawUnitShader(SKCanvas canvas, SKShader? shader, float cx, float cy, float rx, float ry, float alpha)
    {
        if (shader is null || rx <= 0f || ry <= 0f || alpha <= 0.002f)
        {
            return;
        }

        var save = canvas.Save();
        try
        {
            canvas.Translate(cx, cy);
            canvas.Scale(rx, ry);
            _fill.Shader = shader;
            _fill.Color = SKColors.White.WithAlpha(ToByte(alpha));
            canvas.DrawRect(-1f, -1f, 2f, 2f, _fill);
        }
        finally
        {
            canvas.RestoreToCount(save);
            _fill.Shader = null;
        }
    }

    // ---- Cover card -----------------------------------------------------------------------------------------

    /// <summary>The cover card's rectangle for a dock progress (0 centre, 1 docked).</summary>
    internal static SKRect ResolveCoverRect(float w, float h, bool compact, float dock)
    {
        var centerSide = h * (compact ? 0.40f : CoverCenterFraction);
        var dockSide = compact ? 26f : Math.Clamp(DockSizeDip, 46f, 54f);
        var margin = compact ? 8f : 24f;
        // Below 900 DIPs the Studio transport dock spans the bottom edge, so the thumbnail sits above it.
        var bottomClear = compact ? 8f : w >= 900f ? 26f : 118f;
        var c = new SKPoint(w * 0.5f, h * 0.47f);
        var d = new SKPoint(w - margin - (dockSide * 0.5f), h - bottomClear - (dockSide * 0.5f));
        d.Y = Math.Max(d.Y, c.Y);
        var t = Math.Clamp(dock, -0.08f, 1.08f);
        var u = 1f - t;
        // Swoop: a quadratic arc that leaves sideways before dropping into the corner.
        var k = new SKPoint(d.X, c.Y + ((d.Y - c.Y) * 0.15f));
        var x = (u * u * c.X) + (2f * u * t * k.X) + (t * t * d.X);
        var y = (u * u * c.Y) + (2f * u * t * k.Y) + (t * t * d.Y);
        var side = MathF.Exp(MathF.Log(centerSide) + ((MathF.Log(dockSide) - MathF.Log(centerSide)) * Math.Clamp(t, 0f, 1.04f)));
        return new SKRect(x - (side * 0.5f), y - (side * 0.5f), x + (side * 0.5f), y + (side * 0.5f));
    }

    private void DrawCover(SKCanvas canvas, in StyleRenderContext context)
    {
        var packet = context.Packet;
        var w = packet.ViewportWidthDip;
        var h = packet.ViewportHeightDip;
        var rect = ResolveCoverRect(w, h, packet.IsCompactCard, _dock);
        var side = rect.Width;
        if (side < 4f)
        {
            return;
        }

        var breath = packet.ReducedMotion ? 0f : Math.Clamp(_bass, 0f, 1f);
        var docked = Math.Clamp(_dock, 0f, 1f);

        // Soft album-tinted glow lighting the card from behind.
        DrawUnitShader(canvas, _auraShader, rect.MidX, rect.MidY, side * 1.25f, side * 1.25f, (0.55f + (0.2f * breath)) * (1f - (0.45f * docked)));

        var save = canvas.Save();
        try
        {
            canvas.Translate(rect.Left, rect.Top);
            canvas.Scale(side);
            var radius = 0.06f + (0.14f * docked);
            _cardRect.SetRect(new SKRect(0f, 0f, 1f, 1f), radius, radius);

            // Drop shadow.
            _softFill.MaskFilter = _cardShadowBlur;
            _softFill.Color = new SKColor(0, 0, 0, 150);
            canvas.Save();
            canvas.Translate(0f, 0.045f);
            canvas.DrawRoundRect(_cardRect, _softFill);
            canvas.Restore();
            _softFill.MaskFilter = null;

            canvas.Save();
            canvas.ClipRoundRect(_cardRect, SKClipOperation.Intersect, antialias: true);
            if (_cover is not null)
            {
                canvas.DrawImage(_cover, new SKRect(0f, 0f, 1f, 1f), CoverSampling, _image);
            }
            else
            {
                DrawFallbackCover(canvas);
            }

            canvas.Restore();

            // 1 px specular rim, brighter along the top edge.
            _stroke.StrokeWidth = 1f / side;
            _stroke.Shader = null;
            _stroke.Color = _tint.Rim.ToSkColorWithAlpha(0.30f);
            canvas.DrawRoundRect(_cardRect, _stroke);
            _stroke.Color = SKColors.White.WithAlpha(70);
            canvas.DrawLine(radius, 0.5f / side, 1f - radius, 0.5f / side, _stroke);
        }
        finally
        {
            canvas.RestoreToCount(save);
        }

        DrawCoverLabel(canvas, in context, rect);
    }

    private void DrawCoverLabel(SKCanvas canvas, in StyleRenderContext context, SKRect card)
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
            DrawLabelLine(canvas, in context, 1, title, card.MidX, baseline, size, maxWidth, intro, 0.5f, _tint.TextCore);
            DrawLabelLine(canvas, in context, 2, artist, card.MidX, baseline + (size * 1.3f), size * 0.66f, maxWidth,
                intro * 0.62f, 0.5f, _tint.Rim);
        }

        // Docked: a compact now-playing caption beside the thumbnail, fading in once the card has landed.
        var docked = SmoothUnit((dock - 0.8f) / 0.2f);
        if (docked > 0.01f && !packet.IsCompactCard)
        {
            var right = card.Left - 12f;
            var maxWidth = Math.Min(w * 0.3f, 320f);
            DrawLabelLine(canvas, in context, 1, title, right, card.MidY - 1f, 13f, maxWidth, docked * 0.9f, 1f, _tint.TextCore);
            DrawLabelLine(canvas, in context, 2, artist, right, card.MidY + 15f, 11f, maxWidth, docked * 0.55f, 1f, _tint.Rim);
        }
    }

    private void DrawLabelLine(SKCanvas canvas, in StyleRenderContext context, int key, string? text,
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

    private static string? FirstNonBlank(string? first, string? second) =>
        !string.IsNullOrWhiteSpace(first) ? first.Trim() : !string.IsNullOrWhiteSpace(second) ? second.Trim() : null;

    private static float SmoothUnit(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    private void DrawFallbackCover(SKCanvas canvas)
    {
        // A procedural sleeve: tinted gradient with soft grooves, so the card never shows an empty hole.
        _fill.Shader = _fallbackCoverShader;
        _fill.Color = SKColors.White;
        canvas.DrawRect(0f, 0f, 1f, 1f, _fill);
        _fill.Shader = null;
        _stroke.StrokeWidth = 0.012f;
        for (var ring = 0; ring < 4; ring++)
        {
            _stroke.Color = _tint.TextCore.ToSkColorWithAlpha(0.10f + (0.04f * ring));
            canvas.DrawCircle(0.5f, 0.5f, 0.12f + (0.08f * ring), _stroke);
        }

        _fill.Color = _tint.TextCore.ToSkColorWithAlpha(0.55f);
        canvas.DrawCircle(0.5f, 0.5f, 0.045f, _fill);
    }

    // ---- Warp streaks ---------------------------------------------------------------------------------------

    private void DrawStreaks(SKCanvas canvas, FrameRenderPacket packet)
    {
        var w = packet.ViewportWidthDip;
        var h = packet.ViewportHeightDip;
        var vx = w * 0.5f;
        var vy = h * (FocalYFraction - 0.16f);
        var reach = 0.5f * MathF.Sqrt((w * w) + (h * h));
        _stroke.Shader = null;
        _stroke.StrokeWidth = packet.IsCompactCard ? 0.8f : 1.1f;
        foreach (ref readonly var streak in _streaks.Streaks)
        {
            if (!streak.Alive)
            {
                continue;
            }

            var d = streak.Distance;
            var fadeIn = Math.Clamp((d - 0.03f) / 0.12f, 0f, 1f);
            var fadeOut = Math.Clamp((1.15f - d) / 0.25f, 0f, 1f);
            var alpha = streak.Brightness * fadeIn * fadeOut;
            if (alpha <= 0.01f)
            {
                continue;
            }

            var dx = MathF.Cos(streak.Angle);
            var dy = MathF.Sin(streak.Angle);
            var r0 = d * reach;
            var length = reach * (0.012f + (0.11f * d * d)) * (0.6f + streak.Speed);
            _stroke.Color = _tint.TextCore.ToSkColorWithAlpha(alpha);
            canvas.DrawLine(vx + (dx * r0), vy + (dy * r0), vx + (dx * (r0 + length)), vy + (dy * (r0 + length)), _stroke);
        }
    }

    // ---- Perimeter neon -------------------------------------------------------------------------------------

    private void DrawPerimeter(SKCanvas canvas, FrameRenderPacket packet)
    {
        var settings = packet.PlaybackSnapshot?.Settings ?? AppSettings.Default;
        if (settings.EdgeGlowMode == EdgeGlowMode.Off)
        {
            return;
        }

        var w = packet.ViewportWidthDip;
        var h = packet.ViewportHeightDip;
        var intensity = float.IsFinite(settings.EdgeGlowIntensity) ? Math.Clamp(settings.EdgeGlowIntensity, 0.1f, 1.5f) : 0.9f;
        var beat = packet.ReducedMotion ? 0f : Math.Clamp(packet.EffectiveAudioMetrics.BeatPulse, 0f, 1f);
        var compact = packet.IsCompactCard;
        var depth = Math.Min(w, h) * (compact ? 0.06f : 0.075f);
        var bloom = (0.20f + (0.14f * beat)) * intensity;

        // Wide soft inward bloom on every edge; the bottom edge burns brightest, like the reference screen.
        DrawEdge(canvas, 0f, 0f, w, depth, 0f, bloom * 0.8f);
        DrawEdge(canvas, w, h, w, depth * 1.25f, 180f, bloom * 1.35f);
        DrawEdge(canvas, 0f, h, h, depth, 270f, bloom);
        DrawEdge(canvas, w, 0f, h, depth, 90f, bloom);

        EnsurePerimeter(w, h, compact);
        _beam.Shader = null;
        _beam.MaskFilter = null;
        _beam.StrokeWidth = compact ? 1f : 1.6f;
        _beam.Color = _tint.Rim.ToSkColorWithAlpha(Math.Clamp((0.42f + (0.2f * beat)) * intensity, 0f, 1f));
        canvas.DrawPath(_perimeter, _beam);

        if (packet.ReducedMotion || settings.EdgeGlowAnimation == EdgeGlowAnimationMode.Still || _perimeterLength <= 0f)
        {
            return;
        }

        // The chasing beam: a bright head with a fading tail, bloomed wide and cored thin.
        var head = _beamPhase * _perimeterLength;
        var length = _perimeterLength * 0.16f;
        for (var part = 0; part < 4; part++)
        {
            var fade = 1f - (part * 0.24f);
            var stop = head - (length * part * 0.25f);
            var start = stop - (length * 0.25f);
            _beam.MaskFilter = _beamBlur;
            _beam.StrokeWidth = compact ? 3f : 6f;
            _beam.Color = _tint.Rim.ToSkColorWithAlpha(Math.Clamp(0.75f * fade * intensity * (0.85f + (0.3f * beat)), 0f, 1f));
            DrawPerimeterSegment(canvas, start, stop);
            _beam.MaskFilter = null;
            _beam.StrokeWidth = compact ? 1.1f : 2f;
            _beam.Color = StyleLayoutHelper.BlendSrgb(_tint.Rim, new RgbColor(255, 255, 255), 0.5f).ToSkColorWithAlpha(Math.Clamp(0.95f * fade * intensity, 0f, 1f));
            DrawPerimeterSegment(canvas, start, stop);
        }
    }

    private void DrawEdge(SKCanvas canvas, float x, float y, float length, float depth, float degrees, float alpha)
    {
        var save = canvas.Save();
        try
        {
            canvas.Translate(x, y);
            canvas.RotateDegrees(degrees);
            canvas.Scale(length, depth);
            _fill.Shader = _edgeShader;
            _fill.Color = SKColors.White.WithAlpha(ToByte(alpha));
            canvas.DrawRect(0f, 0f, 1f, 1f, _fill);
        }
        finally
        {
            canvas.RestoreToCount(save);
            _fill.Shader = null;
        }
    }

    private void EnsurePerimeter(float w, float h, bool compact)
    {
        if (_perimeterSize.Width == w && _perimeterSize.Height == h)
        {
            return;
        }

        _perimeterSize = new SKSize(w, h);
        var inset = compact ? 1f : 1.5f;
        var radius = compact ? 6f : 12f;
        _perimeter.Reset();
        _perimeter.AddRoundRect(new SKRect(inset, inset, w - inset, h - inset), radius, radius);
        _measure.SetPath(_perimeter, true);
        _perimeterLength = _measure.Length;
    }

    private void DrawPerimeterSegment(SKCanvas canvas, float start, float stop)
    {
        var length = _perimeterLength;
        start = ((start % length) + length) % length;
        stop = ((stop % length) + length) % length;
        _segment.Reset();
        if (stop >= start)
        {
            _measure.GetSegment(start, stop, _segment, true);
        }
        else
        {
            _measure.GetSegment(start, length, _segment, true);
            _measure.GetSegment(0f, stop, _segment, true);
        }

        canvas.DrawPath(_segment, _beam);
    }

    // ---- Depth tunnel ---------------------------------------------------------------------------------------

    private void DrawTunnel(SKCanvas canvas, in StyleRenderContext context, TunnelFrame frame, float opacity, bool overlay)
    {
        if (frame.IsEmpty)
        {
            return;
        }

        var packet = context.Packet;
        var w = packet.ViewportWidthDip;
        var h = packet.ViewportHeightDip;
        var compact = packet.IsCompactCard;
        var size = Math.Min(w * 0.095f, h * 0.16f) * Math.Clamp(packet.EffectiveHeroFontSizeDip / 44f, 0.78f, 1.25f);
        size = Math.Clamp(size, 12f, compact ? 46f : 150f);
        var focal = new SKPoint(w * 0.5f, h * (compact ? 0.60f : FocalYFraction));
        if (!packet.ReducedMotion && !overlay)
        {
            // A slow handheld drift of the camera, so even a held word never sits dead still.
            var t = (float)packet.RenderTimeSeconds;
            focal.X += w * 0.007f * MathF.Sin(t * 0.21f);
            focal.Y += h * 0.006f * MathF.Sin((t * 0.17f) + 1.3f);
        }

        // Far to near, so nearer words paint over the receding ones. The departing ghost goes under the focal word:
        // it is fading and blurred, and the word being sung must stay the clearest thing on screen.
        DrawSlot(canvas, in context, frame.Up4, focal, size, opacity, overlay);
        DrawSlot(canvas, in context, frame.Up3, focal, size, opacity, overlay);
        DrawSlot(canvas, in context, frame.Up2, focal, size, opacity, overlay);
        DrawSlot(canvas, in context, frame.Up1, focal, size, opacity, overlay);
        DrawSlot(canvas, in context, frame.Departing, focal, size, opacity, overlay);
        DrawSlot(canvas, in context, frame.Active, focal, size, opacity, overlay);
    }

    private void DrawSlot(SKCanvas canvas, in StyleRenderContext context, TunnelWord? slot, SKPoint focal, float size, float opacity, bool overlay)
    {
        if (slot is not { } word)
        {
            return;
        }

        var packet = context.Packet;
        var w = packet.ViewportWidthDip;
        var h = packet.ViewportHeightDip;
        var reduced = packet.ReducedMotion;
        var shaped = _wordCache.Get(context.Fonts, packet.ActiveFontId, word.Key, word.Text);
        var iconExtent = _icons is not null && word.Visual is not null ? FlowWordCache.ReferenceSize * 0.95f : 0f;
        var fullWidth = shaped.Width + iconExtent;
        var baseScale = size / FlowWordCache.ReferenceSize;
        var maxWidth = w * 0.84f;
        if (fullWidth * baseScale > maxWidth)
        {
            baseScale = maxWidth / Math.Max(1f, fullWidth);
        }

        float x, y, scale, alpha, focus, fog;
        if (word.IsDeparting)
        {
            var (grow, drop, fade) = TunnelProjection.Depart(word.Depart);
            if (overlay)
            {
                // Keep the rush inside the overlay inset.
                grow = 1f + ((grow - 1f) * 0.3f);
                drop *= 0.35f;
            }

            var p = word.Depart;
            x = focal.X + (word.Stagger * w * 0.09f * MathF.Pow(p, 1.35f));
            y = focal.Y + (drop * h);
            scale = TunnelProjection.Scale(word.Depth) * grow;
            alpha = fade;
            focus = 1f;
            fog = 0f;
        }
        else
        {
            var depth = word.Depth;
            var (ox, oy) = TunnelProjection.Offset(depth, word.Stagger);
            x = focal.X + (ox * w);
            y = focal.Y + (oy * h);
            scale = TunnelProjection.Scale(depth);
            alpha = TunnelProjection.Opacity(depth) * word.Fade;
            focus = 1f - Math.Clamp(depth, 0f, 1f);
            fog = overlay ? 0f : TunnelProjection.Fog(depth);
            if (!reduced && depth > 0.05f)
            {
                // Waiting words bob gently on their own phase, like dust in the beam.
                var phase = LyricFlowTunnel.Hash01(word.Key) * MathF.Tau;
                var t = (float)packet.RenderTimeSeconds;
                var bob = Math.Min(1f, depth);
                y += h * 0.007f * bob * MathF.Sin((t * 0.9f) + phase);
                x += w * 0.004f * bob * MathF.Sin((t * 0.63f) + (phase * 1.7f));
            }

            if (!reduced && depth < 0.5f)
            {
                // The focal word kicks a touch on the beat.
                scale *= 1f + (0.025f * Math.Clamp(packet.EffectiveAudioMetrics.BeatPulse, 0f, 1f) * (1f - (2f * Math.Max(0f, depth))));
            }
        }

        alpha *= opacity;
        if (alpha <= 0.004f)
        {
            return;
        }

        var k = baseScale * scale;
        if (word.IsDeparting && !overlay && !reduced && TryDrawDepartingBlurred(in context, shaped, word, x, y, k, alpha, h))
        {
            return;
        }

        DrawWord(canvas, in context, shaped, word, x, y, k, alpha, focus, fog, overlay);
    }

    private void DrawWord(SKCanvas canvas, in StyleRenderContext context, FlowWord shaped, TunnelWord word,
        float x, float y, float k, float alpha, float focus, float fog, bool overlay)
    {
        var iconExtent = _icons is not null && word.Visual is not null ? FlowWordCache.ReferenceSize * 0.95f : 0f;
        var save = canvas.Save();
        try
        {
            canvas.Translate(x, y);
            canvas.Scale(k);
            canvas.Translate(-(shaped.Width + iconExtent) * 0.5f, -(shaped.Ascent + shaped.Descent) * 0.5f);
            if (shaped.Blob is { } blob)
            {
                // Atmospheric perspective: far words take on the light's colour and soften into the haze.
                var core = StyleLayoutHelper.BlendSrgb(_tint.TextCore, _tint.Glow, (0.10f * (1f - focus)) + (0.45f * fog));
                if (fog > 0.02f)
                {
                    DrawFogged(canvas, blob, core, alpha, fog);
                }
                else
                {
                    // Depth shadow, then the album-kissed bloom (a dark halo on the desktop), then the crisp core.
                    _shadow.MaskFilter = _shadowBlur;
                    _shadow.Color = new SKColor(0, 0, 0, ToByte(alpha * (overlay ? 0.75f : 0.45f)));
                    canvas.DrawText(blob, 0f, overlay ? 2f : 6f, _shadow);
                    _shadow.MaskFilter = null;

                    _bloom.MaskFilter = _bloomBlur;
                    _bloom.Color = overlay
                        ? new SKColor(0, 0, 0, ToByte(alpha * 0.55f))
                        : _tint.Glow.ToSkColorWithAlpha(alpha * (0.16f + (0.34f * focus)));
                    canvas.DrawText(blob, 0f, 0f, _bloom);
                    _bloom.MaskFilter = null;

                    _text.Color = core.ToSkColorWithAlpha(alpha);
                    canvas.DrawText(blob, 0f, 0f, _text);
                }
            }

            if (iconExtent > 0f && word.Visual is { } visual)
            {
                var capCenter = shaped.Ascent * 0.36f;
                _icons!.DrawVisual(canvas, in context, visual, shaped.Width + (iconExtent * 0.55f), capCenter,
                    FlowWordCache.ReferenceSize * 0.6f, alpha * (1f - (0.6f * fog)), isActive: focus > 0.5f);
            }
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }

    /// <summary>Draws a distant word cross-faded between two pre-built blur levels, so it sharpens smoothly as it nears.</summary>
    private void DrawFogged(SKCanvas canvas, SKTextBlob blob, RgbColor core, float alpha, float fog)
    {
        var level = fog * (_fogBlurs.Length - 1);
        var lower = Math.Min(_fogBlurs.Length - 2, (int)level);
        var mix = level - lower;
        for (var pass = 0; pass < 2; pass++)
        {
            var weight = pass == 0 ? 1f - mix : mix;
            if (weight <= 0.01f)
            {
                continue;
            }

            _text.MaskFilter = _fogBlurs[lower + pass];
            _text.Color = core.ToSkColorWithAlpha(alpha * weight);
            canvas.DrawText(blob, 0f, 0f, _text);
        }

        _text.MaskFilter = null;
    }

    // ---- Tunnel rings ---------------------------------------------------------------------------------------

    private void DrawRings(SKCanvas canvas, FrameRenderPacket packet)
    {
        // Faint light frames receding down the tunnel; they ride the same camera as the words, which sells the depth.
        var w = packet.ViewportWidthDip;
        var h = packet.ViewportHeightDip;
        var focalY = h * (packet.IsCompactCard ? 0.60f : FocalYFraction);
        var beat = packet.ReducedMotion ? 0f : Math.Clamp(packet.EffectiveAudioMetrics.BeatPulse, 0f, 1f);
        var travel = packet.ReducedMotion ? 0.35f : _travel;
        var offset = travel - MathF.Floor(travel);
        _stroke.Shader = null;
        for (var ring = 0; ring < RingCount; ring++)
        {
            var depth = ring + 1f - offset - 0.5f;
            if (depth <= 0.05f)
            {
                continue;
            }

            var near = Math.Clamp((depth - 0.05f) / 0.6f, 0f, 1f);
            var far = Math.Clamp((RingCount - 0.5f - depth) / 1.6f, 0f, 1f);
            var alpha = (0.05f + (0.05f * beat)) * near * near * far;
            if (alpha <= 0.003f)
            {
                continue;
            }

            var s = TunnelProjection.Scale(depth);
            var cy = focalY + (-0.36f * (1f - s) * h);
            var hw = w * 0.56f * s;
            var hh = h * 0.46f * s;
            var radius = Math.Min(hw, hh) * 0.28f;
            _stroke.StrokeWidth = Math.Max(0.6f, 2.2f * s);
            _stroke.Color = _tint.Rim.ToSkColorWithAlpha(alpha);
            canvas.DrawRoundRect(w * 0.5f - hw, cy - hh, hw * 2f, hh * 2f, radius, radius, _stroke);
        }
    }

    private bool TryDrawDepartingBlurred(in StyleRenderContext context, FlowWord shaped, TunnelWord word,
        float x, float y, float k, float alpha, float viewportHeight)
    {
        var allowCpu = context.AllowCpuShaders;
        if ((!context.ShadersEnabled && !allowCpu) || !context.Shaders.IsMotionBlurReady)
        {
            return false;
        }

        var packet = context.Packet;
        var speedDip = TunnelProjection.DepartSpeed(word.Depart) * viewportHeight;
        var iconExtent = _icons is not null && word.Visual is not null ? FlowWordCache.ReferenceSize * 0.95f : 0f;
        var pad = 36f;
        var halfW = ((shaped.Width + iconExtent) * 0.5f * k) + pad;
        var halfH = ((shaped.Descent - shaped.Ascent) * 0.5f * k) + pad;
        var dpi = Math.Clamp(packet.RenderScaling, 0.5f, 2.5f);
        dpi = Math.Min(dpi, OffscreenSurfacePool.MaxSurfaceDimensionPx / Math.Max(1f, 2f * Math.Max(halfW, halfH)));
        var velocity = new SKPoint(0f, speedDip * dpi);
        if (context.Shaders.ShouldBypassMotionBlur(context.IsGpuBackend, packet.ReducedMotion, velocity, DepartShutter, dpi, out _, allowCpu))
        {
            return false;
        }

        var physW = Math.Max(1, (int)MathF.Ceiling(2f * halfW * dpi));
        var physH = Math.Max(1, (int)MathF.Ceiling(2f * halfH * dpi));
        var layer = context.SurfacePool.RentSurface(OffscreenSurfaceSlot.MotionBlur, context.GrContext, physW, physH);
        layer.Canvas.Clear(SKColors.Transparent);
        var save = layer.Canvas.Save();
        try
        {
            layer.Canvas.Scale(dpi);
            DrawWord(layer.Canvas, in context, shaped, word, halfW, halfH, k, alpha, 1f, 0f, overlay: false);
        }
        finally
        {
            layer.Canvas.RestoreToCount(save);
        }

        context.Shaders.ApplyDirectionalMotionBlur(context.Canvas, layer, new SKRect(x - halfW, y - halfH, x + halfW, y + halfH),
            physW, physH, dpi, velocity, DepartShutter, context.IsGpuBackend, packet.ReducedMotion, allowCpu);
        return true;
    }

    private static byte ToByte(float alpha) => (byte)Math.Clamp(MathF.Round(alpha * 255f), 0f, 255f);

    private void DisposeShaders()
    {
        _auraShader?.Dispose();
        _horizonShader?.Dispose();
        _coneShader?.Dispose();
        _edgeShader?.Dispose();
        _baseShader?.Dispose();
        _fallbackCoverShader?.Dispose();
        _vignetteShader?.Dispose();
        _auraShader = _horizonShader = _coneShader = _edgeShader = _baseShader = _fallbackCoverShader = _vignetteShader = null;
    }

    private void DisposeStage()
    {
        DisposeShaders();
        _cover?.Dispose();
        _cover = null;
        foreach (var paint in (ReadOnlySpan<SKPaint>)[_fill, _softFill, _text, _bloom, _shadow, _stroke, _beam, _image])
        {
            paint.Dispose();
        }

        _bloomBlur.Dispose();
        _shadowBlur.Dispose();
        _unitSoftBlur.Dispose();
        _cardShadowBlur.Dispose();
        _beamBlur.Dispose();
        foreach (var blur in _fogBlurs)
        {
            blur.Dispose();
        }

        _cone.Dispose();
        _perimeter.Dispose();
        _segment.Dispose();
        _measure.Dispose();
        _cardRect.Dispose();
    }
}
