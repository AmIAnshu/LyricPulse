using SkiaSharp;

namespace LyricPulse.Rendering.Styles;

/// <summary>
/// Style #12 Dome Grid world-space camera: an underdamped (ζ≈0.78) spring whip-pan that snaps word to word
/// and sweeps briskly across open grid space between phrases, plus damped zoom and roll (tilt) springs.
/// Integrated with fixed 1/240 s semi-implicit Euler substeps so 30–240 Hz hosts produce identical motion.
/// </summary>
public sealed class DomeGridCamera
{
    public const float PanOmega = 13.0f;
    public const float PanZeta = 0.78f;
    public const float ZoomOmega = 9.0f;
    public const float ZoomZeta = 0.92f;
    public const float TiltOmega = 7.5f;
    public const float TiltZeta = 0.72f;
    public const float MinZoom = 0.25f;
    public const float MaxZoom = 4.0f;

    /// <summary>Fraction of the effective zoom pulled back at full whip speed (lens breathes out during sweeps).</summary>
    public const float WhipZoomDipMax = 0.32f;

    /// <summary>
    /// Zoom dip allowed while returning to the top of the sheet: the lens holds the framing it carries through
    /// the longest pan in the style, so the ending never reads as a pull-back.
    /// </summary>
    public const float ClosingZoomDipMax = 0.02f;

    /// <summary>
    /// On-screen speed (DIP/s) the song-end return is budgeted to. <see cref="BeginClosingPan"/> solves the
    /// return's spring rate from the distance still to travel at the lens currently carried, so the longest trip
    /// across the phrase sheet moves at about the same speed as a short hop home instead of the same spring
    /// rate — which would turn a whole-sheet return into a whoosh.
    /// </summary>
    public const float ClosingPeakScreenSpeed = 5200f;

    /// <summary>
    /// Peak velocity of a critically damped spring released from rest, as a fraction of ω × distance (e⁻¹).
    /// Inverts <see cref="ClosingPeakScreenSpeed"/> into a spring rate.
    /// </summary>
    public const float ClosingPeakVelocityFactor = 0.368f;

    /// <summary>Slowest return rate: a whole-sheet sweep still finishes inside the outro.</summary>
    public const float ClosingPanOmegaMin = 1.1f;

    /// <summary>Fastest return rate: a short hop home stays a glide, not a between-phrase whip.</summary>
    public const float ClosingPanOmegaMax = 4.0f;

    /// <summary>Critical damping for the return: the camera never swings past the top of the sheet.</summary>
    public const float ClosingPanZeta = 1.0f;

    private const float SubstepSeconds = 1f / 240f;
    private const float MaxFrameSeconds = 0.1f;

    private SKPoint _targetPosition;
    private float _targetZoom = 1f;
    private float _targetTilt;

    /// <summary>
    /// True while <see cref="Step"/> is travelling to the target as a song-end return (soft glide + held
    /// framing). Set when <see cref="BeginClosingPan"/> arms a Step, cleared as soon as a Step is not armed or
    /// the camera lands.
    /// </summary>
    private bool _closingReturn;

    /// <summary>One-shot arm consumed by the next <see cref="Step"/>; the director re-arms it every frame the camera aims the return.</summary>
    private bool _closingPanArmed;

    /// <summary>Spring rate solved for the current return (see <see cref="SolveClosingPanOmega"/>); unused outside a return.</summary>
    private float _closingPanOmega = ClosingPanOmegaMax;

    public SKPoint Position { get; private set; }

    /// <summary>World units per second.</summary>
    public SKPoint Velocity { get; private set; }

    public float Zoom { get; private set; } = 1f;

    public float ZoomVelocity { get; private set; }

    public float TiltDegrees { get; private set; }

    public float TiltVelocity { get; private set; }

    public SKPoint TargetPosition => _targetPosition;

    public float TargetZoom => _targetZoom;

    public bool IsAtRest =>
        Distance(Position, _targetPosition) < 0.5f &&
        Velocity.Length < 2.0f &&
        MathF.Abs(Zoom - _targetZoom) < 0.002f &&
        MathF.Abs(ZoomVelocity) < 0.01f &&
        MathF.Abs(TiltDegrees - _targetTilt) < 0.05f &&
        MathF.Abs(TiltVelocity) < 0.2f;

    /// <summary>True while <see cref="Step"/> is travelling as the song-end return (eased glide, held framing).</summary>
    public bool IsClosingReturn => _closingReturn;

    /// <summary>
    /// On-screen velocity (DIP/s) of world content caused by camera travel: opposite to the camera
    /// direction, scaled by zoom and rotated by the camera roll. Feeds <c>DirectionalMotionBlur13.sksl</c>.
    /// </summary>
    public SKPoint ScreenVelocityDip
    {
        get
        {
            var rad = -TiltDegrees * (MathF.PI / 180f);
            var (sin, cos) = MathF.SinCos(rad);
            var vx = -Velocity.X * Zoom;
            var vy = -Velocity.Y * Zoom;
            return new SKPoint((vx * cos) - (vy * sin), (vx * sin) + (vy * cos));
        }
    }

    public void SnapTo(SKPoint position, float zoom, float tiltDegrees)
    {
        _targetPosition = position;
        _targetZoom = LayoutMath.Clamp(Sanitize(zoom, 1f), MinZoom, MaxZoom);
        _targetTilt = Sanitize(tiltDegrees, 0f);
        Position = position;
        Velocity = SKPoint.Empty;
        Zoom = _targetZoom;
        ZoomVelocity = 0f;
        TiltDegrees = _targetTilt;
        TiltVelocity = 0f;
        _closingPanArmed = false;
        _closingReturn = false;
    }
    public void SetTarget(SKPoint position, float zoom, float tiltDegrees)
    {
        if (float.IsFinite(position.X) && float.IsFinite(position.Y))
        {
            _targetPosition = position;
        }

        _targetZoom = LayoutMath.Clamp(Sanitize(zoom, _targetZoom), MinZoom, MaxZoom);
        _targetTilt = Sanitize(tiltDegrees, _targetTilt);
    }

