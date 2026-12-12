using System.Collections.Immutable;
using LyricPulse.Core.Models;
using LyricPulse.Rendering.Color;
using LyricPulse.Rendering.Fonts;
using LyricPulse.Rendering.Host;
using LyricPulse.Rendering.Legibility;
using LyricPulse.Rendering.Shaders;
using SkiaSharp;

namespace LyricPulse.Rendering.Styles;

/// <summary>
/// Style #12 — Dome Grid: a continuous world-space coordinate grid over a glowing radial spotlight with dark
/// vignette borders, seen through a convex dome optic. Each lyric line becomes a staggered 2D phrase cluster
/// (bold Jost, varied scales, ±6° tilts, tight drop shadows, three dark inks). A damped-spring whip-pan camera
/// snaps word to word, pulls back to frame the finished phrase, then sweeps across open grid space to the next
/// one, with <c>DirectionalMotionBlur13.sksl</c> streaking along the camera's screen velocity and
/// <c>EllipticalBulge.sksl</c> curving grid and text together.
/// <para>
/// All canvas transforms are strictly affine: the dome is applied geometrically (grid polylines + per-word lens
/// Jacobian) in C#. DesktopOverlay draws haloed light-ink words only, keeps all four corners at alpha 0, and
/// Reduced Motion snaps the camera to a static phrase overview with no pops or blur.
/// </para>
/// <para>
/// On the Stage, tracks with album art swap the spotlight for the living cover (<see cref="DomeGridLivingArt"/>):
/// the blurred cover itself is the stage, its palette comes from <see cref="DomeGridPalette.FromCover"/> (light inks
/// on dark covers, dark inks on bright ones, a legibility pool solved per cover), and covers cross-fade on track
/// changes. The demo and tracks without art keep the reference spotlight.
/// </para>
/// <para>
/// Constructed with <c>withVisuals: true</c> it becomes Style #13 Dome Grid Visual: each phrase also gets at most
/// one die-cut animated sticker (semantic word visual) and one hand-drawn ink graphic (swoosh, burst, sparkles or
/// scribble) planned by <see cref="DomeGridDecorations"/>, placed on the grid so they bend with the dome.
/// </para>
/// </summary>
public sealed class DomeGridStyleRenderer : IKineticStyleRenderer, IStageCompositeStyle
{
    public const float ShutterFactor = 0.5f;
    public const float BulgeStrength = 0.26f;
    public const float BulgePower = 1.9f;
    public const float FontSizeMultiplier = 0.62f;
    public const float PopOmega = 24f;
    public const float PopZeta = 0.52f;
    public const float PopStartScale = 0.04f;
    public const float OverviewHoldProgress = 0.55f;

    /// <summary>Reference grid: one cell ≈ one body-word height.</summary>
    public const float GridLineSpacingEm = 1.0f;

    private const int GridSamplesPerLine = 36;
    private const int MaxGridLinesPerAxis = 72;

    private readonly DomeGridCamera _camera = new();
    private readonly bool _withVisuals;
    private readonly ReactiveVisualIconRenderer? _icons;
    private readonly SKPaint _inkStrokePaint = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
    private readonly SKPath _fxPath = new();
    private readonly SKPaint _artPaint = new() { IsAntialias = true };
    private readonly SKPaint _layerPaint = new();
    private readonly SKColor[] _poolColors = new SKColor[4];
    private SKImage? _artStage;
    private DomeGridPalette? _coverPalette;
    private string? _artHash;
    private int _artLength;
    private SKImage? _fadeFromArt;
    private float _fadeProgress = 1f;
    private float _artPhase;
    private bool _hasDrawnBackdrop;
    private ImmutableArray<ImmutableArray<DomeDecoration>> _decorations = ImmutableArray<ImmutableArray<DomeDecoration>>.Empty;
    private readonly SKPaint _gridPaint = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
    private readonly SKPaint _fillPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _shadowPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPath _gridPath = new();
    private readonly SKColor[] _spotColors = new SKColor[6];
    private readonly float[] _spotStops = [0f, DomeGridPalette.TextZoneStop, 0.62f, 0.80f, 0.93f, 1f];
    private readonly SKColor[] _vignetteColors = new SKColor[4];
    private readonly float[] _vignetteStops = [0f, 0.58f, 0.86f, 1f];

    private DomeGridLayout? _layout;
    private LyricsDocument? _layoutDocument;
    private float _layoutEm;
    private LyricFontId _layoutFont = LyricFontId.Jost;
    private bool _layoutProvisional;
    private FontAssetRegistry? _measureFonts;

    private AlbumAccentPalette? _paletteSource;
    private bool _paletteSourceIsDemo;
    private DomeGridPalette _palette = DomeGridPalette.Reference;

    private bool _cameraInitialized;
    private int _focusLineIndex = -1;
    private bool _disposed;

    public DomeGridStyleRenderer(bool withVisuals = false)
    {
        _withVisuals = withVisuals;
        _icons = withVisuals ? new ReactiveVisualIconRenderer() : null;
    }

    internal bool AllowCpuShadersForTesting { get; set; }

    public OverlayStyleId StyleId => _withVisuals ? OverlayStyleId.DomeGridVisual : OverlayStyleId.DomeGrid;

    /// <summary>Planned decorations per line index (empty unless this is Dome Grid Visual).</summary>
    internal ImmutableArray<DomeDecoration> GetDecorations(int lineIndex) =>
        lineIndex >= 0 && lineIndex < _decorations.Length ? _decorations[lineIndex] : ImmutableArray<DomeDecoration>.Empty;

    internal DomeGridCamera Camera => _camera;

    public void ResetState()
    {
        _cameraInitialized = false;
        _focusLineIndex = -1;
        _camera.SnapTo(SKPoint.Empty, 1f, 0f);

        // Style switches, track changes and seeks start clean: the next cover appears without a cross-fade.
        _hasDrawnBackdrop = false;
        FinishBackdropFade();
    }

    public bool Advance(in FrameRenderPacket packet, in LifecycleFrameState lifecycle)
    {
        var layout = EnsureLayout(packet, _measureFonts);
        var slice = StyleLayoutHelper.ResolveSlice(packet);
        var (target, zoom, tilt, closingReturn) = ResolveCameraTarget(packet, slice, layout);
        var dt = LayoutMath.Clamp(packet.DeltaSeconds, 0f, 0.1f);

        if (packet.ReducedMotion || !_cameraInitialized)
        {
            _camera.SnapTo(target, zoom, tilt);
            _cameraInitialized = true;
        }
        else
        {
            _camera.SetTarget(target, zoom, tilt);
            if (closingReturn)
            {
                // Song-end trip home: eased glide at the framing the lens already carries, instead of the
                // snappy whip the camera uses between phrases.
                _camera.BeginClosingPan();
            }

            _camera.Step(dt);
        }

        var backdropAnimating = AdvanceBackdrop(packet, dt);
        if (packet.ReducedMotion)
        {
            return false;
        }

        return !_camera.IsAtRest ||
               backdropAnimating ||
               IsAnyWordPopping(ActiveLyricSliceView.From(slice), layout, _withVisuals ? 1.0f : 0.55f);
    }

