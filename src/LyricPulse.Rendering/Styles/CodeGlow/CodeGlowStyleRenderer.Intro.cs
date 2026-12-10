using System.Globalization;
using System.Text;
using LyricPulse.Core.Models;
using LyricPulse.Core.Runtime;
using LyricPulse.Rendering.Fonts;
using LyricPulse.Rendering.Host;
using SkiaSharp;

namespace LyricPulse.Rendering.Styles;

/// <summary>
/// Code Glow's pre-lyric intro: instead of an empty editor, a small tilted terminal boots the song
/// (<c>~/artist → bun run track.ts</c>, then paced status lines and a beat-reactive meter with a countdown),
/// and about <see cref="IntroTransitionSeconds"/> before the first lyric it zooms away while the editor glides
/// up into place, so the caret is already parked on row 1 when the vocal enters.
/// </summary>
public sealed partial class CodeGlowStyleRenderer
{
    /// <summary>How long the terminal-to-editor transition runs before the first lyric line starts.</summary>
    public const double IntroTransitionSeconds = 0.75;

    /// <summary>Intros shorter than this skip the boot terminal and open straight on the editor.</summary>
    public const double MinIntroSeconds = 2.0;

    /// <summary>The boot terminal's gentle tilt (lighter than the editor's).</summary>
    public const float BootTiltDegrees = -2.5f;

    /// <summary>Boot text is shaped once at this size and scaled with the canvas, so resizes never reshape it.</summary>
    private const float BootRefSize = 20f;

    private const int BootMeterBars = 14;

    private static readonly SKColor BootFill = new(0x0E, 0x0F, 0x15);

    private readonly SKPaint _layerPaint = new() { IsAntialias = true };
    private BootLayout? _boot;
    private ShapedText? _bootCountdown;
    private int _bootCountdownSeconds = -1;
    private int _lastIntroCountdown = -1;
    private IntroState _frameIntro = IntroState.Inactive;

    /// <summary>Where the song is relative to its first lyric.</summary>
    /// <param name="IsActive">The boot terminal is on screen (pre-lyric intro, or lyrics still loading).</param>
    /// <param name="Elapsed">Seconds since the track started.</param>
    /// <param name="Lead">When the first lyric line starts (0 when there are no timed lyrics yet).</param>
    /// <param name="EditorReveal">0 = terminal only, 1 = editor only; ramps over the last <see cref="IntroTransitionSeconds"/>.</param>
    /// <param name="HasLyrics">Timed lyrics are loaded.</param>
    /// <param name="LineCount">How many lyric lines the song has.</param>
    /// <param name="ShowTerminal">Draw the boot terminal (false when there are no lyrics to wait for: the router's missing-lyrics note speaks then).</param>
    internal readonly record struct IntroState(bool IsActive, double Elapsed, double Lead, float EditorReveal, bool HasLyrics, int LineCount, bool ShowTerminal = true)
    {
        public static IntroState Inactive => new(false, 0.0, 0.0, 1f, true, 0);

        /// <summary>Whole seconds until the first lyric, or -1 when no countdown applies.</summary>
        public int CountdownSeconds => IsActive && HasLyrics && Lead > Elapsed ? (int)Math.Ceiling(Lead - Elapsed) : -1;
    }

    /// <summary>How far each boot line has appeared (0..1).</summary>
    internal readonly record struct BootReveal(float Command, float Audio, float Lyrics, float Meter)
    {
        public static BootReveal All => new(1f, 1f, 1f, 1f);
    }

