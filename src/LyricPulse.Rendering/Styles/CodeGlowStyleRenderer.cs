using System.Collections.Frozen;
using System.Globalization;
using LyricPulse.Core.Models;
using LyricPulse.Core.Runtime;
using LyricPulse.Rendering.Color;
using LyricPulse.Rendering.Fonts;
using LyricPulse.Rendering.Host;
using LyricPulse.Rendering.Legibility;
using LyricPulse.Rendering.Motion;
using SkiaSharp;

namespace LyricPulse.Rendering.Styles;

/// <summary>
/// Style #16 — Code Glow: the song is typed live into a tilted, pitch-black OLED code editor. Only the characters
/// already sung light up, in blooming syntax colours (orange keywords, amber-gold methods, rose-pink strings,
/// luminous white identifiers); the rest of the current word waits as a dim ghost autocomplete with a
/// <c>Tab</c> badge. The camera tracks the blazing caret left to right and whip-pans back on every carriage
/// return through <c>DirectionalMotionBlur13.sksl</c>. Words sung on several lines become emerald pills, some
/// standout words get lint squiggles, and instrumental gaps peek a quiet terminal panel.
/// <para>
/// All projection is affine (translate, rotate, scale). Paints, paths and mask filters are cached; glyph runs are
/// shaped once per line and reveal by clipping, so typing allocates nothing per frame. DesktopOverlay draws the
/// code over a soft inset scrim only, keeping all four corners at alpha 0.
/// </para>
/// <para>
/// <c>CodeGlowVisual</c> is the same editor with semantic inlay-hint chips: a word that resolves to a visual gets a
/// glowing icon badge inline after the identifier. Chip width is reserved during layout, so the caret, the camera
/// and the carriage-return whip pan stay identical whether or not a line carries visuals.
/// </para>
/// </summary>
public sealed partial class CodeGlowStyleRenderer : IKineticStyleRenderer, IStageCompositeStyle, IOwnsInstrumentalPresentation
{
    /// <summary>Editor tilt: the code rises gently to the right, as in the reference.</summary>
    public const float TiltDegrees = -4f;

    /// <summary>Resting tilt under the live gimbal rig; the rig banks ±<see cref="CodeGlowCamera.MaxRollDegrees"/> around it.</summary>
    public const float RigBaseTiltDegrees = -1.5f;

    /// <summary>Rig strength on the desktop overlay, OBS and compact gallery cards (a calmer swing).</summary>
    public const float CompactRigAmplitude = 0.38f;

    /// <summary>Lateral sway across one line, as a fraction of the viewport width.</summary>
    public const float SwayFractionOfWidth = 0.07f;

    // Depth planes (After Effects-style parallax): how strongly each layer follows the camera rig.
    internal const float BackdropDepth = 0.35f;
    internal const float ChromeDepth = 0.92f;
    internal const float PastLinesDepth = 0.97f;
    internal const float ActiveDepth = 1f;
    internal const float ForegroundDepth = 1.4f;

    public const float ShutterFactor = 0.5f;

    /// <summary>Where the caret sits on screen (fraction of the viewport).</summary>
    public const float CaretAnchorX = 0.60f;

    public const float CaretAnchorY = 0.54f;

    public const float LinePitchEm = 1.55f;

    /// <summary>How many already-typed lines stay visible above the active one.</summary>
    public const int PastLinesShown = 6;

    public const double CaretBlinkPeriodSeconds = 1.06;

    /// <summary>The caret stays solid this long after the last typed character before it starts to breathe.</summary>
    public const double CaretSolidAfterTypingSeconds = 0.45;

    internal static readonly SKColor KeywordInk = new(0xFF, 0x6B, 0x35);
    internal static readonly SKColor MethodInk = new(0xF7, 0xB7, 0x33);
    internal static readonly SKColor IdentifierInk = new(0xF5, 0xF1, 0xE8);
    internal static readonly SKColor StringInk = new(0xFF, 0x6F, 0x91);
    internal static readonly SKColor PunctuationInk = new(0x9A, 0xA0, 0xAE);
    internal static readonly SKColor GhostInk = new(0x6B, 0x70, 0x80);
    internal static readonly SKColor PillFill = new(0x0F, 0x76, 0x6E);
    internal static readonly SKColor PillInk = new(0xFF, 0xD1, 0x66);
    internal static readonly SKColor SquiggleInk = new(0xF2, 0x99, 0x4A);
    internal static readonly SKColor CaretCore = new(0xFF, 0xF4, 0xD6);
    internal static readonly SKColor CaretGlow = new(0xFF, 0xB3, 0x47);
    internal static readonly SKColor OledBlack = new(0x04, 0x04, 0x06);
    private static readonly SKColor SlabFill = new(0x0A, 0x0B, 0x10);
    private static readonly SKColor BandFill = new(0x1A, 0x1C, 0x24);
    private static readonly SKColor LintBand = new(0xF5, 0x9E, 0x0B);
    private static readonly SKColor GutterInk = new(0x4B, 0x50, 0x60);
    private static readonly SKColor GutterActiveInk = new(0xC9, 0xCC, 0xD6);
    private static readonly SKColor RailGreen = new(0x10, 0xB9, 0x81);
    private static readonly SKColor EmberInk = new(0xFF, 0x9A, 0x3C);
    private static readonly SKColor TerminalFill = new(0x12, 0x13, 0x1B);
    private static readonly SKColor ChromeInk = new(0x8A, 0x90, 0x9E);
    private static readonly SKColor TsBadge = new(0x3B, 0x4A, 0x6B);

    /// <summary>
    /// Inlay-hint chip inks for the Visual variant: a warm slate body so the glyph reads against both the OLED
    /// black and the lit active band, and an amber hairline harmonized with the caret glow.
    /// </summary>
    internal static readonly SKColor ChipFillInk = new(0x2C, 0x22, 0x14);

    private static readonly Ember[] Embers = CreateEmbers();