    /// <summary>
    /// Arms the song-end return for the next <see cref="Step"/>: the target (the top of the phrase sheet) is
    /// travelled to with a soft, critically damped glide whose rate is solved from the distance left to cover, and
    /// the lens keeps the framing it already carries for the whole move. The arm is one-shot — the director
    /// re-arms it on every frame it aims the return, and it self-clears as soon as the camera lands.
    /// </summary>
    public void BeginClosingPan() => _closingPanArmed = true;

    public void Step(float deltaSeconds)
    {
        var wasReturning = _closingReturn;
        _closingReturn = _closingPanArmed;
        _closingPanArmed = false;
        if (_closingReturn && !wasReturning)
        {
            // Solved once, for the distance the whole trip has to cover. Re-solving per frame would chase a
            // shrinking distance and speed the camera up into the arrival instead of easing it to a stop.
            _closingPanOmega = SolveClosingPanOmega();
        }

        var panOmega = _closingReturn ? _closingPanOmega : PanOmega;
        var panZeta = _closingReturn ? ClosingPanZeta : PanZeta;

        var remaining = LayoutMath.Clamp(float.IsFinite(deltaSeconds) ? deltaSeconds : 0f, 0f, MaxFrameSeconds);
        while (remaining > 1e-6f)
        {
            var h = MathF.Min(SubstepSeconds, remaining);
            remaining -= h;

            var ax = SpringAccel(Position.X, Velocity.X, _targetPosition.X, panOmega, panZeta);
            var ay = SpringAccel(Position.Y, Velocity.Y, _targetPosition.Y, panOmega, panZeta);
            Velocity = new SKPoint(Velocity.X + (ax * h), Velocity.Y + (ay * h));
            Position = new SKPoint(Position.X + (Velocity.X * h), Position.Y + (Velocity.Y * h));

            ZoomVelocity += SpringAccel(Zoom, ZoomVelocity, _targetZoom, ZoomOmega, ZoomZeta) * h;
            Zoom = LayoutMath.Clamp(Zoom + (ZoomVelocity * h), MinZoom, MaxZoom);

            TiltVelocity += SpringAccel(TiltDegrees, TiltVelocity, _targetTilt, TiltOmega, TiltZeta) * h;
            TiltDegrees += TiltVelocity * h;
        }

        if (IsAtRest)
        {
            Position = _targetPosition;
            Velocity = SKPoint.Empty;
            Zoom = _targetZoom;
            ZoomVelocity = 0f;
            TiltDegrees = _targetTilt;
            TiltVelocity = 0f;
            _closingReturn = false;
        }
    }

    /// <summary>
    /// Return spring rate for the distance still to travel, so a whole-sheet trip home moves at about
    /// <see cref="ClosingPeakScreenSpeed"/> at the lens currently carried while a short hop stays slower than an
    /// ordinary whip. Solved from rest; carried velocity only makes the glide read a touch faster, never sharper.
    /// </summary>
    private float SolveClosingPanOmega()
    {
        var distance = MathF.Max(Distance(Position, _targetPosition), 1f);
        var zoom = MathF.Max(Zoom, MinZoom);
        var targetVelocity = ClosingPeakScreenSpeed / zoom;
        var omega = targetVelocity / (ClosingPeakVelocityFactor * distance);
        return LayoutMath.Clamp(omega, ClosingPanOmegaMin, ClosingPanOmegaMax);
    }

    /// <summary>
    /// Zoom actually used for projection: the lens breathes out during fast whips (speed measured in
    /// viewport diagonals per second at the current zoom), so sweeps reveal more of the grid. During the
    /// song-end return the breath is all but closed (<see cref="ClosingZoomDipMax"/>): the trip back to the top
    /// of the sheet reads as one eased pan, not a pull-back.
    /// </summary>
    public float EffectiveZoom(float viewportWidthDip, float viewportHeightDip)
    {
        var diagonal = MathF.Max(1f, MathF.Sqrt((viewportWidthDip * viewportWidthDip) + (viewportHeightDip * viewportHeightDip)));
        var screenSpeedDiagonals = Velocity.Length * Zoom / diagonal;
        var dipMax = _closingReturn ? ClosingZoomDipMax : WhipZoomDipMax;
        var dip = dipMax * (1f - MathF.Exp(-screenSpeedDiagonals * 0.55f));
        return Zoom * (1f - dip);
    }

    /// <summary>World → view (pre-lens) affine transform: viewport-centered, rolled, zoomed camera.</summary>
    public SKMatrix WorldToView(float viewportWidthDip, float viewportHeightDip)
    {
        var zoom = EffectiveZoom(viewportWidthDip, viewportHeightDip);
        var m = SKMatrix.CreateTranslation(-Position.X, -Position.Y);
        m = m.PostConcat(SKMatrix.CreateScale(zoom, zoom));
        m = m.PostConcat(SKMatrix.CreateRotationDegrees(-TiltDegrees));
        m = m.PostConcat(SKMatrix.CreateTranslation(viewportWidthDip * 0.5f, viewportHeightDip * 0.5f));
        return m;
    }

    private static float SpringAccel(float x, float v, float target, float omega, float zeta) =>
        (omega * omega * (target - x)) - (2f * zeta * omega * v);

    private static float Sanitize(float value, float fallback) => float.IsFinite(value) ? value : fallback;

    private static float Distance(SKPoint a, SKPoint b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return MathF.Sqrt((dx * dx) + (dy * dy));
    }
}