    internal static IntroState ResolveIntro(FrameRenderPacket packet, ActiveLyricSlice slice)
    {
        var document = packet.SceneSnapshot.Document ?? packet.PlaybackSnapshot?.Document;
        var position = Math.Max(0.0, packet.SceneSnapshot.EffectivePosition.TotalSeconds);
        if (document is null || document.Lines.IsDefaultOrEmpty)
        {
            // Nothing to type: never an empty editor. While lyrics load the terminal waits (and says so); when there are
            // none (not found, plain-only, instrumental) the router's missing-lyrics note is left on its own.
            var status = packet.PlaybackSnapshot?.LyricsStatus;
            var loading = status is null or LyricsStatus.Loading;
            return new IntroState(true, position, 0.0, 0f, false, 0, ShowTerminal: loading);
        }

        if (document.TimingKind is TimingKind.None or TimingKind.PlainUnsynced ||
            slice.CurrentLine is not null ||
            slice.PreviousLine is not null)
        {
            return IntroState.Inactive;
        }

        var lead = document.Lines[0].StartTime.TotalSeconds;
        if (lead < MinIntroSeconds || position >= lead)
        {
            return IntroState.Inactive;
        }

        var reveal = (position - (lead - IntroTransitionSeconds)) / IntroTransitionSeconds;
        return new IntroState(true, position, lead, (float)Math.Clamp(reveal, 0.0, 1.0), true, document.Lines.Length);
    }

    /// <summary>
    /// Boot pacing: the command types in first, then the status lines and the meter follow. The whole sequence
    /// compresses to fit short intros so nothing is cut off mid-line by the transition. Reduced Motion shows it all at once.
    /// </summary>
    internal static BootReveal ResolveBootReveal(double elapsed, double lead, bool reducedMotion)
    {
        if (reducedMotion)
        {
            return BootReveal.All;
        }

        var available = lead <= 0.0 ? 3.2 : Math.Max(0.6, lead - IntroTransitionSeconds);
        var k = Math.Min(1.0, available / 3.2);
        var commandStart = 0.15 * k;
        var commandEnd = commandStart + (1.1 * k);
        return new BootReveal(
            Ramp(elapsed, commandStart, commandEnd),
            Ramp(elapsed, commandEnd + (0.30 * k), commandEnd + (0.52 * k)),
            Ramp(elapsed, commandEnd + (0.75 * k), commandEnd + (0.97 * k)),
            Ramp(elapsed, commandEnd + (1.20 * k), commandEnd + (1.45 * k)));
    }

    /// <summary>The active-row highlight only exists while a lyric line is being typed.</summary>
    internal static bool ShouldDrawActiveBand(in CaretState caret) => caret.Line is not null;

    /// <summary><c>abhijay-sharma</c>: a short lower-case folder name for the artist.</summary>
    internal static string ArtistSlug(string? artist)
    {
        var builder = new StringBuilder(16);
        var dash = false;
        foreach (var c in artist ?? string.Empty)
        {
            if (char.IsLetterOrDigit(c))
            {
                if (dash && builder.Length > 0)
                {
                    builder.Append('-');
                }

                builder.Append(char.ToLowerInvariant(c));
                dash = false;
            }
            else
            {
                dash = true;
            }

            if (builder.Length >= 16)
            {
                break;
            }
        }

        return builder.Length == 0 ? "lyricpulse" : builder.ToString().TrimEnd('-');
    }

    private static float Ramp(double t, double start, double end) =>
        end <= start ? (t >= start ? 1f : 0f) : (float)Math.Clamp((t - start) / (end - start), 0.0, 1.0);

    private static float EaseInOutCubic(float t) =>
        t < 0.5f ? 4f * t * t * t : 1f - (MathF.Pow((-2f * t) + 2f, 3f) / 2f);

    private static float EaseInOutCubicSlope(float t) =>
        t < 0.5f ? 12f * t * t : 3f * MathF.Pow((-2f * t) + 2f, 2f);

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        var t = LayoutMath.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    /// <summary>Editor fade and glide for the current intro frame.</summary>
    private static (float Alpha, float Scale, float GlideY) EditorIntroPose(IntroState intro, bool reduced, float h)
    {
        if (!intro.IsActive)
        {
            return (1f, 1f, 0f);
        }

        var r = intro.EditorReveal;
        if (reduced)
        {
            return (r, 1f, 0f);
        }

        var e = EaseInOutCubic(r);
        return (SmoothStep(0.1f, 0.6f, r), 0.86f + (0.14f * e), h * 0.22f * (1f - e));
    }