    private readonly CodeGlowCamera _camera = new();
    private readonly Dictionary<int, LineLayout> _lines = [];
    private readonly Dictionary<int, SKMaskFilter> _blurs = [];
    private readonly SKPaint _textPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _glowPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _fillPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _strokePaint = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
    private readonly SKPath _squigglePath = new();
    private readonly SKRoundRect _clipRoundRect = new();
    private readonly SKPaint _chipFillPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _chipBorderPaint = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };

    private readonly bool _withVisuals;
    private readonly ReactiveVisualIconRenderer? _icons;

    private FontAssetRegistry? _fonts;
    private LyricsDocument? _layoutDocument;
    private float _layoutFontSize;
    private FrozenSet<string> _repeatedWords = FrozenSet<string>.Empty;
    private HeaderLayout? _header;
    private SKShader? _warmGlowShader;
    private SKSizeI _warmGlowSize;
    private int _terminalCountdownSeconds = -1;

    private bool _cameraInitialized;
    private int _lastRow = -1;
    private double _caretClock;
    private double _sinceTyped = 999.0;
    private float _lastCaretX = float.NaN;
    private float _terminalReveal;
    private double _emberClock;
    private SpringState _chipPop = SpringState.AtRest(1.0f);
    private (int Line, int Word) _lastChipPoppedKey = (-1, -1);
    private bool _disposed;

    /// <param name="withVisuals">
    /// When true this instance registers as <see cref="OverlayStyleId.CodeGlowVisual"/> and draws a semantic
    /// inlay-hint chip inline after words that resolve to a visual.
    /// </param>
    public CodeGlowStyleRenderer(bool withVisuals = false)
    {
        _withVisuals = withVisuals;
        _icons = withVisuals ? new ReactiveVisualIconRenderer() : null;
    }

    public OverlayStyleId StyleId => _withVisuals ? OverlayStyleId.CodeGlowVisual : OverlayStyleId.CodeGlow;

    internal CodeGlowCamera Camera => _camera;

    /// <summary>How many semantic inlay-hint chips one line may carry, strongest matches first.</summary>
    internal const int VisualChipLimit = 3;

    /// <summary>
    /// Editor-space width reserved for one chip, in em of the editor font. Reserved during layout so the caret,
    /// the camera and the carriage-return whip pan read the same token positions whether or not a line has visuals.
    /// </summary>
    internal const float VisualChipSlotEm = 1.32f;

    /// <summary>A chip springs in once this share of its word is typed.</summary>
    internal const float ChipPopAfterWordFraction = 0.65f;

    public void ResetState()
    {
        _cameraInitialized = false;
        _lastRow = -1;
        _caretClock = 0.0;
        _sinceTyped = 999.0;
        _lastCaretX = float.NaN;
        _terminalReveal = 0f;
        _lastIntroCountdown = -1;
        _frameIntro = IntroState.Inactive;
        _chipPop = SpringState.AtRest(1.0f);
        _lastChipPoppedKey = (-1, -1);
        _camera.SnapTo(SKPoint.Empty);
    }

    public bool Advance(in FrameRenderPacket packet, in LifecycleFrameState lifecycle)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var dt = LayoutMath.Clamp(packet.DeltaSeconds, 0f, 0.1f);
        var reduced = packet.ReducedMotion;
        var playing = packet.PlaybackSnapshot?.IsPlaying ?? (packet.SceneSnapshot.PlaybackState == MediaPlaybackState.Playing);
        var slice = StyleLayoutHelper.ResolveSlice(packet);

        var terminalTarget = ShouldPeekTerminal(slice) ? 1f : 0f;
        var terminalMoving = MathF.Abs(_terminalReveal - terminalTarget) > 0.001f;
        _terminalReveal = reduced
            ? terminalTarget
            : MoveTowards(_terminalReveal, terminalTarget, dt / 0.42f);

        if (playing && !reduced)
        {
            _emberClock += dt;
        }

        _caretClock = (_caretClock + dt) % 600.0;
        _sinceTyped += dt;

        if (_fonts is null)
        {
            // First frame: Render() measures glyphs and frames the camera.
            return true;
        }

        var caret = ResolveCaret(packet, slice, _fonts);
        UpdateCamera(packet, caret, dt);
        var introChanging = AdvanceIntro(packet, slice);
        var chipsMoving = _withVisuals && AdvanceChipPop(packet, caret, dt);

        if (reduced)
        {
            return terminalMoving || introChanging;
        }

        return !_camera.IsAtRest || terminalMoving || introChanging || chipsMoving || playing;
    }

    public void Render(in StyleRenderContext context, in LifecycleFrameState lifecycle)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var caret = PrepareForRender(in context);
        DrawComposite(in context, caret, chrome: false, textOpacity: 1f, drawText: true);
    }

    void IStageCompositeStyle.RenderStageBackdrop(in StyleRenderContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var packet = context.Packet;
        var w = packet.ViewportWidthDip;
        var h = packet.ViewportHeightDip;
        if (w < 2f || h < 2f)
        {
            return;
        }

        var canvas = context.Canvas;
        _fillPaint.Shader = null;
        _fillPaint.MaskFilter = null;
        _fillPaint.Color = OledBlack;
        canvas.DrawRect(0f, 0f, w, h, _fillPaint);

        // Warm, very low ambient glow where the caret lives (cached shader, rebuilt on resize only).
        var size = new SKSizeI((int)w, (int)h);
        if (_warmGlowShader is null || size != _warmGlowSize)
        {
            _warmGlowShader?.Dispose();
            _warmGlowSize = size;
            _warmGlowShader = SKShader.CreateRadialGradient(
                new SKPoint(w * CaretAnchorX, h * CaretAnchorY),
                MathF.Max(w, h) * 0.62f,
                [new SKColor(0x2A, 0x14, 0x06, 0x70), new SKColor(0x10, 0x08, 0x04, 0x30), SKColors.Transparent],
                [0f, 0.45f, 1f],
                SKShaderTileMode.Clamp);
        }

        // The ambient glow sits on the deep backdrop plane: it drifts with only a third of the rig's sway.
        var glowShift = _camera.SwayX * BackdropDepth;
        var glowSave = canvas.Save();
        canvas.Translate(glowShift, 0f);
        _fillPaint.Shader = _warmGlowShader;
        canvas.DrawRect(-glowShift, 0f, w, h, _fillPaint);
        _fillPaint.Shader = null;
        canvas.RestoreToCount(glowSave);

        DrawEmbers(canvas, packet, w, h, foreground: false);
    }

    void IStageCompositeStyle.RenderStageForeground(in StyleRenderContext context, in LifecycleFrameState lifecycle)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var caret = PrepareForRender(in context);
        DrawComposite(
            in context,
            caret,
            chrome: true,
            textOpacity: ResolveStageTextOpacity(context.Packet, lifecycle),
            drawText: true);
        DrawEmbers(context.Canvas, context.Packet, context.Packet.ViewportWidthDip, context.Packet.ViewportHeightDip, foreground: true);
    }

    /// <summary>
    /// Typed code is part of the editor, so it stays on screen (softly dimmed) through instrumental gaps while music
    /// plays; it follows the lifecycle fade when playback pauses or stops.
    /// </summary>
    internal static float ResolveStageTextOpacity(FrameRenderPacket packet, LifecycleFrameState lifecycle)
    {
        var content = lifecycle.ShouldRenderLyrics ? LayoutMath.Clamp(lifecycle.ContentOpacity, 0f, 1f) : 0f;
        var playing = packet.PlaybackSnapshot?.IsPlaying ?? (packet.SceneSnapshot.PlaybackState == MediaPlaybackState.Playing);
        return playing ? MathF.Max(content, 0.45f) : content;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ClearLayouts();
        _layerPaint.Dispose();
        foreach (var blur in _blurs.Values)
        {
            blur.Dispose();
        }

        _blurs.Clear();
        _warmGlowShader?.Dispose();
        _textPaint.Dispose();
        _glowPaint.Dispose();
        _fillPaint.Dispose();
        _strokePaint.Dispose();
        _squigglePath.Dispose();
        _clipRoundRect.Dispose();
        _chipFillPaint.Dispose();
        _chipBorderPaint.Dispose();
        _icons?.Dispose();
    }

    // ------------------------------------------------------------------ caret & camera

    /// <summary>Where the caret is in editor space and how far the active line is typed.</summary>
    internal readonly record struct CaretState(
        int Row,
        float X,
        float BaselineY,
        LineLayout? Line,
        CodeCursor Cursor,
        bool IsTypingWord,
        float FontSize,
        float Progress = 0.5f);

    internal CaretState ResolveCaret(FrameRenderPacket packet, ActiveLyricSlice slice, FontAssetRegistry fonts)
    {
        var fontSize = ResolveFontSize(packet);
        EnsureLayoutCache(packet, fonts, fontSize);
        var metrics = EditorMetrics.For(fontSize, MeasureCharWidth(fonts, fontSize));
        var document = packet.SceneSnapshot.Document ?? packet.PlaybackSnapshot?.Document;
        var position = packet.SceneSnapshot.EffectivePosition;
        var unsynced = document?.TimingKind is TimingKind.None or TimingKind.PlainUnsynced;

        LyricLine? line = slice.CurrentLine;
        if (line is null)
        {
            // Between lines: park the caret on a fresh row under the last sung line (or the first row in an intro).
            var row = slice.PreviousLine is { } previous ? previous.Index + 2 : 1;
            return new CaretState(row, metrics.IndentX, RowBaseline(row, metrics), null, CodeCursor.NotStarted, false, fontSize);
        }

        var layout = GetLine(line, fonts, fontSize);
        var cursor = CodeGlowTyping.ComputeCursor(line, position, unsynced);
        var x = metrics.IndentX;
        var typingWord = false;
        foreach (var token in layout.Tokens)
        {
            var reveal = CodeGlowTyping.Reveal(token.Spec, cursor);
            if (reveal <= 0f)
            {
                continue;
            }

            x = token.X + token.CutAt(reveal);
            typingWord |= token.Spec.Rule == CodeRevealRule.Word && reveal < 1f;
        }

        var lineRow = line.Index + 1;
        var progress = layout.Width > 1f ? LayoutMath.Clamp((x - metrics.IndentX) / layout.Width, 0f, 1f) : 1f;
        return new CaretState(lineRow, x, RowBaseline(lineRow, metrics), layout, cursor, typingWord, fontSize, progress);
    }

    private void UpdateCamera(FrameRenderPacket packet, CaretState caret, float dt)
    {
        var target = CameraTarget(caret);
        var rig = ResolveRig(packet, caret);
        if (packet.ReducedMotion || !_cameraInitialized)
        {
            _camera.SnapTo(target);
            _camera.SnapRig(rig);
            _cameraInitialized = true;
        }
        else
        {
            var carriageReturn = _lastRow >= 0 && caret.Row != _lastRow;
            _camera.SetTarget(target, carriageReturn);
            _camera.SetRig(rig);
            if (carriageReturn)
            {
                _camera.Punch(RigAmplitude(packet));
            }

            _camera.Step(dt);
        }

        if (!float.IsNaN(_lastCaretX) && MathF.Abs(caret.X - _lastCaretX) > 0.01f && caret.Row == _lastRow)
        {
            _sinceTyped = 0.0;
        }

        _lastCaretX = caret.X;
        _lastRow = caret.Row;
    }

    /// <summary>How strongly the gimbal rig moves: off under Reduced Motion, calmer on overlays and compact cards.</summary>
    internal static float RigAmplitude(FrameRenderPacket packet) =>
        packet.ReducedMotion ? 0f
        : packet.IsCompactCard || packet.SurfaceMode is StageRenderSurfaceMode.DesktopOverlay or StageRenderSurfaceMode.ObsBroadcast ? CompactRigAmplitude
        : 1f;

    /// <summary>
    /// Rig pose for this frame: bank/yaw/sway from how far the caret has travelled across the line (level while
    /// no line is typed), plus a gentle push-in on the kick.
    /// </summary>
    internal static CameraRigTarget ResolveRig(FrameRenderPacket packet, CaretState caret)
    {
        var amplitude = RigAmplitude(packet);
        if (amplitude <= 0f)
        {
            return CameraRigTarget.Neutral;
        }

        var audio = packet.EffectiveAudioMetrics;
        var push = (0.03f * LayoutMath.Clamp(audio.BeatPulse, 0f, 1f)) + (0.02f * LayoutMath.Clamp(audio.BassEnergy, 0f, 1f));
        var progress = caret.Line is null ? 0.5f : caret.Progress;
        return CodeGlowCamera.LineRig(progress, amplitude, packet.ViewportWidthDip * SwayFractionOfWidth, push);
    }

    /// <summary>Total editor bank this frame: base tilt plus the rig's live roll (static -4 deg under Reduced Motion).</summary>
    internal float ResolveRoll(FrameRenderPacket packet) =>
        packet.ReducedMotion ? TiltDegrees : RigBaseTiltDegrees + _camera.RollDegrees;

    /// <summary>The camera aims at the caret, a little above its baseline (the optical centre of the text).</summary>
    internal static SKPoint CameraTarget(CaretState caret) =>
        new(caret.X, caret.BaselineY - (caret.FontSize * 0.34f));

    /// <summary>
    /// Springs the active word's inlay-hint chip in once most of that word is typed. Only the word the caret is
    /// on pops; already-typed words and past lines hold their chips at rest, so a line never re-pops as it scrolls.
    /// </summary>
    private bool AdvanceChipPop(FrameRenderPacket packet, CaretState caret, float dt)
    {
        if (packet.ReducedMotion)
        {
            _chipPop = SpringState.AtRest(1.0f);
            return false;
        }

        _chipPop = _chipPop.Step(SpringTokens.IconPop, dt);

        var word = caret.Cursor.Word;
        if (caret.Line is not { } layout || word < 0 || caret.Cursor.Fraction < ChipPopAfterWordFraction)
        {
            return !_chipPop.IsAtRest;
        }

        var key = (layout.LineIndex, word);
        if (key == _lastChipPoppedKey || !ChipAt(layout, word))
        {
            return !_chipPop.IsAtRest;
        }

        _lastChipPoppedKey = key;
        _chipPop = new SpringState(Value: 0.30f, Velocity: 0f, Target: 1.00f);
        return true;
    }

    /// <summary>True when the layout reserved an inlay-hint chip for this sung word of the active line.</summary>
    private static bool ChipAt(LineLayout layout, int word)
    {
        foreach (var token in layout.Tokens)
        {
            if (token.HasChip && token.Spec.WordIndex == word)
            {
                return true;
            }
        }

        return false;
    }

    private CaretState PrepareForRender(in StyleRenderContext context)
    {
        var packet = context.Packet;
        var slice = StyleLayoutHelper.ResolveSlice(packet);
        var caret = ResolveCaret(packet, slice, context.Fonts);
        _frameIntro = ResolveIntro(packet, slice);
        if (!_cameraInitialized || packet.ReducedMotion)
        {
            UpdateCamera(packet, caret, 0f);
        }

        return caret;
    }

    private static bool ShouldPeekTerminal(ActiveLyricSlice slice) =>
        slice.IsInInstrumentalGap &&
        (slice.CurrentLine is not null || slice.PreviousLine is not null) &&
        (slice.TimeUntilNextLine is null || slice.TimeUntilNextLine.Value.TotalSeconds > 1.6);

    // ------------------------------------------------------------------ composition

    private void DrawComposite(in StyleRenderContext context, CaretState caret, bool chrome, float textOpacity, bool drawText)
    {
        var packet = context.Packet;
        var w = packet.ViewportWidthDip;
        var h = packet.ViewportHeightDip;
        if (w < 2f || h < 2f)
        {
            return;
        }

        var allowCpu = context.AllowCpuShaders;
        var zoom = _camera.Zoom;
        var dpi = packet.RenderScaling;
        var effectiveDpi = MathF.Max(0.25f, MathF.Min(dpi, OffscreenSurfacePool.MaxSurfaceDimensionPx / MathF.Max(MathF.Max(w, h), 1f)));
        var screenVelocity = _camera.ScreenVelocity(zoom, ResolveRoll(packet));
        screenVelocity.Y += IntroGlideVelocity(_frameIntro, packet.ReducedMotion, h);
        var velocityPx = new SKPoint(screenVelocity.X * effectiveDpi, screenVelocity.Y * effectiveDpi);
        var blur = (context.ShadersEnabled || allowCpu) &&
                   !packet.ReducedMotion &&
                   !context.Shaders.ShouldBypassMotionBlur(context.IsGpuBackend, packet.ReducedMotion, velocityPx, ShutterFactor, effectiveDpi, out _, allowCpu);

        if (!blur)
        {
            DrawScene(context.Canvas, in context, caret, chrome, textOpacity, drawText, zoom);
            return;
        }

        var physW = LayoutMath.Clamp((int)MathF.Ceiling(w * effectiveDpi), 64, OffscreenSurfacePool.MaxSurfaceDimensionPx);
        var physH = LayoutMath.Clamp((int)MathF.Ceiling(h * effectiveDpi), 64, OffscreenSurfacePool.MaxSurfaceDimensionPx);
        var scene = context.SurfacePool.RentSurface(OffscreenSurfaceSlot.Bulge, context.GrContext, physW, physH);
        scene.Canvas.Clear(SKColors.Transparent);
        var save = scene.Canvas.Save();
        try
        {
            scene.Canvas.Scale(effectiveDpi, effectiveDpi);
            DrawScene(scene.Canvas, in context, caret, chrome, textOpacity, drawText, zoom);
        }
        finally
        {
            scene.Canvas.RestoreToCount(save);
        }

        context.Shaders.ApplyDirectionalMotionBlur(
            context.Canvas,
            scene,
            new SKRect(0f, 0f, w, h),
            physW,
            physH,
            effectiveDpi,
            velocityPx,
            ShutterFactor,
            context.IsGpuBackend,
            packet.ReducedMotion,
            allowCpu);
    }

    private void DrawScene(SKCanvas canvas, in StyleRenderContext context, CaretState caret, bool chrome, float textOpacity, bool drawText, float zoom)
    {
        var packet = context.Packet;
        var w = packet.ViewportWidthDip;
        var h = packet.ViewportHeightDip;
        var desktop = packet.SurfaceMode is StageRenderSurfaceMode.DesktopOverlay or StageRenderSurfaceMode.ObsBroadcast;
        var fonts = context.Fonts;
        var s = caret.FontSize;
        var beat = packet.ReducedMotion ? 0f : LayoutMath.Clamp(packet.EffectiveAudioMetrics.BeatPulse, 0f, 1f);

        var (editorAlpha, introScale, glideY) = EditorIntroPose(_frameIntro, packet.ReducedMotion, h);
        var outer = canvas.Save();
        try
        {
            if (desktop)
            {
                // Inset rounded scrim + clip: lyrics stay legible on any wallpaper and the corners stay at alpha 0.
                var margin = MathF.Max(6f, MathF.Min(w, h) * 0.04f);
                var inset = new SKRect(margin, margin, w - margin, h - margin);
                var radius = MathF.Min(inset.Width, inset.Height) * 0.12f;
                _clipRoundRect.SetRect(inset, radius, radius);
                canvas.ClipRoundRect(_clipRoundRect, SKClipOperation.Intersect, antialias: true);
                DrawDesktopScrim(canvas, packet, inset, radius, editorAlpha);
            }

            var anchor = new SKPoint(w * CaretAnchorX, h * (desktop ? 0.58f : CaretAnchorY));
            if (editorAlpha > 0.004f)
            {
                DrawEditor(canvas, in context, caret, chrome, textOpacity, drawText, zoom, anchor, editorAlpha, introScale, glideY, desktop, beat);
            }

            if (_frameIntro.IsActive && _frameIntro.ShowTerminal)
            {
                DrawBootTerminal(canvas, packet, fonts, _frameIntro, w, h, s, IsPlaying(packet) ? 1f : textOpacity);
            }

            if (chrome && _terminalReveal > 0.002f)
            {
                DrawTerminal(canvas, packet, fonts, w, h, s);
            }
        }
        finally
        {
            canvas.RestoreToCount(outer);
        }
    }

    private static bool IsPlaying(FrameRenderPacket packet) =>
        packet.PlaybackSnapshot?.IsPlaying ?? (packet.SceneSnapshot.PlaybackState == MediaPlaybackState.Playing);

    private void DrawEditor(
        SKCanvas canvas,
        in StyleRenderContext context,
        CaretState caret,
        bool chrome,
        float textOpacity,
        bool drawText,
        float zoom,
        SKPoint anchor,
        float editorAlpha,
        float introScale,
        float glideY,
        bool desktop,
        float beat)
    {
        var packet = context.Packet;
        var w = packet.ViewportWidthDip;
        var h = packet.ViewportHeightDip;
        var fonts = context.Fonts;
        var metrics = EditorMetrics.For(caret.FontSize, MeasureCharWidth(fonts, caret.FontSize));
        var camera = _camera.Position;
        int editor;
        if (editorAlpha < 0.999f)
        {
            _layerPaint.Color = SKColors.White.WithAlpha(ToByte(editorAlpha));
            editor = canvas.SaveLayer(_layerPaint);
        }
        else
        {
            editor = canvas.Save();
        }

        try
        {
            var rig = new RigPose(anchor, glideY, introScale, ResolveRoll(packet), _camera.Skew, _camera.ForeshortenX, zoom, camera, metrics.IndentX);
            var viewHalfW = (w / zoom) * 1.2f;
            var viewHalfH = (h / zoom) * 0.9f;
            var view = new SKRect(camera.X - viewHalfW, camera.Y - viewHalfH, camera.X + viewHalfW, camera.Y + viewHalfH);

            // Back to front, each layer on its own depth plane so the rig's sway, zoom and pan parallax them.
            var plane = BeginPlane(canvas, in rig, ChromeDepth);
            if (chrome)
            {
                DrawEditorSlab(canvas, metrics, view);
                DrawHeader(canvas, packet, fonts, metrics, view);
            }

            canvas.RestoreToCount(plane);

            plane = BeginPlane(canvas, in rig, PastLinesDepth);
            DrawLintBands(canvas, caret, metrics, view, textOpacity);
            canvas.RestoreToCount(plane);

            plane = BeginPlane(canvas, in rig, ActiveDepth);
            DrawActiveBand(canvas, caret, metrics, view, desktop, textOpacity);
            canvas.RestoreToCount(plane);

            plane = BeginPlane(canvas, in rig, ChromeDepth);
            DrawGutter(canvas, fonts, caret, metrics, view, textOpacity);
            canvas.RestoreToCount(plane);

            if (drawText && textOpacity > 0.004f)
            {
                plane = BeginPlane(canvas, in rig, PastLinesDepth);
                DrawPastLines(canvas, in context, caret, metrics, view, textOpacity, desktop);
                canvas.RestoreToCount(plane);

                plane = BeginPlane(canvas, in rig, ActiveDepth);
                DrawActiveLine(canvas, in context, caret, metrics, textOpacity, desktop);
                DrawCaret(canvas, packet, fonts, caret, metrics, textOpacity, beat);
                canvas.RestoreToCount(plane);
            }
        }
        finally
        {
            canvas.RestoreToCount(editor);
        }
    }

    /// <summary>The camera rig's state for one frame, shared by every depth plane.</summary>
    private readonly record struct RigPose(
        SKPoint Anchor,
        float GlideY,
        float IntroScale,
        float RollDegrees,
        float Skew,
        float ForeshortenX,
        float Zoom,
        SKPoint Camera,
        float PanOrigin);

    /// <summary>
    /// Pushes a strictly affine rig transform for a layer at <paramref name="depth"/> (1 = the active line):
    /// sway, zoom and horizontal pan scale with depth so nearer layers move more. Rows stay aligned because the
    /// vertical scroll and the bank are shared by every plane. Returns the save count to restore.
    /// </summary>
    private int BeginPlane(SKCanvas canvas, in RigPose rig, float depth)
    {
        var save = canvas.Save();
        canvas.Translate(rig.Anchor.X + (_camera.SwayX * depth), rig.Anchor.Y + rig.GlideY);
        canvas.Scale(rig.IntroScale);
        canvas.RotateDegrees(rig.RollDegrees);
        canvas.Skew(rig.Skew, 0f);
        var zoom = 1f + ((rig.Zoom - 1f) * depth);
        canvas.Scale(zoom * rig.ForeshortenX, zoom);
        var panX = rig.PanOrigin + ((rig.Camera.X - rig.PanOrigin) * depth);
        canvas.Translate(-panX, -rig.Camera.Y);
        return save;
    }

    private void DrawDesktopScrim(SKCanvas canvas, FrameRenderPacket packet, SKRect inset, float radius, float editorAlpha)
    {
        var alpha = editorAlpha * (packet.HighContrastScrim ? 0.86f : packet.ScrimIntensity switch
        {
            ScrimIntensity.Off => 0f,
            ScrimIntensity.Subtle => 0.40f,
            ScrimIntensity.Strong => 0.78f,
            _ => 0.60f
        });

        if (alpha <= 0.001f)
        {
            return;
        }

        _fillPaint.MaskFilter = null;
        _fillPaint.Color = packet.HighContrastScrim
            ? LegibilityStyleSpec.HighContrastScrimColor.WithAlpha(ToByte(alpha * (LegibilityStyleSpec.HighContrastScrimColor.Alpha / 255f) / 0.86f))
            : OledBlack.WithAlpha(ToByte(alpha));
        canvas.DrawRoundRect(inset, radius, radius, _fillPaint);
    }

    private void DrawEditorSlab(SKCanvas canvas, EditorMetrics m, SKRect view)
    {
        var top = m.Pitch * -3.25f;
        var left = m.GutterLeft - (m.FontSize * 0.9f);
        var rect = new SKRect(left, top, MathF.Max(view.Right, left + 10f), MathF.Max(view.Bottom, top + 10f));
        if (rect.Top > view.Bottom || rect.Left > view.Right)
        {
            return;
        }

        _fillPaint.MaskFilter = null;
        _fillPaint.Color = SlabFill.WithAlpha(232);
        canvas.DrawRoundRect(rect, m.FontSize * 0.25f, m.FontSize * 0.25f, _fillPaint);

        // Warm window edge along the top, cool hairline down the left.
        _strokePaint.MaskFilter = null;
        _strokePaint.StrokeWidth = MathF.Max(1f, m.FontSize * 0.035f);
        _strokePaint.Color = MethodInk.WithAlpha(150);
        canvas.DrawLine(rect.Left + (m.FontSize * 0.25f), rect.Top, rect.Right, rect.Top, _strokePaint);
        _strokePaint.StrokeWidth = 1f;
        _strokePaint.Color = SKColors.White.WithAlpha(22);
        canvas.DrawLine(rect.Left, rect.Top + (m.FontSize * 0.25f), rect.Left, rect.Bottom, _strokePaint);
    }

    private void DrawHeader(SKCanvas canvas, FrameRenderPacket packet, FontAssetRegistry fonts, EditorMetrics m, SKRect view)
    {
        var header = EnsureHeader(packet, fonts, m.FontSize);
        if (header is null || m.Pitch * -3.3f > view.Bottom || m.Pitch * 0.6f < view.Top)
        {
            return;
        }

        var x0 = m.GutterLeft;
        _textPaint.MaskFilter = null;

        // Window title: "<fn>.ts — ARTIST"
        DrawBlob(canvas, header.Title, x0 + (m.FontSize * 1.6f), m.Pitch * -2.62f, ChromeInk.WithAlpha(150));

        // Tab: [TS] <fn>.ts with an amber active underline.
        var tabY = m.Pitch * -1.78f;
        var badgeW = m.FontSize * 0.62f;
        var badge = new SKRect(x0, tabY - (m.FontSize * 0.42f), x0 + badgeW, tabY + (m.FontSize * 0.08f));
        _fillPaint.MaskFilter = null;
        _fillPaint.Color = TsBadge;
        canvas.DrawRoundRect(badge, m.FontSize * 0.06f, m.FontSize * 0.06f, _fillPaint);
        DrawBlob(canvas, header.Ts, badge.Left + (m.FontSize * 0.09f), tabY - (m.FontSize * 0.05f), SKColors.White.WithAlpha(210));
        var tabTextX = badge.Right + (m.FontSize * 0.22f);
        DrawBlob(canvas, header.File, tabTextX, tabY, IdentifierInk.WithAlpha(190));
        _strokePaint.MaskFilter = null;
        _strokePaint.StrokeWidth = MathF.Max(1f, m.FontSize * 0.05f);
        _strokePaint.Color = MethodInk.WithAlpha(200);
        canvas.DrawLine(x0, tabY + (m.FontSize * 0.3f), tabTextX + header.File.Width, tabY + (m.FontSize * 0.3f), _strokePaint);

        // Breadcrumb: <fn>.ts › ƒ <fn>
        var crumbY = m.Pitch * -0.92f;
        DrawBlob(canvas, header.File, x0, crumbY, ChromeInk.WithAlpha(170));
        var crumbX = x0 + header.File.Width + (m.FontSize * 0.25f);
        DrawBlob(canvas, header.Chevron, crumbX, crumbY, ChromeInk.WithAlpha(150));
        crumbX += header.Chevron.Width + (m.FontSize * 0.25f);
        DrawBlob(canvas, header.Function, crumbX, crumbY, MethodInk.WithAlpha(220));

        // Row 0: async function <fn>() {
        var y = RowBaseline(0, m);
        var x = m.IndentX - m.IndentWidth;
        foreach (var part in header.Signature)
        {
            DrawBlob(canvas, part.Text, x, y, part.Color.WithAlpha(200));
            x += part.Text.Width;
        }
    }

    private void DrawLintBands(SKCanvas canvas, CaretState caret, EditorMetrics m, SKRect view, float opacity)
    {
        var left = view.Left - m.FontSize;
        var right = view.Right + m.FontSize;
        _fillPaint.MaskFilter = null;

        // Lint lines keep a faint amber diagnostic band.
        foreach (var layout in _lines.Values)
        {
            var row = layout.LineIndex + 1;
            if (!layout.Spec.HasLint || row >= caret.Row || row < caret.Row - PastLinesShown)
            {
                continue;
            }

            var top = RowBaseline(row, m) - (m.FontSize * 1.02f);
            _fillPaint.Color = LintBand.WithAlpha(ToByte(0.11f * opacity));
            canvas.DrawRect(left, top, right - left, m.Pitch * 0.98f, _fillPaint);
        }
    }

    private void DrawActiveBand(SKCanvas canvas, CaretState caret, EditorMetrics m, SKRect view, bool desktop, float opacity)
    {
        var left = view.Left - m.FontSize;
        var right = view.Right + m.FontSize;
        _fillPaint.MaskFilter = null;

        // Active row (only while a line is typed): crisp slate band, hairline borders, a faint inverted glow beneath.
        if (!ShouldDrawActiveBand(in caret))
        {
            return;
        }

        var bandTop = caret.BaselineY - (m.FontSize * 1.02f);
        var bandBottom = bandTop + (m.Pitch * 0.98f);
        _fillPaint.Color = BandFill.WithAlpha(desktop ? (byte)120 : (byte)215);
        canvas.DrawRect(left, bandTop, right - left, bandBottom - bandTop, _fillPaint);

        _strokePaint.MaskFilter = null;
        _strokePaint.StrokeWidth = 1f;
        _strokePaint.Color = SKColors.White.WithAlpha(26);
        canvas.DrawLine(left, bandTop, right, bandTop, _strokePaint);
        _strokePaint.Color = SKColors.White.WithAlpha(44);
        canvas.DrawLine(left, bandBottom, right, bandBottom, _strokePaint);

        _strokePaint.MaskFilter = GetBlur(m.FontSize * 0.22f);
        _strokePaint.StrokeWidth = m.FontSize * 0.18f;
        _strokePaint.Color = CaretGlow.WithAlpha(ToByte(0.10f * opacity));
        canvas.DrawLine(left, bandBottom + (m.FontSize * 0.1f), right, bandBottom + (m.FontSize * 0.1f), _strokePaint);
        _strokePaint.MaskFilter = null;
    }

    private void DrawGutter(SKCanvas canvas, FontAssetRegistry fonts, CaretState caret, EditorMetrics m, SKRect view, float opacity)
    {
        if (m.GutterLeft > view.Right || m.IndentX < view.Left)
        {
            return;
        }

        var numberRight = m.GutterLeft + (m.CharWidth * 2.2f);
        var railX = numberRight + (m.CharWidth * 0.7f);
        _strokePaint.MaskFilter = null;
        _strokePaint.StrokeWidth = 1f;
        _strokePaint.Color = SKColors.White.WithAlpha(16);
        canvas.DrawLine(railX, view.Top, railX, view.Bottom, _strokePaint);

        for (var row = Math.Max(0, caret.Row - PastLinesShown); row <= caret.Row + 1; row++)
        {
            var number = GetLineNumber(row + 1, fonts, m.FontSize);
            var y = RowBaseline(row, m);
            var active = row == caret.Row;
            DrawBlob(canvas, number, numberRight - number.Width, y, (active ? GutterActiveInk : GutterInk).WithAlpha(ToByte((active ? 0.95f : 0.7f) * opacity)));

            if (_lines.TryGetValue(row - 1, out var layout) && row <= caret.Row)
            {
                var rail = layout.Spec.HasPill ? RailGreen : layout.Spec.HasLint ? LintBand : SKColors.Transparent;
                if (rail.Alpha > 0)
                {
                    _fillPaint.MaskFilter = null;
                    _fillPaint.Color = rail.WithAlpha(ToByte(0.85f * opacity));
                    canvas.DrawRect(railX - (m.CharWidth * 0.12f), y - (m.FontSize * 0.95f), m.CharWidth * 0.24f, m.Pitch * 0.9f, _fillPaint);
                }
            }
        }
    }

    private void DrawPastLines(
        SKCanvas canvas,
        in StyleRenderContext context,
        CaretState caret,
        EditorMetrics m,
        SKRect view,
        float opacity,
        bool desktop)
    {
        var packet = context.Packet;
        var fonts = context.Fonts;
        var document = packet.SceneSnapshot.Document ?? packet.PlaybackSnapshot?.Document;
        if (document is null)
        {
            return;
        }

        var lastLine = caret.Row - 2;
        for (var index = lastLine; index >= 0 && index > lastLine - PastLinesShown; index--)
        {
            if (index >= document.Lines.Length)
            {
                continue;
            }

            var row = index + 1;
            var y = RowBaseline(row, m);
            if (y < view.Top - m.Pitch)
            {
                break;
            }

            var distance = caret.Row - row;
            var alpha = (distance <= 1 ? 0.62f : 0.42f * MathF.Pow(0.72f, distance - 2)) * opacity;
            var depthBlur = distance >= 2 ? MathF.Min(m.FontSize * 0.11f, m.FontSize * 0.032f * (distance - 1)) : 0f;
            var layout = GetLine(document.Lines[index], fonts, m.FontSize);
            DrawCodeLine(canvas, in context, layout, CodeCursor.Complete(Math.Max(1, layout.Spec.WordCount)), y, m, alpha, bloom: 0f, depthBlur, desktopHalo: desktop, drawChips: true);
            if (layout.Spec.HasLint)
            {
                DrawLintChip(canvas, fonts, layout.Width + (m.FontSize * 0.7f), y, m.FontSize, alpha);
            }
        }
    }

    private void DrawActiveLine(SKCanvas canvas, in StyleRenderContext context, CaretState caret, EditorMetrics m, float opacity, bool desktop)
    {
        if (caret.Line is not { } layout)
        {
            return;
        }

        // Faint inverted reflection beneath the active band (mirrored about its bottom border).
        var bandBottom = caret.BaselineY - (m.FontSize * 1.02f) + (m.Pitch * 0.98f);
        var mirror = canvas.Save();
        try
        {
            canvas.ClipRect(new SKRect(m.GutterLeft - m.FontSize, bandBottom, layout.Width + (m.FontSize * 4f), bandBottom + (m.FontSize * 0.75f)));
            canvas.Translate(0f, bandBottom * 2f);
            canvas.Scale(1f, -1f);
            DrawCodeLine(canvas, in context, layout, caret.Cursor, caret.BaselineY, m, 0.16f * opacity, bloom: 0f, depthBlur: m.FontSize * 0.04f, desktopHalo: false);
        }
        finally
        {
            canvas.RestoreToCount(mirror);
        }

        DrawCodeLine(canvas, in context, layout, caret.Cursor, caret.BaselineY, m, opacity, bloom: desktop ? 0.55f : 0.9f, depthBlur: 0f, desktopHalo: desktop, ghost: true, drawChips: true, activeChipWord: caret.Cursor.Word);
        if (layout.Spec.HasLint && caret.Cursor.IsComplete(layout.Spec.WordCount))
        {
            DrawLintChip(canvas, _fonts!, layout.Width + (m.FontSize * 0.7f), caret.BaselineY, m.FontSize, opacity);
        }
    }

    private void DrawCodeLine(
        SKCanvas canvas,
        in StyleRenderContext context,
        LineLayout layout,
        CodeCursor cursor,
        float baseline,
        EditorMetrics m,
        float alpha,
        float bloom,
        float depthBlur,
        bool desktopHalo,
        bool ghost = false,
        bool drawChips = false,
        int activeChipWord = -1)
    {
        if (alpha <= 0.004f)
        {
            return;
        }

        var s = m.FontSize;
        foreach (var token in layout.Tokens)
        {
            var reveal = CodeGlowTyping.Reveal(token.Spec, cursor);
            if (token.Blob is null)
            {
                continue;
            }

            var cut = token.CutAt(reveal);
            if (reveal > 0f && token.Spec.IsPill)
            {
                var pill = new SKRect(token.X - (s * 0.12f), baseline - (s * 0.84f), token.X + cut + (s * 0.12f), baseline + (s * 0.28f));
                if (bloom > 0f)
                {
                    _fillPaint.MaskFilter = GetBlur(s * 0.3f);
                    _fillPaint.Color = PillFill.WithAlpha(ToByte(0.75f * alpha * bloom));
                    canvas.DrawRoundRect(pill, s * 0.14f, s * 0.14f, _fillPaint);
                }

                _fillPaint.MaskFilter = null;
                _fillPaint.Color = PillFill.WithAlpha(ToByte(0.78f * alpha));
                canvas.DrawRoundRect(pill, s * 0.14f, s * 0.14f, _fillPaint);
            }

            var ink = token.Spec.IsPill ? PillInk : InkFor(token.Spec.Kind);
            if (reveal >= 1f)
            {
                DrawTokenText(canvas, token, baseline, ink, alpha, bloom, depthBlur, desktopHalo);
            }
            else if (reveal > 0f)
            {
                var save = canvas.Save();
                canvas.ClipRect(new SKRect(token.X - s, baseline - (s * 1.5f), token.X + cut, baseline + (s * 0.7f)));
                DrawTokenText(canvas, token, baseline, ink, alpha, bloom, depthBlur, desktopHalo);
                canvas.RestoreToCount(save);
            }

            // Ghost autocomplete: the unsung rest of the word currently being typed.
            if (ghost && token.Spec.Rule == CodeRevealRule.Word && token.Spec.WordIndex == cursor.Word && reveal < 1f)
            {
                var save = canvas.Save();
                canvas.ClipRect(new SKRect(token.X + cut, baseline - (s * 1.5f), token.X + token.Width + s, baseline + (s * 0.7f)));
                DrawTokenText(canvas, token, baseline, GhostInk, 0.62f * alpha, bloom: 0f, depthBlur: 0f, desktopHalo);
                canvas.RestoreToCount(save);
            }

            if (reveal > 0f && token.Spec.IsSquiggle)
            {
                DrawSquiggle(canvas, token.X, token.X + cut, baseline + (s * 0.2f), s, alpha);
            }

            // Semantic inlay hint: the badge the editor would surface after a word the lexicon resolved.
            if (drawChips && token.HasChip && reveal >= ChipPopAfterWordFraction)
            {
                DrawVisualChip(canvas, in context, token, baseline, s, alpha, isActive: activeChipWord == token.Spec.WordIndex);
            }
        }
    }

    /// <summary>
    /// One semantic inlay-hint chip, centred inside the slot <see cref="LineLayout.Build"/> reserved after its
    /// token. Spring-scaled about its own centre only, so the chip grows in place without moving the caret.
    /// </summary>
    private void DrawVisualChip(
        SKCanvas canvas,
        in StyleRenderContext context,
        in TokenLayout token,
        float baseline,
        float s,
        float alpha,
        bool isActive)
    {
        if (_icons is null || token.Visual is not { } visual)
        {
            return;
        }

        var chipW = s * 1.06f;
        var chipH = s * 1.02f;
        var centerX = token.X + token.Width + ((VisualChipSlotEm * s) * 0.5f);
        var centerY = baseline - (chipH * 0.34f);
        var corner = LayoutMath.Clamp(chipH * 0.28f, 4f, 12f);
        var edge = HarmonizedCaretGlow(context.Packet);
        var pop = isActive && !context.Packet.ReducedMotion ? _chipPop.Value : 1.0f;

        var save = canvas.Save();
        try
        {
            if (isActive && context.Packet.EffectiveAudioMetrics.BeatPulse > 0.01f)
            {
                _chipFillPaint.MaskFilter = GetBlur(s * 0.34f);
                _chipFillPaint.Color = edge.WithAlpha(ToByte(0.42f * alpha * context.Packet.EffectiveAudioMetrics.BeatPulse));
                canvas.DrawRoundRect(new SKRect(centerX - (chipW * 0.5f), centerY - (chipH * 0.5f), centerX + (chipW * 0.5f), centerY + (chipH * 0.5f)), corner, corner, _chipFillPaint);
                _chipFillPaint.MaskFilter = null;
            }

            canvas.Translate(centerX, centerY);
            canvas.Scale(pop, pop);
            var rect = new SKRect(-chipW * 0.5f, -chipH * 0.5f, chipW * 0.5f, chipH * 0.5f);

            _chipFillPaint.Color = ChipFillInk.WithAlpha(ToByte((isActive ? 0.72f : 0.48f) * alpha));
            canvas.DrawRoundRect(rect, corner, corner, _chipFillPaint);
            _chipBorderPaint.Color = edge.WithAlpha(ToByte((isActive ? 0.88f : 0.44f) * alpha));
            canvas.DrawRoundRect(rect, corner, corner, _chipBorderPaint);

            _icons.DrawVisual(canvas, in context, visual, centerX: 0f, centerY: 0f, iconSizeDip: chipH * 0.80f, opacity: alpha, isActive: isActive);
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }

    private void DrawTokenText(SKCanvas canvas, in TokenLayout token, float baseline, SKColor ink, float alpha, float bloom, float depthBlur, bool desktopHalo)
    {
        var blob = token.Blob!;
        if (desktopHalo)
        {
            _glowPaint.MaskFilter = GetBlur(token.FontSize * 0.09f);
            _glowPaint.Color = SKColors.Black.WithAlpha(ToByte(0.85f * alpha));
            canvas.DrawText(blob, token.X, baseline, _glowPaint);
        }

        if (bloom > 0f)
        {
            // Two-stage optical bloom: a wide soft haze, then a tight hot core hugging the glyphs.
            _glowPaint.MaskFilter = GetBlur(token.FontSize * 0.42f);
            _glowPaint.Color = ink.WithAlpha(ToByte(0.55f * bloom * alpha));
            canvas.DrawText(blob, token.X, baseline, _glowPaint);
            _glowPaint.MaskFilter = GetBlur(token.FontSize * 0.11f);
            _glowPaint.Color = ink.WithAlpha(ToByte(bloom * alpha));
            canvas.DrawText(blob, token.X, baseline, _glowPaint);
        }

        _textPaint.MaskFilter = depthBlur > 0.05f ? GetBlur(depthBlur) : null;
        _textPaint.Color = ink.WithAlpha(ToByte(alpha));
        canvas.DrawText(blob, token.X, baseline, _textPaint);
        _textPaint.MaskFilter = null;
    }

    private void DrawSquiggle(SKCanvas canvas, float x0, float x1, float y, float s, float alpha)
    {
        if (x1 - x0 < 1f)
        {
            return;
        }

        var wave = s * 0.24f;
        var amp = s * 0.055f;
        _squigglePath.Reset();
        _squigglePath.MoveTo(x0, y);
        var up = true;
        for (var x = x0; x < x1; x += wave * 0.5f)
        {
            var nx = MathF.Min(x + (wave * 0.5f), x1);
            _squigglePath.QuadTo((x + nx) * 0.5f, y + (up ? -amp * 2f : amp * 2f), nx, y);
            up = !up;
        }

        _strokePaint.MaskFilter = null;
        _strokePaint.StrokeWidth = MathF.Max(1f, s * 0.045f);
        _strokePaint.Color = SquiggleInk.WithAlpha(ToByte(0.92f * alpha));
        canvas.DrawPath(_squigglePath, _strokePaint);
    }

    private void DrawLintChip(SKCanvas canvas, FontAssetRegistry fonts, float x, float baseline, float s, float alpha)
    {
        var label = GetChipLabel(fonts, s);
        var rect = new SKRect(x, baseline - (s * 0.62f), x + label.Width + (s * 0.62f), baseline + (s * 0.1f));
        _fillPaint.MaskFilter = null;
        _fillPaint.Color = LintBand.WithAlpha(ToByte(0.9f * alpha));
        canvas.DrawRoundRect(rect, s * 0.18f, s * 0.18f, _fillPaint);
        _fillPaint.Color = new SKColor(0x2A, 0x18, 0x02, ToByte(alpha));
        canvas.DrawCircle(rect.Left + (s * 0.2f), rect.MidY, s * 0.1f, _fillPaint);
        DrawBlob(canvas, label, rect.Left + (s * 0.4f), baseline - (s * 0.11f), new SKColor(0x2A, 0x18, 0x02, ToByte(alpha)));
    }

    private void DrawCaret(SKCanvas canvas, FrameRenderPacket packet, FontAssetRegistry fonts, CaretState caret, EditorMetrics m, float opacity, float beat)
    {
        var s = m.FontSize;
        var typing = caret.IsTypingWord || _sinceTyped < CaretSolidAfterTypingSeconds;
        var blink = packet.ReducedMotion || typing
            ? 1f
            : 0.55f + (0.45f * MathF.Cos((float)(_caretClock / CaretBlinkPeriodSeconds * Math.Tau)));
        var alpha = blink * opacity;
        var glow = HarmonizedCaretGlow(packet);
        var x = caret.X + (s * 0.05f);
        var top = caret.BaselineY - (s * 0.9f);
        var rect = new SKRect(x, top, x + MathF.Max(2.5f, s * 0.1f), top + (s * 1.16f));

        // Wide optical bloom: a flat spill along the row, then a soft halo, then the white-hot core.
        _fillPaint.MaskFilter = GetBlur(s * 0.85f);
        _fillPaint.Color = glow.WithAlpha(ToByte((0.26f + (0.14f * beat)) * alpha));
        canvas.DrawOval(new SKRect(x - (s * 2.4f), caret.BaselineY - (s * 0.62f), x + (s * 1.2f), caret.BaselineY + (s * 0.02f)), _fillPaint);

        _fillPaint.MaskFilter = GetBlur(s * 0.42f);
        _fillPaint.Color = glow.WithAlpha(ToByte((0.75f + (0.25f * beat)) * alpha));
        canvas.DrawRoundRect(rect, s * 0.04f, s * 0.04f, _fillPaint);
        canvas.DrawRoundRect(rect, s * 0.04f, s * 0.04f, _fillPaint);

        _fillPaint.MaskFilter = GetBlur(s * 0.12f);
        _fillPaint.Color = glow.WithAlpha(ToByte(0.9f * alpha));
        canvas.DrawRoundRect(rect, s * 0.04f, s * 0.04f, _fillPaint);

        _fillPaint.MaskFilter = null;
        _fillPaint.Color = CaretCore.WithAlpha(ToByte(alpha));
        canvas.DrawRoundRect(rect, s * 0.03f, s * 0.03f, _fillPaint);

        if (caret.IsTypingWord)
        {
            var label = GetTabLabel(fonts, s);
            var badge = new SKRect(x - (s * 0.1f), caret.BaselineY + (s * 0.42f), x + label.Width + (s * 0.3f), caret.BaselineY + (s * 0.82f));
            _fillPaint.Color = TerminalFill.WithAlpha(ToByte(0.92f * opacity));
            canvas.DrawRoundRect(badge, s * 0.08f, s * 0.08f, _fillPaint);
            _strokePaint.MaskFilter = null;
            _strokePaint.StrokeWidth = 1f;
            _strokePaint.Color = GhostInk.WithAlpha(ToByte(0.8f * opacity));
            canvas.DrawRoundRect(badge, s * 0.08f, s * 0.08f, _strokePaint);
            DrawBlob(canvas, label, badge.Left + (s * 0.2f), badge.Bottom - (s * 0.11f), GutterActiveInk.WithAlpha(ToByte(0.85f * opacity)));
        }
    }

    private void DrawTerminal(SKCanvas canvas, FrameRenderPacket packet, FontAssetRegistry fonts, float w, float h, float s)
    {
        var header = EnsureHeader(packet, fonts, s);
        if (header is null)
        {
            return;
        }

        var eased = 1f - MathF.Pow(1f - _terminalReveal, 3f);
        var panelH = MathF.Min(h * 0.3f, s * 4.6f);
        var top = h - (panelH * eased);
        var save = canvas.Save();
        try
        {
            canvas.RotateDegrees(TiltDegrees * 0.5f, w * 0.5f, h);
            var rect = new SKRect(-w * 0.1f, top, w * 1.1f, h + panelH);
            _fillPaint.MaskFilter = null;
            // Same window language as the boot terminal: OLED body, amber top edge with a soft glow, window dots.
            _fillPaint.Color = BootFill.WithAlpha(ToByte(0.96f * eased));
            canvas.DrawRoundRect(rect, s * 0.3f, s * 0.3f, _fillPaint);
            _strokePaint.MaskFilter = null;
            _strokePaint.StrokeWidth = MathF.Max(1f, s * 0.05f);
            _strokePaint.Color = MethodInk.WithAlpha(ToByte(0.55f * eased));
            canvas.DrawLine(rect.Left, top, rect.Right, top, _strokePaint);
            _strokePaint.MaskFilter = GetBlur(s * 0.3f);
            _strokePaint.Color = CaretGlow.WithAlpha(ToByte(0.3f * eased));
            canvas.DrawLine(rect.Left, top, rect.Right, top, _strokePaint);
            _strokePaint.MaskFilter = null;
            _strokePaint.StrokeWidth = 1f;

            var small = header.Small;
            var tabY = top + (small * 1.7f);
            var dotX = w * 0.06f;
            for (var i = 0; i < 3; i++)
            {
                _fillPaint.Color = (i switch { 0 => KeywordInk, 1 => MethodInk, _ => RailGreen }).WithAlpha(ToByte(0.6f * eased));
                canvas.DrawCircle(dotX, tabY - (small * 0.32f), small * 0.24f, _fillPaint);
                dotX += small * 0.8f;
            }

            var x = dotX + (small * 0.9f);
            foreach (var tab in header.TerminalTabs)
            {
                var active = ReferenceEquals(tab, header.TerminalTabs[2]);
                DrawBlob(canvas, tab, x, tabY, (active ? IdentifierInk : ChromeInk).WithAlpha(ToByte((active ? 0.95f : 0.6f) * eased)));
                if (active)
                {
                    _strokePaint.StrokeWidth = MathF.Max(1.5f, small * 0.12f);
                    _strokePaint.Color = MethodInk.WithAlpha(ToByte(0.9f * eased));
                    canvas.DrawLine(x, tabY + (small * 0.45f), x + tab.Width, tabY + (small * 0.45f), _strokePaint);
                }

                x += tab.Width + (small * 1.6f);
            }

            var lineY = tabY + (small * 2.1f);
            DrawBlob(canvas, header.Prompt, w * 0.06f, lineY, MethodInk.WithAlpha(ToByte(0.9f * eased)));
            DrawBlob(canvas, header.Command, (w * 0.06f) + header.Prompt.Width, lineY, IdentifierInk.WithAlpha(ToByte(0.85f * eased)));

            var countdown = GetCountdown(packet, fonts, small);
            if (countdown is not null)
            {
                DrawBlob(canvas, countdown, w * 0.06f, lineY + (small * 1.7f), ChromeInk.WithAlpha(ToByte(0.8f * eased)));
            }
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }

    private void DrawEmbers(SKCanvas canvas, FrameRenderPacket packet, float w, float h, bool foreground)
    {
        if (w < 2f || h < 2f || packet.SurfaceMode is StageRenderSurfaceMode.DesktopOverlay or StageRenderSurfaceMode.ObsBroadcast)
        {
            return;
        }

        var t = (float)_emberClock;
        var unit = MathF.Min(w, h);
        var drift = _camera.Position.X * 0.02f;
        var sway = _camera.SwayX * (foreground ? ForegroundDepth : BackdropDepth);
        foreach (var ember in Embers)
        {
            if (ember.Foreground != foreground)
            {
                continue;
            }

            var y = ((ember.Y - (t * ember.Rise)) % 1.2f + 1.2f) % 1.2f - 0.1f;
            var x = ((ember.X * w) + sway - (drift * ember.Depth) + (MathF.Sin((t * 0.4f) + ember.Phase) * unit * 0.02f)) % (w * 1.1f);
            if (x < -w * 0.05f)
            {
                x += w * 1.1f;
            }

            var radius = unit * ember.Radius;
            var flicker = 0.75f + (0.25f * MathF.Sin((t * 1.7f) + (ember.Phase * 3f)));
            _fillPaint.MaskFilter = GetBlur(radius * (foreground ? 0.9f : 0.55f));
            _fillPaint.Color = EmberInk.WithAlpha(ToByte(ember.Alpha * flicker));
            canvas.DrawCircle(x, y * h, radius, _fillPaint);
        }

        _fillPaint.MaskFilter = null;
    }

    // ------------------------------------------------------------------ layout cache

    private void EnsureLayoutCache(FrameRenderPacket packet, FontAssetRegistry fonts, float fontSize)
    {
        var document = packet.SceneSnapshot.Document ?? packet.PlaybackSnapshot?.Document;
        if (!ReferenceEquals(document, _layoutDocument) || MathF.Abs(fontSize - _layoutFontSize) > 0.01f || !ReferenceEquals(fonts, _fonts))
        {
            if (!ReferenceEquals(document, _layoutDocument))
            {
                _repeatedWords = CodeGlowCodifier.FindRepeatedWords(document);
            }

            ClearLayouts();
            _layoutDocument = document;
            _layoutFontSize = fontSize;
            _fonts = fonts;
        }
    }

    private LineLayout GetLine(LyricLine line, FontAssetRegistry fonts, float fontSize)
    {
        if (_lines.TryGetValue(line.Index, out var cached) && ReferenceEquals(cached.Source, line))
        {
            return cached;
        }

        cached?.Dispose();
        if (_lines.Count > 24)
        {
            EvictFarLines(line.Index);
        }

        var metrics = EditorMetrics.For(fontSize, MeasureCharWidth(fonts, fontSize));
        var layout = LineLayout.Build(line, CodeGlowCodifier.Codify(line, _repeatedWords), fonts, fontSize, metrics.IndentX, withVisualChips: _withVisuals);
        _lines[line.Index] = layout;
        return layout;
    }

    private void EvictFarLines(int around)
    {
        List<int>? stale = null;
        foreach (var key in _lines.Keys)
        {
            if (key < around - (PastLinesShown + 2) || key > around + 2)
            {
                (stale ??= []).Add(key);
            }
        }

        if (stale is null)
        {
            return;
        }

        foreach (var key in stale)
        {
            _lines[key].Dispose();
            _lines.Remove(key);
        }
    }

    private void ClearLayouts()
    {
        foreach (var layout in _lines.Values)
        {
            layout.Dispose();
        }

        _lines.Clear();
        _header?.Dispose();
        _header = null;
        _lineNumbers.Clear();
        _chipLabel?.Dispose();
        _chipLabel = null;
        _tabLabel?.Dispose();
        _tabLabel = null;
        _countdown?.Dispose();
        _countdown = null;
        _terminalCountdownSeconds = -1;
        DisposeIntro();
    }

    private readonly Dictionary<int, ShapedText> _lineNumbers = [];
    private ShapedText? _chipLabel;
    private ShapedText? _tabLabel;
    private ShapedText? _countdown;

    private ShapedText GetLineNumber(int number, FontAssetRegistry fonts, float fontSize)
    {
        if (!_lineNumbers.TryGetValue(number, out var shaped))
        {
            if (_lineNumbers.Count > 64)
            {
                foreach (var stale in _lineNumbers.Values)
                {
                    stale.Dispose();
                }

                _lineNumbers.Clear();
            }

            shaped = ShapedText.Create(number.ToString(CultureInfo.InvariantCulture), fonts, fontSize * 0.62f);
            _lineNumbers[number] = shaped;
        }

        return shaped;
    }

    private ShapedText GetChipLabel(FontAssetRegistry fonts, float fontSize) =>
        _chipLabel ??= ShapedText.Create("ts(6133)", fonts, fontSize * 0.4f);

    private ShapedText GetTabLabel(FontAssetRegistry fonts, float fontSize) =>
        _tabLabel ??= ShapedText.Create("Tab", fonts, fontSize * 0.28f);

    private ShapedText? GetCountdown(FrameRenderPacket packet, FontAssetRegistry fonts, float small)
    {
        var slice = StyleLayoutHelper.ResolveSlice(packet);
        if (slice.TimeUntilNextLine is not { } wait)
        {
            return null;
        }

        var seconds = Math.Max(0, (int)Math.Ceiling(wait.TotalSeconds));
        if (seconds != _terminalCountdownSeconds || _countdown is null)
        {
            _countdown?.Dispose();
            _terminalCountdownSeconds = seconds;
            var label = string.Create(CultureInfo.InvariantCulture, $"  instrumental · next verse in {seconds / 60}:{seconds % 60:00}");
            _countdown = ShapedText.Create(label, fonts, small);
        }

        return _countdown;
    }

    private HeaderLayout? EnsureHeader(FrameRenderPacket packet, FontAssetRegistry fonts, float fontSize)
    {
        var track = packet.SceneSnapshot.Track ?? packet.PlaybackSnapshot?.Track ?? _layoutDocument?.Track;
        var title = track?.NormalizedTitle is { Length: > 0 } normalized ? normalized : track?.RawTitle;
        var artist = track?.PrimaryArtist is { Length: > 0 } primary ? primary : track?.RawArtist;
        if (_header is not null && _header.Matches(title, artist))
        {
            return _header;
        }

        _header?.Dispose();
        _header = HeaderLayout.Build(title, artist, fonts, fontSize);
        return _header;
    }

    // ------------------------------------------------------------------ helpers

    internal static float ResolveFontSize(FrameRenderPacket packet)
    {
        var w = packet.ViewportWidthDip;
        var h = packet.ViewportHeightDip;
        float size;
        if (packet.IsCompactCard)
        {
            size = LayoutMath.Clamp(MathF.Min(w * 0.062f, h * 0.11f), 8f, 28f);
        }
        else if (packet.SurfaceMode is StageRenderSurfaceMode.DesktopOverlay or StageRenderSurfaceMode.ObsBroadcast)
        {
            size = LayoutMath.Clamp(MathF.Min(packet.EffectiveHeroFontSizeDip * 0.78f, h * 0.2f), 12f, 64f);
        }
        else
        {
            var fill = MathF.Min(w * 0.047f, h * 0.085f) * LayoutMath.Clamp(packet.SafeHeroScale, 0.7f, 1.5f);
            size = LayoutMath.Clamp(fill, 14f, 110f);
        }

        // Quantize so resizes do not reshape every line on every pixel of drag.
        return MathF.Round(size * 2f) / 2f;
    }

    private static float RowBaseline(int row, EditorMetrics m) => row * m.Pitch;

    private static SKColor HarmonizedCaretGlow(FrameRenderPacket packet)
    {
        // Lean the caret bloom a little toward the album's warm accent without losing the amber signature.
        var accent = packet.Palette.AccentColor2;
        const float t = 0.2f;
        return new SKColor(
            (byte)(CaretGlow.Red + ((accent.R - CaretGlow.Red) * t)),
            (byte)(CaretGlow.Green + ((accent.G - CaretGlow.Green) * t)),
            (byte)(CaretGlow.Blue + ((accent.B - CaretGlow.Blue) * t)));
    }

    internal static SKColor InkFor(CodeTokenKind kind) => kind switch
    {
        CodeTokenKind.Keyword => KeywordInk,
        CodeTokenKind.Method => MethodInk,
        CodeTokenKind.String => StringInk,
        CodeTokenKind.Punctuation => PunctuationInk,
        _ => IdentifierInk
    };

    private SKMaskFilter GetBlur(float sigma)
    {
        var key = Math.Max(1, (int)MathF.Round(sigma * 4f));
        if (!_blurs.TryGetValue(key, out var filter))
        {
            filter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, key / 4f);
            _blurs[key] = filter;
        }

        return filter;
    }

    private void DrawBlob(SKCanvas canvas, ShapedText text, float x, float baseline, SKColor color)
    {
        if (text.Blob is null || color.Alpha == 0)
        {
            return;
        }

        _textPaint.MaskFilter = null;
        _textPaint.Color = color;
        canvas.DrawText(text.Blob, x, baseline, _textPaint);
    }

    private static float MeasureCharWidth(FontAssetRegistry fonts, float fontSize)
    {
        var font = fonts.GetOrCreateFont(LyricFontId.SystemMono, fontSize, enforceMinOverlayFloor: false);
        var width = font.MeasureText("M");
        return width > 0.1f ? width : fontSize * 0.6f;
    }

    private static float MoveTowards(float value, float target, float step) =>
        value < target ? MathF.Min(target, value + step) : MathF.Max(target, value - step);

    private static byte ToByte(float alpha) => (byte)LayoutMath.Clamp(MathF.Round(alpha * 255f), 0f, 255f);

    private static Ember[] CreateEmbers()
    {
        var random = new Random(0x6C0DE);
        var embers = new Ember[18];
        for (var i = 0; i < embers.Length; i++)
        {
            var foreground = i >= 15;
            embers[i] = new Ember(
                X: (float)random.NextDouble(),
                Y: (float)random.NextDouble() * 1.2f,
                Radius: foreground ? 0.012f + ((float)random.NextDouble() * 0.01f) : 0.0025f + ((float)random.NextDouble() * 0.004f),
                Rise: 0.006f + ((float)random.NextDouble() * 0.014f),
                Phase: (float)(random.NextDouble() * Math.Tau),
                Depth: foreground ? 1.6f : 0.4f + (float)random.NextDouble(),
                Alpha: foreground ? 0.14f : 0.22f + ((float)random.NextDouble() * 0.28f),
                Foreground: foreground);
        }

        return embers;
    }

    private readonly record struct Ember(float X, float Y, float Radius, float Rise, float Phase, float Depth, float Alpha, bool Foreground);

    /// <summary>Editor-space geometry derived from the font size.</summary>
    internal readonly record struct EditorMetrics(float FontSize, float CharWidth, float Pitch, float IndentX, float IndentWidth, float GutterLeft)
    {
        public static EditorMetrics For(float fontSize, float charWidth) => new(
            FontSize: fontSize,
            CharWidth: charWidth,
            Pitch: fontSize * LinePitchEm,
            IndentX: charWidth * 4f,
            IndentWidth: charWidth * 4f,
            GutterLeft: -charWidth * 4.6f);
    }

    /// <summary>A shaped glyph run plus the x offset where each grapheme starts (for clip-based typing).</summary>
    internal sealed class ShapedText : IDisposable
    {
        private ShapedText(SKTextBlob? blob, float width, float[] cuts, float fontSize)
        {
            Blob = blob;
            Width = width;
            Cuts = cuts;
            FontSize = fontSize;
        }

        public SKTextBlob? Blob { get; }

        public float Width { get; }

        /// <summary>Cuts[k] is where grapheme k starts; the last entry is the full advance width.</summary>
        public float[] Cuts { get; }

        public float FontSize { get; }

        public static ShapedText Create(string text, FontAssetRegistry fonts, float fontSize)
        {
            var font = fonts.GetOrCreateFont(LyricFontId.SystemMono, fontSize, enforceMinOverlayFloor: false);
            if (string.IsNullOrEmpty(text))
            {
                return new ShapedText(null, 0f, [0f], fontSize);
            }

            FontAssetRegistry.InspectScriptRequirements(font, text, out var missing, out _);
            if (missing != 0)
            {
                font = fonts.GetOrCreateFallbackFont(fonts.MatchFallbackForCodepoint(missing), fontSize);
            }

            var shaped = fonts.ShapeSynchronized(font.Typeface, text, font);
            var glyphs = shaped.Codepoints;
            var points = shaped.Points;
            if (glyphs is null || points is null || glyphs.Length == 0)
            {
                var fallbackWidth = font.MeasureText(text);
                return new ShapedText(null, fallbackWidth, [0f, fallbackWidth], fontSize);
            }

            var width = float.IsFinite(shaped.Width) && shaped.Width > 0f ? shaped.Width : font.MeasureText(text);
            using var builder = new SKTextBlobBuilder();
            var run = builder.AllocatePositionedRun(font, glyphs.Length);
            var runGlyphs = run.Glyphs;
            var runPositions = run.Positions;
            for (var i = 0; i < glyphs.Length; i++)
            {
                runGlyphs[i] = (ushort)glyphs[i];
                runPositions[i] = points[i];
            }

            var blob = builder.Build();

            // Grapheme starts -> x of the first glyph at or after that character.
            var starts = StringInfo.ParseCombiningCharacters(text);
            var clusters = shaped.Clusters;
            var cuts = new float[starts.Length + 1];
            for (var k = 0; k < starts.Length; k++)
            {
                cuts[k] = width;
                for (var g = 0; g < glyphs.Length; g++)
                {
                    var cluster = clusters is not null && g < clusters.Length ? (int)clusters[g] : g;
                    if (cluster >= starts[k])
                    {
                        cuts[k] = LayoutMath.Clamp(points[g].X, 0f, width);
                        break;
                    }
                }
            }

            cuts[0] = 0f;
            cuts[^1] = width;
            return new ShapedText(blob, width, cuts, fontSize);
        }

        /// <summary>Visible width when <paramref name="reveal"/> of the graphemes are typed (rounded up, so typing starts on the beat).</summary>
        public float CutAt(float reveal)
        {
            if (reveal <= 0f)
            {
                return 0f;
            }

            if (reveal >= 1f)
            {
                return Width;
            }

            var graphemes = Cuts.Length - 1;
            var shown = Math.Clamp((int)MathF.Ceiling(reveal * graphemes), 1, graphemes);
            return Cuts[shown];
        }

        public void Dispose() => Blob?.Dispose();
    }

    internal readonly record struct TokenLayout(
        CodeTokenSpec Spec,
        float X,
        ShapedText Shaped,
        WordVisualMatch? Visual = null)
    {
        public SKTextBlob? Blob => Shaped.Blob;

        public float Width => Shaped.Width;

        public float FontSize => Shaped.FontSize;

        /// <summary>True when this token is followed by a reserved semantic inlay-hint chip.</summary>
        public bool HasChip => Visual is not null;

        public float CutAt(float reveal) => Shaped.CutAt(reveal);
    }

    /// <summary>One codified lyric line, shaped once and revealed by clipping.</summary>
    internal sealed class LineLayout : IDisposable
    {
        private LineLayout(LyricLine source, CodeLineSpec spec, TokenLayout[] tokens, float width)
        {
            Source = source;
            Spec = spec;
            Tokens = tokens;
            Width = width;
        }

        public LyricLine Source { get; }

        public int LineIndex => Source.Index;

        public CodeLineSpec Spec { get; }

        public TokenLayout[] Tokens { get; }

        /// <summary>Editor-space x where the line ends.</summary>
        public float Width { get; }

        public static LineLayout Build(
            LyricLine line,
            CodeLineSpec spec,
            FontAssetRegistry fonts,
            float fontSize,
            float startX,
            bool withVisualChips = false)
        {
            var chips = withVisualChips ? PlanVisualChips(line, spec) : null;
            var tokens = new TokenLayout[spec.Tokens.Length];
            var x = startX;
            for (var i = 0; i < tokens.Length; i++)
            {
                var shaped = ShapedText.Create(spec.Tokens[i].Text, fonts, fontSize);
                var visual = chips is not null ? chips[i] : null;
                tokens[i] = new TokenLayout(spec.Tokens[i], x, shaped, visual);
                x += shaped.Width;

                // The slot is reserved here, before the caret or the camera ever reads a token position.
                if (visual is not null)
                {
                    x += fontSize * VisualChipSlotEm;
                }
            }

            return new LineLayout(line, spec, tokens, x);
        }

        /// <summary>
        /// Decides which sung words of this line get an inlay-hint chip, strongest lexicon matches first. The plan
        /// reads only the lyric line (never the packet), so the cached layout stays identical across seeks,
        /// palettes and visual preferences - the same rule the Dome Grid sticker plan follows.
        /// </summary>
        private static WordVisualMatch?[] PlanVisualChips(LyricLine line, CodeLineSpec spec)
        {
            var chips = new WordVisualMatch?[spec.Tokens.Length];
            if (line.Words.IsEmpty)
            {
                return chips;
            }

            var chosen = new int[VisualChipLimit];
            var scores = new float[VisualChipLimit];
            var count = 0;
            for (var i = 0; i < spec.Tokens.Length; i++)
            {
                var token = spec.Tokens[i];

                // Sung identifiers only: punctuation and the repeated-word pill already carry their own signal.
                if (token.Rule != CodeRevealRule.Word || token.IsPill)
                {
                    continue;
                }

                if (token.WordIndex < 0 || token.WordIndex >= line.Words.Length)
                {
                    continue;
                }

                var word = line.Words[token.WordIndex];
                if (word.Visual is not { } visual || StyleLayoutHelper.IsConnectorWord(word.Text))
                {
                    continue;
                }

                // Exact lexicon hits beat stems and semantic neighbours; ties go to the later (usually stressed) word.
                var score = visual.Confidence + (visual.IsExactMatch ? 1f : 0f);
                if (count < VisualChipLimit)
                {
                    chosen[count] = i;
                    scores[count] = score;
                    count++;
                    continue;
                }

                var weakest = 0;
                for (var slot = 1; slot < VisualChipLimit; slot++)
                {
                    if (scores[slot] <= scores[weakest])
                    {
                        weakest = slot;
                    }
                }

                if (score >= scores[weakest])
                {
                    chosen[weakest] = i;
                    scores[weakest] = score;
                }
            }

            for (var slot = 0; slot < count; slot++)
            {
                chips[chosen[slot]] = line.Words[spec.Tokens[chosen[slot]].WordIndex].Visual;
            }

            return chips;
        }

        public void Dispose()
        {
            foreach (var token in Tokens)
            {
                token.Shaped.Dispose();
            }
        }
    }

    /// <summary>Editor chrome text, shaped once per track and font size.</summary>
    private sealed class HeaderLayout : IDisposable
    {
        private readonly List<ShapedText> _owned = [];

        private HeaderLayout(string? title, string? artist)
        {
            SourceTitle = title;
            SourceArtist = artist;
        }

        public string? SourceTitle { get; }

        public string? SourceArtist { get; }

        public ShapedText Title { get; private set; } = null!;

        public ShapedText Ts { get; private set; } = null!;

        public ShapedText File { get; private set; } = null!;

        public ShapedText Chevron { get; private set; } = null!;

        public ShapedText Function { get; private set; } = null!;

        public ShapedText Prompt { get; private set; } = null!;

        public ShapedText Command { get; private set; } = null!;

        public ShapedText[] TerminalTabs { get; private set; } = [];

        public (ShapedText Text, SKColor Color)[] Signature { get; private set; } = [];

        public float Small { get; private set; }

        public bool Matches(string? title, string? artist) =>
            string.Equals(title, SourceTitle, StringComparison.Ordinal) && string.Equals(artist, SourceArtist, StringComparison.Ordinal);

        public static HeaderLayout Build(string? title, string? artist, FontAssetRegistry fonts, float fontSize)
        {
            var header = new HeaderLayout(title, artist);
            var fn = CodeGlowCodifier.ToFunctionName(title);
            var file = fn + ".ts";
            var small = fontSize * 0.42f;
            var artistLabel = string.IsNullOrWhiteSpace(artist) ? "LYRICPULSE" : artist.Trim().ToUpperInvariant();
            header.Small = small;
            header.Title = header.Own(ShapedText.Create(file + " — " + artistLabel, fonts, small));
            header.Ts = header.Own(ShapedText.Create("TS", fonts, small * 0.85f));
            header.File = header.Own(ShapedText.Create(file, fonts, small));
            header.Chevron = header.Own(ShapedText.Create("›", fonts, small));
            header.Function = header.Own(ShapedText.Create("ƒ " + fn, fonts, small));
            header.Prompt = header.Own(ShapedText.Create("~/" + ArtistSlug(artist) + " $ ", fonts, small));
            header.Command = header.Own(ShapedText.Create("bun run " + file + " --watch", fonts, small));
            header.TerminalTabs =
            [
                header.Own(ShapedText.Create("PROBLEMS", fonts, small * 0.8f)),
                header.Own(ShapedText.Create("OUTPUT", fonts, small * 0.8f)),
                header.Own(ShapedText.Create("TERMINAL", fonts, small * 0.8f)),
                header.Own(ShapedText.Create("CONSOLE", fonts, small * 0.8f))
            ];
            header.Signature =
            [
                (header.Own(ShapedText.Create("async function ", fonts, fontSize)), KeywordInk),
                (header.Own(ShapedText.Create(fn, fonts, fontSize)), MethodInk),
                (header.Own(ShapedText.Create("() {", fonts, fontSize)), PunctuationInk)
            ];
            return header;
        }

        private ShapedText Own(ShapedText text)
        {
            _owned.Add(text);
            return text;
        }

        public void Dispose()
        {
            foreach (var text in _owned)
            {
                text.Dispose();
            }

            _owned.Clear();
        }
    }
}