    /// <summary>
    /// Living-cover phase (advances only while music plays on a stage, so a paused cover holds still and resumes
    /// without a jump) and the track-change cross-fade. True while either needs another frame.
    /// </summary>
    private bool AdvanceBackdrop(FrameRenderPacket packet, float dt)
    {
        var fading = _fadeProgress < 1f;
        if (fading)
        {
            _fadeProgress = packet.ReducedMotion ? 1f : MathF.Min(1f, _fadeProgress + (dt / BackdropFadeSeconds));
            if (_fadeProgress >= 1f)
            {
                FinishBackdropFade();
            }
        }

        var living = _artStage is not null &&
                     !packet.ReducedMotion &&
                     packet.ShouldDrawStageBackdrop &&
                     (packet.PlaybackSnapshot?.IsPlaying ?? false);
        if (living)
        {
            _artPhase += dt * DomeGridLivingArt.PhaseSpeed;
        }

        return living || fading;
    }

    public void Render(in StyleRenderContext context, in LifecycleFrameState lifecycle)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        PrepareForRender(in context);

        var packet = context.Packet;
        var palette = ResolvePalette(packet).ToDesktopVariant();
        DrawComposite(in context, palette, drawGrid: false, drawWords: true, wordOpacity: 1f, desktopHalo: true);
        DrawSubline(in context);
    }

    void IStageCompositeStyle.RenderStageBackdrop(in StyleRenderContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var packet = context.Packet;
        var canvas = context.Canvas;
        var w = packet.ViewportWidthDip;
        var h = packet.ViewportHeightDip;
        var beat = packet.ReducedMotion ? 0f : LayoutMath.Clamp(packet.EffectiveAudioMetrics.BeatPulse, 0f, 1f);
        var phase = packet.ReducedMotion ? 0f : _artPhase;
        var fullQuality = context.IsGpuBackend || context.AllowCpuShaders || AllowCpuShadersForTesting;

        EnsureAlbumArtCached(packet.PlaybackSnapshot?.AlbumArt, packet.ReducedMotion);
        if (_artStage is not null && _coverPalette is { } cover)
        {
            DomeGridLivingArt.Draw(canvas, _artStage, w, h, phase, beat, fullQuality, _artPaint);
            DrawBackdropFade(canvas, packet, w, h, phase, beat, fullQuality);
            DrawPool(canvas, cover, w, h, beat);
        }
        else
        {
            DrawSpotlight(canvas, ResolvePalette(packet), w, h, beat, alpha: 255);
            DrawBackdropFade(canvas, packet, w, h, phase, beat, fullQuality);
        }

        _hasDrawnBackdrop = true;
    }

    /// <summary>Cross-fade between covers, and to or from the plain spotlight, on track changes.</summary>
    internal const float BackdropFadeSeconds = 0.6f;

    internal bool HasAlbumArtTexture => _artStage is not null;

    /// <summary>Palette measured from the current cover (null without art or when the cover failed to decode).</summary>
    internal DomeGridPalette? CoverPalette => _coverPalette;

    private void DrawSpotlight(SKCanvas canvas, DomeGridPalette palette, float w, float h, float beat, byte alpha)
    {
        var core = ToSk(palette.SpotlightCore);
        _spotColors[0] = beat > 0.01f ? Lighten(core, 0.10f * beat) : core;
        _spotColors[1] = ToSk(palette.SpotlightTextZone);
        _spotColors[2] = ToSk(palette.SpotlightMid);
        _spotColors[3] = ToSk(palette.SpotlightEdge);
        _spotColors[4] = Mix(ToSk(palette.SpotlightEdge), ToSk(palette.Vignette), 0.6f);
        _spotColors[5] = ToSk(palette.Vignette);

        var center = new SKPoint(w * 0.5f, h * 0.48f);
        var radius = 0.5f * MathF.Sqrt((w * w) + (h * h)) * (1f + (0.04f * beat));
        using var shader = SKShader.CreateRadialGradient(center, MathF.Max(radius, 1f), _spotColors, _spotStops, SKShaderTileMode.Clamp);
        _fillPaint.Shader = shader;
        _fillPaint.Color = SKColors.White.WithAlpha(alpha);
        try
        {
            canvas.DrawRect(new SKRect(0f, 0f, w, h), _fillPaint);
        }
        finally
        {
            _fillPaint.Shader = null;
        }
    }

    /// <summary>
    /// Legibility pool over the living cover: a broad light spotlight under dark inks (it flares on the beat, which
    /// only ever adds contrast) or a deep shade of the cover's key hue under light inks. Its strength is the one
    /// <see cref="DomeGridPalette.FromCover"/> solved for this cover.
    /// </summary>
    private void DrawPool(SKCanvas canvas, DomeGridPalette palette, float w, float h, float beat)
    {
        var alpha = palette.LightInks ? palette.PoolAlpha : MathF.Min(1f, palette.PoolAlpha + (0.08f * beat));
        var weights = DomeGridPalette.PoolWeights(palette.LightInks);
        var tint = ToSk(palette.PoolColor);
        for (var i = 0; i < _poolColors.Length; i++)
        {
            _poolColors[i] = tint.WithAlpha((byte)MathF.Round(255f * LayoutMath.Clamp(alpha * weights[i], 0f, 1f)));
        }

        var center = new SKPoint(w * 0.5f, h * 0.48f);
        var radius = MathF.Max(1f, 0.5f * MathF.Sqrt((w * w) + (h * h)));
        using var shader = SKShader.CreateRadialGradient(
            center,
            radius,
            _poolColors,
            DomeGridPalette.PoolStops(palette.LightInks),
            SKShaderTileMode.Clamp);
        _fillPaint.Shader = shader;
        _fillPaint.Color = SKColors.White;
        try
        {
            canvas.DrawRect(new SKRect(0f, 0f, w, h), _fillPaint);
        }
        finally
        {
            _fillPaint.Shader = null;
        }
    }

    /// <summary>The outgoing backdrop (previous cover, or the spotlight) eases out over the incoming one.</summary>
    private void DrawBackdropFade(SKCanvas canvas, FrameRenderPacket packet, float w, float h, float phase, float beat, bool fullQuality)
    {
        if (_fadeProgress >= 1f)
        {
            return;
        }

        var t = LayoutMath.Clamp(_fadeProgress, 0f, 1f);
        var alpha = (byte)MathF.Round(255f * (1f - (t * t * (3f - (2f * t)))));
        if (alpha == 0)
        {
            return;
        }

        if (_fadeFromArt is not null)
        {
            _layerPaint.Color = SKColors.White.WithAlpha(alpha);
            var save = canvas.SaveLayer(_layerPaint);
            try
            {
                DomeGridLivingArt.Draw(canvas, _fadeFromArt, w, h, phase, beat, fullQuality, _artPaint);
            }
            finally
            {
                canvas.RestoreToCount(save);
            }
        }
        else if (_artStage is not null)
        {
            DrawSpotlight(canvas, ResolvePalette(packet), w, h, beat, alpha);
        }
    }

    /// <summary>
    /// Decodes, bakes and measures each new cover once. A cover that fails to decode is remembered by its hash, so it
    /// is not retried every frame; the stage keeps the spotlight for it.
    /// </summary>
    private void EnsureAlbumArtCached(AlbumArtPayload? art, bool reducedMotion)
    {
        var hasArt = art is not null && !art.ImageBytes.IsEmpty;
        var unchanged = hasArt
            ? string.Equals(_artHash, art!.Sha256Hash, StringComparison.Ordinal) && _artLength == art.ImageBytes.Length
            : _artHash is null;
        if (unchanged)
        {
            return;
        }

        var previous = _artStage;
        _artStage = null;
        _coverPalette = null;
        _artHash = hasArt ? art!.Sha256Hash : null;
        _artLength = hasArt ? art!.ImageBytes.Length : 0;
        if (hasArt)
        {
            (_artStage, _coverPalette) = BuildCoverStage(art!);
        }

        // Hand the outgoing cover to the cross-fade (none before the first frame or under Reduced Motion).
        FinishBackdropFade();
        if (_hasDrawnBackdrop && !reducedMotion && (previous is not null || _artStage is not null))
        {
            _fadeFromArt = previous;
            _fadeProgress = 0f;
        }
        else
        {
            previous?.Dispose();
        }
    }

    private static (SKImage? Stage, DomeGridPalette? Palette) BuildCoverStage(AlbumArtPayload art)
    {
        SKImage? cover = null;
        SKImage? blurred = null;
        SKImage? stage = null;
        try
        {
            // Small, heavily blurred texture: bilinear upscaling stays smooth and costs almost nothing.
            (cover, blurred) = SkiaAlbumColorExtractor.DecodeGlassStageTextures(art.ImageBytes.Span, coverDimension: 96, backdropDimension: 128);
            stage = blurred is null ? null : DomeGridLivingArt.Bake(blurred);
            if (stage is null)
            {
                return (null, null);
            }

            var built = (stage, DomeGridLivingArt.Analyze(stage));
            stage = null;
            return built;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OutOfMemoryException)
        {
            return (null, null);
        }
        finally
        {
            cover?.Dispose();
            blurred?.Dispose();
            stage?.Dispose();
        }
    }

    private void FinishBackdropFade()
    {
        _fadeFromArt?.Dispose();
        _fadeFromArt = null;
        _fadeProgress = 1f;
    }

    private void DisposeAlbumArt()
    {
        FinishBackdropFade();
        _artStage?.Dispose();
        _artStage = null;
        _coverPalette = null;
        _artHash = null;
        _artLength = 0;
    }

    void IStageCompositeStyle.RenderStageForeground(in StyleRenderContext context, in LifecycleFrameState lifecycle)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        PrepareForRender(in context);

        var palette = _coverPalette ?? ResolvePalette(context.Packet);
        DrawComposite(
            in context,
            palette,
            drawGrid: true,
            drawWords: lifecycle.ShouldRenderLyrics,
            wordOpacity: LayoutMath.Clamp(lifecycle.ContentOpacity, 0f, 1f),
            desktopHalo: false);
        DrawVignette(in context, palette);
        if (lifecycle.ShouldRenderLyrics)
        {
            DrawSubline(in context);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gridPaint.Dispose();
        _fillPaint.Dispose();
        _shadowPaint.Dispose();
        _gridPath.Dispose();
        _inkStrokePaint.Dispose();
        _fxPath.Dispose();
        _icons?.Dispose();
        _artPaint.Dispose();
        _layerPaint.Dispose();
        DisposeAlbumArt();
    }

    // ------------------------------------------------------------------ camera direction

    private (SKPoint Target, float Zoom, float Tilt, bool ClosingReturn) ResolveCameraTarget(
        FrameRenderPacket packet, ActiveLyricSliceView slice, DomeGridLayout layout)
    {
        var w = MathF.Max(packet.ViewportWidthDip, 1f);
        var h = MathF.Max(packet.ViewportHeightDip, 1f);

        var lineIndex = slice.LineIndex >= 0 ? slice.LineIndex : Math.Max(_focusLineIndex, 0);
        var phrase = layout.GetPhrase(lineIndex);
        if (phrase is null || phrase.Words.IsEmpty)
        {
            phrase = layout.GetPhrase(_focusLineIndex);
        }

        if (phrase is null || phrase.Words.IsEmpty)
        {
            return (_camera.TargetPosition, _camera.TargetZoom, 0f, false);
        }

        _focusLineIndex = phrase.LineIndex;

        (SKPoint Target, float Zoom, float Tilt) PhraseFraming(DomePhrase p)
        {
            // Wide phrase framing, never below 0.35 — bounded sheet phrases are all the same sheet
            // away from the top, so the pull-back between phrases stays a modest reframe, not a
            // recede into the distance.
            var tilt = ((((StyleLayoutHelper.DeterministicHash(p.LineIndex, "dome-camera") >> 4) & 0xFF) / 255f) - 0.5f) * 5f;
            var zoom = LayoutMath.Clamp(
                MathF.Min((w * 0.78f) / MathF.Max(p.Bounds.Width, 1f), (h * 0.66f) / MathF.Max(p.Bounds.Height, 1f)),
                0.35f,
                2.4f);
            return (new SKPoint(p.Bounds.MidX, p.Bounds.MidY), zoom, tilt);
        }

        var overview = PhraseFraming(phrase);

        float CloseZoom(DomeWord word) => LayoutMath.Clamp(
            MathF.Min((w * 0.56f) / MathF.Max(word.Width, 1f), (h * 0.30f) / MathF.Max(word.Height, 1f)),
            overview.Zoom * 1.15f,
            DomeGridCamera.MaxZoom);

        // Song end: as the final phrase's last word settles — and for the whole post-song outro — the camera
        // glides back to the top of the phrase sheet, keeping the close framing it already holds. The ending is
        // one eased pan away from the last word, not a hold, a recede to the wide overview and a whip home.
        var lastWordSettling = slice.WordIndex >= phrase.Words.Length - 1 &&
                               (slice.WordProgress >= OverviewHoldProgress || slice.LineProgress >= 0.999);
        if (slice.NextLineIndex < 0 &&
            phrase.LineIndex >= layout.Phrases.Length - 1 &&
            (slice.LineIndex < 0 || lastWordSettling) &&
            layout.GetPhrase(0) is { Words: { Length: > 0 } } topPhrase)
        {
            var home = PhraseFraming(topPhrase);
            return (home.Target, CloseZoom(phrase.Words[^1]), home.Tilt, true);
        }

        if (packet.ReducedMotion || slice.LineIndex < 0 || slice.WordIndex < 0 || slice.IsInGap)
        {
            return (overview.Target, overview.Zoom, overview.Tilt, false);
        }

        var wordIndex = LayoutMath.Clamp(slice.WordIndex, 0, phrase.Words.Length - 1);
        var isLast = wordIndex >= phrase.Words.Length - 1;
        if (isLast && (slice.WordProgress >= OverviewHoldProgress || slice.LineProgress >= 0.999))
        {
            return (overview.Target, overview.Zoom, overview.Tilt, false);
        }

        return (phrase.Words[wordIndex].Center, CloseZoom(phrase.Words[wordIndex]), phrase.Words[wordIndex].TiltDegrees * 0.35f, false);
    }

    private static bool IsAnyWordPopping(ActiveLyricSliceView slice, DomeGridLayout layout, float window)
    {
        if (slice.LineIndex < 0 || layout.GetPhrase(slice.LineIndex) is not { } phrase || slice.Line is null)
        {
            return false;
        }

        foreach (var word in phrase.Words)
        {
            if (word.WordIndex >= slice.Line.Words.Length)
            {
                continue;
            }

            var age = WordAgeSeconds(slice, slice.Line, word.WordIndex);
            if (age >= 0f && age < window)
            {
                return true;
            }
        }

        return false;
    }

    // ------------------------------------------------------------------ composition

    private void DrawComposite(
        in StyleRenderContext context,
        DomeGridPalette palette,
        bool drawGrid,
        bool drawWords,
        float wordOpacity,
        bool desktopHalo)
    {
        var packet = context.Packet;
        var w = packet.ViewportWidthDip;
        var h = packet.ViewportHeightDip;
        if (w < 2f || h < 2f || _layout is null)
        {
            return;
        }

        var allowCpuShaders = context.AllowCpuShaders || AllowCpuShadersForTesting;
        var useShaders = (context.ShadersEnabled || allowCpuShaders) &&
                         !packet.ReducedMotion &&
                         context.Shaders.IsBulgeReady;

        if (!useShaders)
        {
            var save = context.Canvas.Save();
            try
            {
                if (packet.SurfaceMode is StageRenderSurfaceMode.DesktopOverlay or StageRenderSurfaceMode.ObsBroadcast)
                {
                    // Guarantee the 4-corner alpha == 0 contract without a shader feather.
                    var inset = new SKRect(2f, 2f, w - 2f, h - 2f);
                    context.Canvas.ClipRoundRect(new SKRoundRect(inset, MathF.Min(w, h) * 0.08f), SKClipOperation.Intersect, antialias: true);
                }

                DrawScene(context.Canvas, in context, palette, drawGrid, drawWords, wordOpacity, desktopHalo);
            }
            finally
            {
                context.Canvas.RestoreToCount(save);
            }

            return;
        }

        var dpi = packet.RenderScaling;
        var effectiveDpi = MathF.Max(0.25f, MathF.Min(dpi, OffscreenSurfacePool.MaxSurfaceDimensionPx / MathF.Max(MathF.Max(w, h), 1f)));
        var physW = LayoutMath.Clamp((int)MathF.Ceiling(w * effectiveDpi), 64, OffscreenSurfacePool.MaxSurfaceDimensionPx);
        var physH = LayoutMath.Clamp((int)MathF.Ceiling(h * effectiveDpi), 64, OffscreenSurfacePool.MaxSurfaceDimensionPx);
        var destRect = new SKRect(0f, 0f, w, h);

        var sceneSurface = context.SurfacePool.RentSurface(OffscreenSurfaceSlot.Bulge, context.GrContext, physW, physH);
        var sceneCanvas = sceneSurface.Canvas;
        sceneCanvas.Clear(SKColors.Transparent);
        var sceneSave = sceneCanvas.Save();
        try
        {
            sceneCanvas.Scale(effectiveDpi, effectiveDpi);
            DrawScene(sceneCanvas, in context, palette, drawGrid, drawWords, wordOpacity, desktopHalo);
        }
        finally
        {
            sceneCanvas.RestoreToCount(sceneSave);
        }

        var velocityPx = new SKPoint(_camera.ScreenVelocityDip.X * effectiveDpi, _camera.ScreenVelocityDip.Y * effectiveDpi);
        var source = sceneSurface;
        if (!context.Shaders.ShouldBypassMotionBlur(
                context.IsGpuBackend,
                packet.ReducedMotion,
                velocityPx,
                ShutterFactor,
                effectiveDpi,
                out _,
                allowCpuShaders))
        {
            var blurSurface = context.SurfacePool.RentSurface(OffscreenSurfaceSlot.MotionBlur, context.GrContext, physW, physH);
            blurSurface.Canvas.Clear(SKColors.Transparent);
            var blurSave = blurSurface.Canvas.Save();
            try
            {
                blurSurface.Canvas.Scale(effectiveDpi, effectiveDpi);
                context.Shaders.ApplyDirectionalMotionBlur(
                    blurSurface.Canvas,
                    sceneSurface,
                    destRect,
                    physW,
                    physH,
                    effectiveDpi,
                    velocityPx,
                    ShutterFactor,
                    context.IsGpuBackend,
                    packet.ReducedMotion,
                    allowCpuShaders);
            }
            finally
            {
                blurSurface.Canvas.RestoreToCount(blurSave);
            }

            source = blurSurface;
        }

        context.Shaders.ApplyEllipticalBulge(
            context.Canvas,
            source,
            destRect,
            physW,
            physH,
            effectiveDpi,
            BulgeStrength,
            BulgePower,
            context.IsGpuBackend,
            packet.ReducedMotion,
            allowCpuShaders);
    }

    private void DrawScene(
        SKCanvas canvas,
        in StyleRenderContext context,
        DomeGridPalette palette,
        bool drawGrid,
        bool drawWords,
        float wordOpacity,
        bool desktopHalo)
    {
        var packet = context.Packet;
        var w = packet.ViewportWidthDip;
        var h = packet.ViewportHeightDip;
        var view = _camera.WorldToView(w, h);
        var lens = new DomeLens(w, h);
        var zoom = _camera.EffectiveZoom(w, h);

        if (drawGrid && _layout is not null)
        {
            DrawGrid(canvas, packet, palette, view, lens, zoom, _layout.EmSize * GridLineSpacingEm);
        }

        if (!drawWords || wordOpacity <= 0.004f || _layout is null)
        {
            return;
        }

        var slice = ActiveLyricSliceView.From(StyleLayoutHelper.ResolveSlice(packet));
        var document = _layoutDocument;
        if (document is null)
        {
            return;
        }

        // With no active line (intro, between lines, outro) only lines that were already sung may show:
        // everything before the upcoming line. The camera may already be parked on the upcoming phrase,
        // but its words stay hidden until their own timestamps pop them in.
        var currentLine = slice.LineIndex >= 0
            ? slice.LineIndex
            : (slice.NextLineIndex >= 0 ? slice.NextLineIndex - 1 : document.Lines.Length - 1);
        if (currentLine < 0)
        {
            return;
        }

        // Previous phrase stays painted on the grid while the camera whips away from it.
        for (var lineIndex = Math.Max(0, currentLine - 1); lineIndex <= currentLine; lineIndex++)
        {
            if (_layout.GetPhrase(lineIndex) is not { } phrase || lineIndex >= document.Lines.Length)
            {
                continue;
            }

            var line = document.Lines[lineIndex];
            var isPastLine = lineIndex < currentLine || slice.LineIndex < 0;
            foreach (var word in phrase.Words)
            {
                if (word.WordIndex >= line.Words.Length)
                {
                    continue;
                }

                var age = isPastLine ? float.PositiveInfinity : WordAgeSeconds(slice, line, word.WordIndex);
                var (pop, alpha) = ResolveWordReveal(packet.ReducedMotion, age);
                if (alpha <= 0.004f)
                {
                    continue;
                }

                DrawWord(canvas, in context, palette, view, lens, zoom, word, pop, alpha * wordOpacity, desktopHalo);
            }

            if (_withVisuals)
            {
                foreach (var decoration in GetDecorations(lineIndex))
                {
                    if (decoration.WordIndex >= line.Words.Length)
                    {
                        continue;
                    }

                    var age = isPastLine ? float.PositiveInfinity : WordAgeSeconds(slice, line, decoration.WordIndex);
                    DrawDecoration(canvas, in context, palette, view, lens, zoom, decoration, age, wordOpacity, desktopHalo);
                }
            }
        }
    }

    /// <summary>
    /// Seconds since <paramref name="wordIndex"/> was sung, derived from the active slice (active word progress
    /// plus timestamp deltas) rather than the raw clock, so seeks, offset nudges and sampled frames stay consistent.
    /// Negative while the word is still upcoming.
    /// </summary>
    private static float WordAgeSeconds(ActiveLyricSliceView slice, LyricLine line, int wordIndex)
    {
        if (slice.WordIndex < 0 || slice.WordIndex >= line.Words.Length || wordIndex > slice.WordIndex)
        {
            return -1f;
        }

        var active = line.Words[slice.WordIndex];
        var activeDuration = Math.Max(0.0, (active.EndTime - active.StartTime).TotalSeconds);
        var activeAge = LayoutMath.Clamp(slice.WordProgress, 0.0, 1.0) * Math.Max(activeDuration, 0.08);
        var lead = (active.StartTime - line.Words[wordIndex].StartTime).TotalSeconds;
        return (float)(activeAge + Math.Max(0.0, lead));
    }

    private static (float Pop, float Alpha) ResolveWordReveal(bool reducedMotion, float age)
    {
        if (float.IsPositiveInfinity(age))
        {
            return (1f, 1f);
        }

        if (age < 0f)
        {
            return (0f, 0f);
        }

        if (reducedMotion)
        {
            return (1f, 1f);
        }

        // Analytic underdamped step response: deterministic and seek-safe (no per-word state).
        var zw = PopZeta * PopOmega;
        var wd = PopOmega * MathF.Sqrt(1f - (PopZeta * PopZeta));
        var (sin, cos) = MathF.SinCos(wd * age);
        var response = 1f - (MathF.Exp(-zw * age) * (cos + ((zw / wd) * sin)));
        var pop = PopStartScale + ((1f - PopStartScale) * response);
        var alpha = LayoutMath.Clamp(age / 0.07f, 0f, 1f);
        return (MathF.Max(pop, PopStartScale), alpha);
    }

    private void DrawWord(
        SKCanvas canvas,
        in StyleRenderContext context,
        DomeGridPalette palette,
        SKMatrix view,
        DomeLens lens,
        float zoom,
        DomeWord word,
        float pop,
        float alpha,
        bool desktopHalo)
    {
        var packet = context.Packet;
        var em = _layout?.EmSize ?? 48f;
        var fontSize = em * word.Scale;
        var font = context.Fonts.GetOrCreateFont(packet.ActiveFontId, fontSize, enforceMinOverlayFloor: false);
        var fontScale = fontSize / MathF.Max(font.Size, 1f);

        var viewPoint = view.MapPoint(word.Center);
        var local = lens.LocalAffine(viewPoint);
        local = local.PreConcat(SKMatrix.CreateRotationDegrees(-_camera.TiltDegrees));
        local = local.PreConcat(SKMatrix.CreateScale(zoom * pop * fontScale, zoom * pop * fontScale));
        local = local.PreConcat(SKMatrix.CreateRotationDegrees(word.TiltDegrees));

        // Cull words far outside the viewport (bounding radius in displayed DIP).
        var displayed = new SKPoint(local.TransX, local.TransY);
        var radius = MathF.Max(word.Width, word.Height) * zoom * 0.75f;
        if (displayed.X + radius < -40f || displayed.X - radius > packet.ViewportWidthDip + 40f ||
            displayed.Y + radius < -40f || displayed.Y - radius > packet.ViewportHeightDip + 40f)
        {
            return;
        }

        var metrics = font.Metrics;
        var baseline = -(metrics.Ascent + metrics.Descent) * 0.5f;
        var ink = palette.GetInk(word.InkIndex);
        var save = canvas.Save();
        try
        {
            canvas.Concat(in local);

            if (!desktopHalo)
            {
                // Tight drop shadow (reference: short, soft, slightly below-right); deeper under light inks.
                using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(0.6f, font.Size * 0.028f));
                _shadowPaint.MaskFilter = blur;
                _shadowPaint.Color = ToSk(palette.Shadow).WithAlpha((byte)LayoutMath.Clamp(alpha * palette.ShadowAlpha, 0f, 255f));
                try
                {
                    DrawPlainCentered(canvas, word.DisplayText, font, font.Size * 0.035f, baseline + (font.Size * 0.05f), _shadowPaint);
                }
                finally
                {
                    _shadowPaint.MaskFilter = null;
                }
            }

            context.Legibility.DrawLegibleText(
                canvas,
                word.DisplayText,
                0f,
                baseline,
                SKTextAlign.Center,
                font,
                packet.ActiveFontId,
                ink,
                opacity: alpha,
                includeStrokeHalo: desktopHalo,
                fonts: context.Fonts,
                includeAmbientShadow: desktopHalo);
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }

    // ------------------------------------------------------------------ Dome Grid Visual decorations

    /// <summary>Stickers pop this long after their word so the word lands first.</summary>
    internal const float StickerDelaySeconds = 0.12f;

    /// <summary>Ink graphics finish drawing on within this many seconds of their word.</summary>
    internal const float InkDrawOnSeconds = 0.42f;

    private static ImmutableArray<ImmutableArray<DomeDecoration>> PlanDecorations(DomeGridLayout layout, IReadOnlyList<LyricLine> lines)
    {
        var builder = ImmutableArray.CreateBuilder<ImmutableArray<DomeDecoration>>(layout.Phrases.Length);
        for (var i = 0; i < layout.Phrases.Length; i++)
        {
            builder.Add(i < lines.Count
                ? DomeGridDecorations.Plan(layout.Phrases[i], lines[i], layout.EmSize)
                : ImmutableArray<DomeDecoration>.Empty);
        }

        return builder.MoveToImmutable();
    }

    private void DrawDecoration(
        SKCanvas canvas,
        in StyleRenderContext context,
        DomeGridPalette palette,
        SKMatrix view,
        DomeLens lens,
        float zoom,
        DomeDecoration decoration,
        float wordAge,
        float opacity,
        bool desktopHalo)
    {
        var packet = context.Packet;
        var reduced = packet.ReducedMotion;
        var isSticker = decoration.Kind == DomeDecorationKind.Sticker;
        var age = float.IsPositiveInfinity(wordAge) ? wordAge : wordAge - (isSticker ? StickerDelaySeconds : 0f);
        var (pop, alpha) = ResolveWordReveal(reduced, age);
        alpha *= opacity;
        if (alpha <= 0.004f)
        {
            return;
        }

        var time = reduced ? 0f : (float)packet.RenderTimeSeconds;
        var beat = reduced ? 0f : LayoutMath.Clamp(packet.EffectiveAudioMetrics.BeatPulse, 0f, 1f);
        var seed = (decoration.WordIndex * 1.618f) + decoration.Center.X * 0.013f;

        var tilt = decoration.TiltDegrees;
        var scale = zoom * pop;
        if (isSticker && !reduced)
        {
            tilt += MathF.Sin((time * 2.2f) + seed) * 4f;
            scale *= 1f + (0.08f * beat);
        }

        var viewPoint = view.MapPoint(decoration.Center);
        var local = lens.LocalAffine(viewPoint);
        local = local.PreConcat(SKMatrix.CreateRotationDegrees(-_camera.TiltDegrees));
        local = local.PreConcat(SKMatrix.CreateScale(scale, scale));
        local = local.PreConcat(SKMatrix.CreateRotationDegrees(tilt));

        var reach = MathF.Max(decoration.Bounds.Width, decoration.Bounds.Height) * zoom * 0.75f;
        if (local.TransX + reach < -40f || local.TransX - reach > packet.ViewportWidthDip + 40f ||
            local.TransY + reach < -40f || local.TransY - reach > packet.ViewportHeightDip + 40f)
        {
            return;
        }

        var save = canvas.Save();
        try
        {
            canvas.Concat(in local);
            if (isSticker)
            {
                DrawSticker(canvas, in context, palette, decoration, alpha, age);
                return;
            }

            // Draw-on progress: eased, deterministic from the word's own age (seek-safe).
            var progress = reduced || float.IsPositiveInfinity(age) ? 1f : LayoutMath.Clamp(age / InkDrawOnSeconds, 0f, 1f);
            progress = 1f - MathF.Pow(1f - progress, 3f);
            if (progress <= 0.001f)
            {
                return;
            }

            var ink = ToSk(palette.GetInk(decoration.InkIndex));
            switch (decoration.Kind)
            {
                case DomeDecorationKind.Swoosh:
                    DrawSwoosh(canvas, decoration, ink, alpha, progress, desktopHalo);
                    break;
                case DomeDecorationKind.Burst:
                    DrawBurst(canvas, decoration, ink, alpha, progress, beat, desktopHalo);
                    break;
                case DomeDecorationKind.Sparkles:
                    DrawSparkles(canvas, decoration, ink, alpha, progress, time, desktopHalo);
                    break;
                case DomeDecorationKind.Scribble:
                    DrawScribble(canvas, decoration, ink, alpha, progress, desktopHalo);
                    break;
            }
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }

    private void DrawSticker(SKCanvas canvas, in StyleRenderContext context, DomeGridPalette palette, DomeDecoration decoration, float alpha, float age)
    {
        if (decoration.Visual is null || _icons is null)
        {
            return;
        }

        var radius = decoration.Size * 0.5f;

        // Short soft drop shadow, then the white die-cut backing, then the animated vector icon.
        using (var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(0.6f, radius * 0.09f)))
        {
            _shadowPaint.MaskFilter = blur;
            _shadowPaint.Color = ToSk(palette.Shadow).WithAlpha((byte)LayoutMath.Clamp(alpha * palette.ShadowAlpha * 0.92f, 0f, 255f));
            try
            {
                canvas.DrawCircle(radius * 0.06f, radius * 0.10f, radius, _shadowPaint);
            }
            finally
            {
                _shadowPaint.MaskFilter = null;
            }
        }

        // White die-cut edge around a deep disc in the stage's key hue so the luminous accent icon always pops.
        _fillPaint.Shader = null;
        _fillPaint.Color = new SKColor(0xFF, 0xFF, 0xFF, (byte)LayoutMath.Clamp(alpha * 250f, 0f, 255f));
        canvas.DrawCircle(0f, 0f, radius, _fillPaint);
        _fillPaint.Color = ToSk(palette.StickerDisc).WithAlpha((byte)LayoutMath.Clamp(alpha * 255f, 0f, 255f));
        canvas.DrawCircle(0f, 0f, radius * 0.84f, _fillPaint);

        var isFresh = !float.IsPositiveInfinity(age) && age < 0.6f;
        _icons.DrawVisual(canvas, in context, decoration.Visual, 0f, 0f, decoration.Size * 0.62f, alpha, isFresh);
    }

    private void StrokeInk(SKCanvas canvas, SKPath path, SKColor ink, float alpha, float width, bool desktopHalo)
    {
        if (desktopHalo)
        {
            // Dark halo under light desktop ink keeps graphics legible over any wallpaper.
            _inkStrokePaint.StrokeWidth = width * 1.9f;
            _inkStrokePaint.Color = new SKColor(0x0B, 0x06, 0x1A, (byte)LayoutMath.Clamp(alpha * 150f, 0f, 255f));
            canvas.DrawPath(path, _inkStrokePaint);
        }

        _inkStrokePaint.StrokeWidth = width;
        _inkStrokePaint.Color = ink.WithAlpha((byte)LayoutMath.Clamp(alpha * 255f, 0f, 255f));
        canvas.DrawPath(path, _inkStrokePaint);
    }

    private void DrawSwoosh(SKCanvas canvas, DomeDecoration d, SKColor ink, float alpha, float progress, bool desktopHalo)
    {
        var w = d.WordSize.Width;
        var h = d.WordSize.Height;
        using var full = new SKPath();
        full.MoveTo(-w * 0.50f, h * 0.56f);
        full.CubicTo(-w * 0.18f, h * 0.74f, w * 0.22f, h * 0.70f, w * 0.54f, h * 0.48f);

        _fxPath.Reset();
        using var measure = new SKPathMeasure(full, false);
        measure.GetSegment(0f, measure.Length * progress, _fxPath, true);
        StrokeInk(canvas, _fxPath, ink, alpha, d.Size * 0.42f, desktopHalo);
    }

    private void DrawBurst(SKCanvas canvas, DomeDecoration d, SKColor ink, float alpha, float progress, float beat, bool desktopHalo)
    {
        var w = d.WordSize.Width;
        var h = d.WordSize.Height;
        var origin = new SKPoint(d.Side * ((w * 0.5f) + (d.Size * 0.15f)), -h * 0.42f);
        var length = d.Size * (0.55f + (0.25f * beat)) * progress;
        _fxPath.Reset();
        for (var i = 0; i < 3; i++)
        {
            // Rays fan outward-up from the word's outer top corner.
            var angleDeg = d.Side > 0f ? -65f + (i * 32f) : -115f - (i * 32f);
            var rad = angleDeg * MathF.PI / 180f;
            var dir = new SKPoint(MathF.Cos(rad), MathF.Sin(rad));
            var start = d.Size * 0.22f;
            _fxPath.MoveTo(origin.X + (dir.X * start), origin.Y + (dir.Y * start));
            _fxPath.LineTo(origin.X + (dir.X * (start + length)), origin.Y + (dir.Y * (start + length)));
        }

        StrokeInk(canvas, _fxPath, ink, alpha, d.Size * 0.16f, desktopHalo);
    }

    private void DrawSparkles(SKCanvas canvas, DomeDecoration d, SKColor ink, float alpha, float progress, float time, bool desktopHalo)
    {
        var w = d.WordSize.Width;
        var h = d.WordSize.Height;
        Span<(float X, float Y, float S)> stars =
        [
            (d.Side * ((w * 0.5f) + (d.Size * 0.45f)), -h * 0.38f, 1.0f),
            (d.Side * ((w * 0.5f) + (d.Size * 1.05f)), -h * 0.02f, 0.62f),
            (d.Side * ((w * 0.5f) + (d.Size * 0.30f)), h * 0.42f, 0.48f)
        ];

        _fxPath.Reset();
        for (var i = 0; i < stars.Length; i++)
        {
            var twinkle = time == 0f ? 1f : 0.72f + (0.28f * MathF.Sin((time * 3.1f) + (i * 2.1f)));
            var appear = LayoutMath.Clamp((progress * 1.6f) - (i * 0.3f), 0f, 1f);
            var r = d.Size * 0.5f * stars[i].S * twinkle * appear;
            if (r <= 0.05f)
            {
                continue;
            }

            AppendSparkle(_fxPath, stars[i].X, stars[i].Y, r);
        }

        if (desktopHalo)
        {
            _inkStrokePaint.StrokeWidth = d.Size * 0.12f;
            _inkStrokePaint.Color = new SKColor(0x0B, 0x06, 0x1A, (byte)LayoutMath.Clamp(alpha * 150f, 0f, 255f));
            canvas.DrawPath(_fxPath, _inkStrokePaint);
        }

        _fillPaint.Shader = null;
        _fillPaint.Color = ink.WithAlpha((byte)LayoutMath.Clamp(alpha * 255f, 0f, 255f));
        canvas.DrawPath(_fxPath, _fillPaint);
    }

    private static void AppendSparkle(SKPath path, float cx, float cy, float r)
    {
        // Four-point star with concave sides.
        var k = r * 0.22f;
        path.MoveTo(cx, cy - r);
        path.QuadTo(cx + k, cy - k, cx + r, cy);
        path.QuadTo(cx + k, cy + k, cx, cy + r);
        path.QuadTo(cx - k, cy + k, cx - r, cy);
        path.QuadTo(cx - k, cy - k, cx, cy - r);
        path.Close();
    }

    private void DrawScribble(SKCanvas canvas, DomeDecoration d, SKColor ink, float alpha, float progress, bool desktopHalo)
    {
        var rx = (d.WordSize.Width * 0.5f) + (d.Size * 1.6f);
        var ry = (d.WordSize.Height * 0.5f) + (d.Size * 1.2f);
        const int samples = 48;
        const float turns = 1.12f;
        var count = Math.Max(2, (int)MathF.Ceiling(samples * progress));
        _fxPath.Reset();
        for (var i = 0; i <= count; i++)
        {
            var t = MathF.Min(i / (float)samples, progress) * turns;
            var angle = (-0.6f + (t * MathF.Tau)) * d.Side;

            // Slightly spiralling, hand-drawn loop that overshoots its start.
            var wobble = 1f + (0.05f * MathF.Sin(t * 9f)) + (0.06f * t);
            var x = MathF.Cos(angle) * rx * wobble;
            var y = MathF.Sin(angle) * ry * wobble;
            if (i == 0)
            {
                _fxPath.MoveTo(x, y);
            }
            else
            {
                _fxPath.LineTo(x, y);
            }
        }

        StrokeInk(canvas, _fxPath, ink, alpha, d.Size * 0.32f, desktopHalo);
    }

    private static void DrawPlainCentered(SKCanvas canvas, string text, SKFont font, float dx, float baseline, SKPaint paint)
    {
        var width = font.MeasureText(text);
        canvas.DrawText(text, dx - (width * 0.5f), baseline, SKTextAlign.Left, font, paint);
    }

    private void DrawGrid(
        SKCanvas canvas,
        FrameRenderPacket packet,
        DomeGridPalette palette,
        SKMatrix view,
        DomeLens lens,
        float zoom,
        float cell)
    {
        if (!view.TryInvert(out var inverse))
        {
            return;
        }

        var w = packet.ViewportWidthDip;
        var h = packet.ViewportHeightDip;

        // The dome compresses the edges, so sample the world beyond the viewport (lens inverse reach ≈ 1.6×).
        var cx = w * 0.5f;
        var cy = h * 0.5f;
        var reach = 0.85f;
        var corners = new[]
        {
            inverse.MapPoint(new SKPoint(cx - (w * reach), cy - (h * reach))),
            inverse.MapPoint(new SKPoint(cx + (w * reach), cy - (h * reach))),
            inverse.MapPoint(new SKPoint(cx - (w * reach), cy + (h * reach))),
            inverse.MapPoint(new SKPoint(cx + (w * reach), cy + (h * reach)))
        };
        var minX = corners.Min(p => p.X);
        var maxX = corners.Max(p => p.X);
        var minY = corners.Min(p => p.Y);
        var maxY = corners.Max(p => p.Y);

        var spacing = cell;
        while (((maxX - minX) / spacing > MaxGridLinesPerAxis || (maxY - minY) / spacing > MaxGridLinesPerAxis) && spacing < cell * 64f)
        {
            spacing *= 2f;
        }

        var beat = packet.ReducedMotion ? 0f : LayoutMath.Clamp(packet.EffectiveAudioMetrics.BeatPulse, 0f, 1f);
        var gridColor = ToSk(palette.GridLine);
        _gridPaint.Color = gridColor.WithAlpha((byte)LayoutMath.Clamp(palette.GridAlpha * (1f + (0.28f * beat)), 0f, 255f));
        _gridPaint.StrokeWidth = LayoutMath.Clamp(1.25f * MathF.Pow(MathF.Max(zoom, 0.1f), 0.3f), 0.8f, 2.2f) * (packet.IsCompactCard ? 0.8f : 1f);

        _gridPath.Reset();
        var startX = MathF.Floor(minX / spacing) * spacing;
        for (var x = startX; x <= maxX; x += spacing)
        {
            AppendWarpedLine(_gridPath, view, lens, new SKPoint(x, minY), new SKPoint(x, maxY));
        }

        var startY = MathF.Floor(minY / spacing) * spacing;
        for (var y = startY; y <= maxY; y += spacing)
        {
            AppendWarpedLine(_gridPath, view, lens, new SKPoint(minX, y), new SKPoint(maxX, y));
        }

        canvas.DrawPath(_gridPath, _gridPaint);
    }

    private static void AppendWarpedLine(SKPath path, SKMatrix view, DomeLens lens, SKPoint from, SKPoint to)
    {
        for (var i = 0; i <= GridSamplesPerLine; i++)
        {
            var t = i / (float)GridSamplesPerLine;
            var world = new SKPoint(from.X + ((to.X - from.X) * t), from.Y + ((to.Y - from.Y) * t));
            var p = lens.Warp(view.MapPoint(world));
            if (i == 0)
            {
                path.MoveTo(p);
            }
            else
            {
                path.LineTo(p);
            }
        }
    }

    private void DrawVignette(in StyleRenderContext context, DomeGridPalette palette)
    {
        var packet = context.Packet;
        var w = packet.ViewportWidthDip;
        var h = packet.ViewportHeightDip;
        var dark = ToSk(palette.Vignette);
        _vignetteColors[0] = dark.WithAlpha(0);
        _vignetteColors[1] = dark.WithAlpha(0);
        _vignetteColors[2] = dark.WithAlpha(150);
        _vignetteColors[3] = dark.WithAlpha(235);

        var center = new SKPoint(w * 0.5f, h * 0.48f);
        var radius = MathF.Max(1f, 0.5f * MathF.Sqrt((w * w) + (h * h)));
        using var shader = SKShader.CreateRadialGradient(center, radius, _vignetteColors, _vignetteStops, SKShaderTileMode.Clamp);
        _fillPaint.Shader = shader;
        _fillPaint.Color = SKColors.White;
        try
        {
            context.Canvas.DrawRect(new SKRect(0f, 0f, w, h), _fillPaint);
        }
        finally
        {
            _fillPaint.Shader = null;
        }
    }

    private static void DrawSubline(in StyleRenderContext context)
    {
        var packet = context.Packet;
        var slice = StyleLayoutHelper.ResolveSlice(packet);
        var fontSize = StyleLayoutHelper.ResolveStyleFontSize(packet, FontSizeMultiplier);
        StyleLayoutHelper.DrawSecondarySubline(
            in context,
            slice.CurrentLine,
            packet.ViewportWidthDip * 0.5f,
            packet.ViewportHeightDip - Math.Max(18f, fontSize * 0.45f),
            fontSize);
    }

    // ------------------------------------------------------------------ layout + palette caches

    private void PrepareForRender(in StyleRenderContext context)
    {
        _measureFonts = context.Fonts;
        var packet = context.Packet;
        var wasProvisional = _layoutProvisional || _layout is null;
        EnsureLayout(packet, context.Fonts);

        if (wasProvisional && !_layoutProvisional)
        {
            // Real glyph metrics replaced the provisional estimate: re-frame instantly so the first
            // visible frame (and every Reduced Motion frame) is composed against the final layout.
            var slice = ActiveLyricSliceView.From(StyleLayoutHelper.ResolveSlice(packet));
            // Re-framing against the final glyph metrics is not a song-end move: never arm the closing glide here.
            var (target, zoom, tilt, _) = ResolveCameraTarget(packet, slice, _layout!);
            if (packet.ReducedMotion || !_cameraInitialized || _camera.IsAtRest)
            {
                _camera.SnapTo(target, zoom, tilt);
                _cameraInitialized = true;
            }
            else
            {
                _camera.SetTarget(target, zoom, tilt);
            }
        }
    }

    private DomeGridLayout EnsureLayout(FrameRenderPacket packet, FontAssetRegistry? fonts)
    {
        var document = packet.SceneSnapshot.Document ?? packet.PlaybackSnapshot?.Document;
        var em = MathF.Round(StyleLayoutHelper.ResolveStyleFontSize(packet, FontSizeMultiplier) * 0.5f) * 2f;
        var provisional = fonts is null;
        var fontId = packet.ActiveFontId;

        if (_layout is not null &&
            ReferenceEquals(document, _layoutDocument) &&
            MathF.Abs(em - _layoutEm) < 0.5f &&
            fontId == _layoutFont &&
            (_layoutProvisional == provisional || !_layoutProvisional))
        {
            return _layout;
        }

        var lines = document?.Lines ?? [];
        Func<string, float, float> measure = fonts is null
            ? static (text, size) => text.Length * size * 0.58f
            : (text, size) => TextShaperService.MeasureWidth(text, fonts.GetOrCreateFont(fontId, size, enforceMinOverlayFloor: false), fonts);

        if (!ReferenceEquals(document, _layoutDocument))
        {
            _focusLineIndex = -1;
        }

        _layout = DomeGridLayout.Build(lines, em, measure);
        _layoutDocument = document;
        _decorations = _withVisuals ? PlanDecorations(_layout, lines) : ImmutableArray<ImmutableArray<DomeDecoration>>.Empty;
        _layoutEm = em;
        _layoutFont = fontId;
        _layoutProvisional = provisional;

        return _layout;
    }

    private DomeGridPalette ResolvePalette(FrameRenderPacket packet)
    {
        var isDemo = packet.PlaybackSnapshot?.IsDemoMode ?? false;
        if (!ReferenceEquals(packet.Palette, _paletteSource) || isDemo != _paletteSourceIsDemo)
        {
            _palette = DomeGridPalette.Resolve(packet.Palette, isDemo);
            _paletteSource = packet.Palette;
            _paletteSourceIsDemo = isDemo;
        }

        return _palette;
    }

    private (SKPoint, float, float, bool) ResolveCameraTarget(FrameRenderPacket packet, Core.Runtime.ActiveLyricSlice slice, DomeGridLayout layout) =>
        ResolveCameraTarget(packet, ActiveLyricSliceView.From(slice), layout);

    private static SKColor ToSk(RgbColor c) => new(c.R, c.G, c.B, c.A);

    private static SKColor Mix(SKColor a, SKColor b, float t) => new(
        (byte)(a.Red + ((b.Red - a.Red) * t)),
        (byte)(a.Green + ((b.Green - a.Green) * t)),
        (byte)(a.Blue + ((b.Blue - a.Blue) * t)),
        (byte)(a.Alpha + ((b.Alpha - a.Alpha) * t)));

    private static SKColor Lighten(SKColor c, float amount) => Mix(c, SKColors.White, LayoutMath.Clamp(amount, 0f, 1f));

    /// <summary>Flattened view of the parts of <see cref="Core.Runtime.ActiveLyricSlice"/> the camera director needs.</summary>
    private readonly record struct ActiveLyricSliceView(
        int LineIndex,
        int WordIndex,
        LyricLine? Line,
        double WordProgress,
        double LineProgress,
        bool IsInGap,
        int NextLineIndex)
    {
        public static ActiveLyricSliceView From(Core.Runtime.ActiveLyricSlice slice) => new(
            slice.CurrentLine is null ? -1 : slice.ActiveLineIndex,
            slice.ActiveWordIndex,
            slice.CurrentLine,
            slice.WordProgress,
            slice.LineProgress,
            slice.IsInInstrumentalGap,
            slice.NextLine?.Index ?? -1);
    }
}