    /// <summary>Terminal fade, zoom and lift for the current intro frame.</summary>
    private static (float Alpha, float Zoom, float LiftY) TerminalIntroPose(IntroState intro, bool reduced, float h)
    {
        var r = intro.EditorReveal;
        if (reduced)
        {
            return (1f - r, 1f, 0f);
        }

        var e = EaseInOutCubic(r);
        return (1f - SmoothStep(0.15f, 0.8f, r), 1f + (0.6f * e), -h * 0.16f * e);
    }

    /// <summary>Vertical on-screen speed (DIP/s) of the editor glide, fed to the directional motion blur.</summary>
    private static float IntroGlideVelocity(IntroState intro, bool reduced, float h) =>
        !intro.IsActive || reduced || intro.EditorReveal <= 0f || intro.EditorReveal >= 1f
            ? 0f
            : -h * 0.22f * EaseInOutCubicSlope(intro.EditorReveal) / (float)IntroTransitionSeconds;

    private bool AdvanceIntro(FrameRenderPacket packet, ActiveLyricSlice slice)
    {
        var intro = ResolveIntro(packet, slice);
        var countdown = intro.CountdownSeconds;
        var countdownChanged = countdown != _lastIntroCountdown;
        _lastIntroCountdown = countdown;
        return countdownChanged || (intro.IsActive && intro.EditorReveal is > 0f and < 1f);
    }

