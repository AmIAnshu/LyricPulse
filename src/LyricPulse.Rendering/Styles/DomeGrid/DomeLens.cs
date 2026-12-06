using SkiaSharp;

namespace LyricPulse.Rendering.Styles;

/// <summary>
/// Geometric convex dome optic shared by the Dome Grid lines and lyric words so both curve together:
/// <c>q = c + d / (1 + k·(|d|/R)²)</c> with <c>R</c> = half the viewport diagonal. Strictly monotonic while
/// <c>k·r² &lt; 1</c>, so grid lines bow outward at the edges without ever folding back.
/// Words are placed with the lens's local Jacobian — a pure 2×2 affine — so Skia never receives
/// a perspective matrix (GPU glyph-atlas safe). <c>EllipticalBulge.sksl</c> then adds the final
/// optical magnification on the GPU path.
/// </summary>
public readonly struct DomeLens
{
    public const float DefaultStrength = 0.30f;

    private readonly SKPoint _center;
    private readonly float _invRadiusSq;
    private readonly float _k;

    public DomeLens(float viewportWidthDip, float viewportHeightDip, float strength = DefaultStrength)
    {
        var w = MathF.Max(1f, viewportWidthDip);
        var h = MathF.Max(1f, viewportHeightDip);
        _center = new SKPoint(w * 0.5f, h * 0.5f);
        var radius = 0.5f * MathF.Sqrt((w * w) + (h * h));
        _invRadiusSq = 1f / (radius * radius);
        _k = LayoutMath.Clamp(float.IsFinite(strength) ? strength : DefaultStrength, 0f, 0.45f);
    }

    public SKPoint Center => _center;

    /// <summary>Maps an unwarped view-space point (DIP) to its displayed dome position.</summary>
    public SKPoint Warp(SKPoint p)
    {
        var dx = p.X - _center.X;
        var dy = p.Y - _center.Y;
        var r2 = MathF.Min(((dx * dx) + (dy * dy)) * _invRadiusSq, MaxNormalizedRadiusSq);
        var s = 1f / (1f + (_k * r2));
        return new SKPoint(_center.X + (dx * s), _center.Y + (dy * s));
    }

    /// <summary>
    /// Affine (no perspective) local linearisation of the dome at <paramref name="p"/>:
    /// maps view-space offsets around <paramref name="p"/> to displayed offsets around <c>Warp(p)</c>.
    /// </summary>
    public SKMatrix LocalAffine(SKPoint p)
    {
        var dx = p.X - _center.X;
        var dy = p.Y - _center.Y;
        var rawR2 = ((dx * dx) + (dy * dy)) * _invRadiusSq;
        var warped = Warp(p);
        if (rawR2 >= MaxNormalizedRadiusSq)
        {
            // Beyond the monotonic range content is far offscreen: uniform shrink keeps it well-formed.
            var sOut = 1f / (1f + (_k * MaxNormalizedRadiusSq));
            return new SKMatrix(sOut, 0f, warped.X, 0f, sOut, warped.Y, 0f, 0f, 1f);
        }

        var s = 1f / (1f + (_k * rawR2));
        // J = s·I − (2k·s²/R²)·d·dᵀ (symmetric)
        var c = 2f * _k * s * s * _invRadiusSq;
        var jxx = s - (c * dx * dx);
        var jxy = -(c * dx * dy);
        var jyy = s - (c * dy * dy);
        return new SKMatrix(jxx, jxy, warped.X, jxy, jyy, warped.Y, 0f, 0f, 1f);
    }

    /// <summary>Monotonic limit: f(r)=r/(1+k r²) increases while k r² &lt; 1; stay safely inside (r ≤ 1.6 at k = 0.30).</summary>
    private const float MaxNormalizedRadiusSq = 2.56f;
}