    private void DrawBootTerminal(SKCanvas canvas, FrameRenderPacket packet, FontAssetRegistry fonts, IntroState intro, float w, float h, float s, float opacity)
    {
        var reduced = packet.ReducedMotion;
        var (poseAlpha, zoom, liftY) = TerminalIntroPose(intro, reduced, h);
        var alpha = poseAlpha * opacity;
        if (alpha <= 0.004f)
        {
            return;
        }

        var boot = EnsureBoot(packet, fonts, intro);
        var reveal = ResolveBootReveal(intro.Elapsed, intro.Lead, reduced);
        var desktop = packet.SurfaceMode is StageRenderSurfaceMode.DesktopOverlay or StageRenderSurfaceMode.ObsBroadcast;
        var availW = desktop ? w * 0.86f : w * 0.88f;
        var availH = desktop ? h * 0.80f : h * 0.70f;
        var k = MathF.Min(s * 0.62f / BootRefSize, MathF.Min(availW / boot.Width, availH / boot.Height));
        var beat = reduced ? 0f : LayoutMath.Clamp(packet.EffectiveAudioMetrics.BeatPulse, 0f, 1f);
        var R = BootRefSize;

        var save = canvas.Save();
        try
        {
            canvas.Translate(w * 0.5f, (h * (desktop ? 0.5f : 0.47f)) + liftY);
            canvas.RotateDegrees(BootTiltDegrees);
            canvas.Scale(k * zoom);
            canvas.Translate(-boot.Width * 0.5f, -boot.Height * 0.5f);
            var hairline = 1f / MathF.Max(0.05f, k * zoom);
            var window = new SKRect(0f, 0f, boot.Width, boot.Height);
            var radius = R * 0.7f;

            // Floating window: warm under-glow, OLED body, hairline border, amber top edge.
            _fillPaint.Shader = null;
            _fillPaint.MaskFilter = GetBlur(R * 1.6f);
            _fillPaint.Color = CaretGlow.WithAlpha(ToByte((0.10f + (0.06f * beat)) * alpha));
            canvas.DrawRoundRect(new SKRect(window.Left + R, window.Top + (R * 1.2f), window.Right - R, window.Bottom + (R * 0.8f)), radius, radius, _fillPaint);
            _fillPaint.MaskFilter = null;
            _fillPaint.Color = BootFill.WithAlpha(ToByte(0.96f * alpha));
            canvas.DrawRoundRect(window, radius, radius, _fillPaint);

            _strokePaint.MaskFilter = null;
            _strokePaint.StrokeWidth = hairline;
            _strokePaint.Color = SKColors.White.WithAlpha(ToByte(0.09f * alpha));
            canvas.DrawRoundRect(window, radius, radius, _strokePaint);
            _strokePaint.StrokeWidth = MathF.Max(hairline, R * 0.06f);
            _strokePaint.Color = MethodInk.WithAlpha(ToByte(0.55f * alpha));
            canvas.DrawLine(radius, 0f, boot.Width - radius, 0f, _strokePaint);
            _strokePaint.MaskFilter = GetBlur(R * 0.3f);
            _strokePaint.Color = CaretGlow.WithAlpha(ToByte(0.35f * alpha));
            canvas.DrawLine(radius, 0f, boot.Width - radius, 0f, _strokePaint);
            _strokePaint.MaskFilter = null;

            // Title bar: three quiet window dots, centred title, separator.
            var barMid = BootLayout.TitleBarHeight * 0.5f;
            var dotX = BootLayout.PadX;
            for (var i = 0; i < 3; i++)
            {
                var dot = i switch { 0 => KeywordInk, 1 => MethodInk, _ => RailGreen };
                _fillPaint.Color = dot.WithAlpha(ToByte(0.62f * alpha));
                canvas.DrawCircle(dotX, barMid, R * 0.26f, _fillPaint);
                dotX += R * 0.82f;
            }

            DrawBlob(canvas, boot.Title, (boot.Width - boot.Title.Width) * 0.5f, barMid + (R * 0.28f), ChromeInk.WithAlpha(ToByte(0.75f * alpha)));
            _strokePaint.StrokeWidth = hairline;
            _strokePaint.Color = SKColors.White.WithAlpha(ToByte(0.06f * alpha));
            canvas.DrawLine(0f, BootLayout.TitleBarHeight, boot.Width, BootLayout.TitleBarHeight, _strokePaint);

            // Line 1: the command, typed left to right behind the blazing caret.
            var x0 = BootLayout.PadX;
            var commandY = BootLayout.BootRow(0);
            var caretX = DrawSegments(canvas, boot.Command, boot.CommandGraphemes, reveal.Command, x0, commandY, alpha, bloom: 0.55f + (0.25f * beat));
            var typing = reveal.Command < 1f;
            DrawBootCaret(canvas, packet, caretX + (R * 0.08f), commandY, alpha, typing, beat);

            // Status lines slide up a touch as they appear.
            DrawStatusRow(canvas, boot.Audio, boot.AudioGraphemes, reveal.Audio, x0, BootLayout.BootRow(1), alpha);
            DrawStatusRow(canvas, boot.Lyrics, boot.LyricsGraphemes, reveal.Lyrics, x0, BootLayout.BootRow(2), alpha);

            // Meter row: beat-reactive bars and a quiet tabular countdown.
            if (reveal.Meter > 0f)
            {
                var meterAlpha = alpha * EaseOut(reveal.Meter);
                var meterY = BootLayout.BootRow(3);
                var meterRight = DrawMeter(canvas, packet, x0, meterY, meterAlpha, reduced, beat);
                var countdown = GetBootCountdown(fonts, intro.CountdownSeconds);
                if (countdown is not null)
                {
                    DrawBlob(canvas, countdown, meterRight + (R * 0.9f), meterY, ChromeInk.WithAlpha(ToByte(0.82f * meterAlpha)));
                }
            }
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }

    private void DrawStatusRow(SKCanvas canvas, (ShapedText Text, SKColor Color)[] row, int graphemes, float reveal, float x, float baseline, float alpha)
    {
        if (reveal <= 0f)
        {
            return;
        }

        var eased = EaseOut(reveal);
        DrawSegments(canvas, row, graphemes, 1f, x, baseline + (BootRefSize * 0.35f * (1f - eased)), alpha * eased, bloom: 0.3f);
    }

    /// <summary>Draws coloured segments with the first <paramref name="reveal"/> of their graphemes shown; returns the x after the last shown glyph.</summary>
    private float DrawSegments(SKCanvas canvas, (ShapedText Text, SKColor Color)[] segments, int totalGraphemes, float reveal, float x, float baseline, float alpha, float bloom)
    {
        if (reveal <= 0f || alpha <= 0.004f)
        {
            return x;
        }

        var shown = reveal >= 1f ? totalGraphemes : Math.Clamp((int)MathF.Ceiling(reveal * totalGraphemes), 1, totalGraphemes);
        foreach (var (text, color) in segments)
        {
            var graphemes = text.Cuts.Length - 1;
            if (shown <= 0 || graphemes <= 0)
            {
                break;
            }

            var visible = Math.Min(shown, graphemes);
            var width = text.Cuts[visible];
            var clipped = visible < graphemes;
            var save = canvas.Save();
            try
            {
                if (clipped)
                {
                    canvas.ClipRect(new SKRect(x - BootRefSize, baseline - (BootRefSize * 2f), x + width, baseline + BootRefSize), SKClipOperation.Intersect, antialias: false);
                }

                if (bloom > 0f && text.Blob is not null)
                {
                    _glowPaint.MaskFilter = GetBlur(BootRefSize * 0.32f);
                    _glowPaint.Color = color.WithAlpha(ToByte(0.6f * bloom * alpha));
                    canvas.DrawText(text.Blob, x, baseline, _glowPaint);
                    _glowPaint.MaskFilter = null;
                }

                DrawBlob(canvas, text, x, baseline, color.WithAlpha(ToByte(alpha * (color.Alpha / 255f))));
            }
            finally
            {
                canvas.RestoreToCount(save);
            }

            x += width;
            shown -= visible;
        }

        return x;
    }

    private void DrawBootCaret(SKCanvas canvas, FrameRenderPacket packet, float x, float baseline, float alpha, bool typing, float beat)
    {
        var R = BootRefSize;
        var blink = packet.ReducedMotion || typing
            ? 1f
            : 0.55f + (0.45f * MathF.Cos((float)(_caretClock / CaretBlinkPeriodSeconds * Math.Tau)));
        var a = blink * alpha;
        var glow = HarmonizedCaretGlow(packet);
        var rect = new SKRect(x, baseline - (R * 0.92f), x + (R * 0.11f), baseline + (R * 0.22f));

        _fillPaint.MaskFilter = GetBlur(R * 0.8f);
        _fillPaint.Color = glow.WithAlpha(ToByte((0.28f + (0.14f * beat)) * a));
        canvas.DrawOval(new SKRect(x - (R * 2.2f), baseline - (R * 0.7f), x + (R * 1.1f), baseline + (R * 0.05f)), _fillPaint);
        _fillPaint.MaskFilter = GetBlur(R * 0.4f);
        _fillPaint.Color = glow.WithAlpha(ToByte((0.8f + (0.2f * beat)) * a));
        canvas.DrawRoundRect(rect, R * 0.04f, R * 0.04f, _fillPaint);
        _fillPaint.MaskFilter = GetBlur(R * 0.12f);
        _fillPaint.Color = glow.WithAlpha(ToByte(0.9f * a));
        canvas.DrawRoundRect(rect, R * 0.04f, R * 0.04f, _fillPaint);
        _fillPaint.MaskFilter = null;
        _fillPaint.Color = CaretCore.WithAlpha(ToByte(a));
        canvas.DrawRoundRect(rect, R * 0.03f, R * 0.03f, _fillPaint);
    }

    /// <summary>Equalizer bars driven by the live spectrum (or a soft synthetic pulse when no audio is captured); returns the right edge.</summary>
    private float DrawMeter(SKCanvas canvas, FrameRenderPacket packet, float x, float baseline, float alpha, bool reduced, float beat)
    {
        var R = BootRefSize;
        var barW = R * 0.3f;
        var gap = R * 0.2f;
        var maxH = R * 1.05f;
        var metrics = packet.EffectiveAudioMetrics;
        var bands = metrics.SpectrumBands;
        var live = metrics.IsLiveAudioActive && !bands.IsDefaultOrEmpty;
        var t = (float)_emberClock;

        for (var i = 0; i < BootMeterBars; i++)
        {
            float level;
            if (live)
            {
                var band = bands[Math.Min(bands.Length - 1, i * bands.Length / BootMeterBars)];
                level = LayoutMath.Clamp(band * (0.8f + (0.5f * beat)), 0f, 1f);
            }
            else if (reduced)
            {
                level = 0.28f + (0.18f * MathF.Sin(i * 1.3f));
            }
            else
            {
                level = 0.3f + (0.22f * MathF.Sin((t * 3.1f) + (i * 0.73f))) + (0.12f * MathF.Sin((t * 5.3f) + (i * 1.9f)));
                level = LayoutMath.Clamp(level * (0.75f + (0.55f * beat)), 0.06f, 1f);
            }

            var barH = MathF.Max(R * 0.12f, maxH * level);
            var bx = x + (i * (barW + gap));
            var rect = new SKRect(bx, baseline - barH, bx + barW, baseline);
            var color = Lerp(MethodInk, KeywordInk, level);

            _fillPaint.MaskFilter = GetBlur(R * 0.28f);
            _fillPaint.Color = color.WithAlpha(ToByte(0.5f * alpha));
            canvas.DrawRoundRect(rect, barW * 0.4f, barW * 0.4f, _fillPaint);
            _fillPaint.MaskFilter = null;
            _fillPaint.Color = color.WithAlpha(ToByte(0.95f * alpha));
            canvas.DrawRoundRect(rect, barW * 0.4f, barW * 0.4f, _fillPaint);
        }

        return x + (BootMeterBars * (barW + gap)) - gap;
    }

    private static SKColor Lerp(SKColor a, SKColor b, float t) => new(
        (byte)(a.Red + ((b.Red - a.Red) * t)),
        (byte)(a.Green + ((b.Green - a.Green) * t)),
        (byte)(a.Blue + ((b.Blue - a.Blue) * t)));

    private static float EaseOut(float t) => 1f - MathF.Pow(1f - LayoutMath.Clamp(t, 0f, 1f), 3f);

    private ShapedText? GetBootCountdown(FontAssetRegistry fonts, int seconds)
    {
        if (seconds <= 0)
        {
            return null;
        }

        if (seconds != _bootCountdownSeconds || _bootCountdown is null)
        {
            _bootCountdown?.Dispose();
            _bootCountdownSeconds = seconds;
            var label = seconds < 60
                ? string.Create(CultureInfo.InvariantCulture, $"starts in {seconds}s…")
                : string.Create(CultureInfo.InvariantCulture, $"starts in {seconds / 60}:{seconds % 60:00}…");
            _bootCountdown = ShapedText.Create(label, fonts, BootRefSize * 0.9f);
        }

        return _bootCountdown;
    }

    private BootLayout EnsureBoot(FrameRenderPacket packet, FontAssetRegistry fonts, IntroState intro)
    {
        var track = packet.SceneSnapshot.Track ?? packet.PlaybackSnapshot?.Track ?? _layoutDocument?.Track;
        var title = track?.NormalizedTitle is { Length: > 0 } normalized ? normalized : track?.RawTitle;
        var artist = track?.PrimaryArtist is { Length: > 0 } primary ? primary : track?.RawArtist;
        var key = new BootKey(title, artist, intro.HasLyrics, intro.LineCount);
        if (_boot is not null && _boot.Key == key)
        {
            return _boot;
        }

        _boot?.Dispose();
        _boot = BootLayout.Build(key, fonts);
        return _boot;
    }

    private void DisposeIntro()
    {
        _boot?.Dispose();
        _boot = null;
        _bootCountdown?.Dispose();
        _bootCountdown = null;
        _bootCountdownSeconds = -1;
    }

    private readonly record struct BootKey(string? Title, string? Artist, bool HasLyrics, int LineCount);

    /// <summary>Shaped boot terminal text (at <see cref="BootRefSize"/>) and its window size.</summary>
    private sealed class BootLayout : IDisposable
    {
        public const float PadX = BootRefSize * 1.4f;
        public const float TitleBarHeight = BootRefSize * 1.9f;
        private const float RowPitch = BootRefSize * 1.7f;
        private const float FirstRow = TitleBarHeight + (BootRefSize * 2.0f);

        private readonly List<ShapedText> _owned = [];

        private BootLayout(BootKey key) => Key = key;

        public BootKey Key { get; }

        public ShapedText Title { get; private set; } = null!;

        public (ShapedText Text, SKColor Color)[] Command { get; private set; } = [];

        public (ShapedText Text, SKColor Color)[] Audio { get; private set; } = [];

        public (ShapedText Text, SKColor Color)[] Lyrics { get; private set; } = [];

        public int CommandGraphemes { get; private set; }

        public int AudioGraphemes { get; private set; }

        public int LyricsGraphemes { get; private set; }

        public float Width { get; private set; }

        public float Height { get; private set; }

        public static float BootRow(int row) => FirstRow + (row * RowPitch);

        public static BootLayout Build(BootKey key, FontAssetRegistry fonts)
        {
            var layout = new BootLayout(key);
            var fn = CodeGlowCodifier.ToFunctionName(key.Title);
            var artist = string.IsNullOrWhiteSpace(key.Artist) ? "LyricPulse" : key.Artist.Trim();
            if (artist.Length > 22)
            {
                artist = artist[..21].TrimEnd() + "…";
            }

            layout.Title = layout.Own("zsh — lyricpulse", fonts, BootRefSize * 0.78f);
            layout.Command =
            [
                (layout.Own("~/" + ArtistSlug(key.Artist), fonts), MethodInk),
                (layout.Own(" → ", fonts), PunctuationInk),
                (layout.Own("bun ", fonts), KeywordInk),
                (layout.Own("run ", fonts), IdentifierInk),
                (layout.Own(fn + ".ts", fonts), StringInk)
            ];
            layout.Audio =
            [
                (layout.Own("✓", fonts), RailGreen),
                (layout.Own(" audio linked · ", fonts), IdentifierInk.WithAlpha(190)),
                (layout.Own(artist, fonts), MethodInk)
            ];
            layout.Lyrics = key.HasLyrics
                ?
                [
                    (layout.Own("✓", fonts), RailGreen),
                    (layout.Own(" lyrics synced · ", fonts), IdentifierInk.WithAlpha(190)),
                    (layout.Own(key.LineCount.ToString(CultureInfo.InvariantCulture) + (key.LineCount == 1 ? " line" : " lines"), fonts), PillInk)
                ]
                :
                [
                    (layout.Own("…", fonts), MethodInk),
                    (layout.Own(" listening for lyrics", fonts), IdentifierInk.WithAlpha(190))
                ];

            layout.CommandGraphemes = Graphemes(layout.Command);
            layout.AudioGraphemes = Graphemes(layout.Audio);
            layout.LyricsGraphemes = Graphemes(layout.Lyrics);

            var meterWidth = (BootMeterBars * BootRefSize * 0.5f) + (BootRefSize * 0.9f) + (BootRefSize * 0.9f * 0.6f * 14f);
            var content = MathF.Max(
                MathF.Max(Widest(layout.Command), Widest(layout.Audio)),
                MathF.Max(Widest(layout.Lyrics), meterWidth));
            layout.Width = MathF.Max(content + (BootRefSize * 1.5f), BootRefSize * 0.6f * 30f) + (PadX * 2f);
            layout.Height = BootRow(3) + (BootRefSize * 1.4f);
            return layout;
        }

        private static int Graphemes((ShapedText Text, SKColor Color)[] segments)
        {
            var total = 0;
            foreach (var (text, _) in segments)
            {
                total += text.Cuts.Length - 1;
            }

            return total;
        }

        private static float Widest((ShapedText Text, SKColor Color)[] segments)
        {
            var width = 0f;
            foreach (var (text, _) in segments)
            {
                width += text.Width;
            }

            return width;
        }

        private ShapedText Own(string text, FontAssetRegistry fonts, float size = BootRefSize)
        {
            var shaped = ShapedText.Create(text, fonts, size);
            _owned.Add(shaped);
            return shaped;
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
