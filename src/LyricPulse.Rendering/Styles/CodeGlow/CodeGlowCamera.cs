using SkiaSharp;

namespace LyricPulse.Rendering.Styles;

/// <summary>
/// Code Glow camera: glides along with the typing caret while a line is typed, and whip-pans back to the
/// left margin (a fast, slightly under-damped snap) on every carriage return. Positions are in editor space.
/// </summary>
internal sealed class CodeGlowCamera
{
    /// <summary>Caret tracking (critically damped, lags the caret by a few characters at most).</summary>
    public const float FollowOmega = 11f;

    /// <summary>Carriage-return whip pan: reaches the new line start in roughly 150 ms.</summary>
    public const float WhipOmega = 27f;

    public const float WhipZeta = 0.82f;

    /// <summary>Vertical scroll to the next row.</summary>
    public const float ScrollOmega = 13f;

    private const float SubStep = 1f / 240f;

    private float _x;
    private float _y;
    private float _vx;
    private float _vy;
    private float _targetX;
    private float _targetY;
    private bool _whipping;

    public SKPoint Position => new(_x, _y);

    public SKPoint Velocity => new(_vx, _vy);

    public SKPoint Target => new(_targetX, _targetY);

    public bool IsWhipping => _whipping;

    public bool IsAtRest =>
        MathF.Abs(_targetX - _x) < 0.25f && MathF.Abs(_targetY - _y) < 0.25f &&
        MathF.Abs(_vx) < 2f && MathF.Abs(_vy) < 2f;

    public void SnapTo(SKPoint target)
    {
        _x = _targetX = target.X;
        _y = _targetY = target.Y;
        _vx = _vy = 0f;
        _whipping = false;
    }

    /// <summary>Retargets the caret; <paramref name="carriageReturn"/> switches to the whip-pan spring.</summary>
    public void SetTarget(SKPoint target, bool carriageReturn)
    {
        _targetX = target.X;
        _targetY = target.Y;
        if (carriageReturn)
        {
            _whipping = true;
        }
    }

    public void Step(float dt)
    {
        if (!float.IsFinite(dt) || dt <= 0f)
        {
            return;
        }

        dt = MathF.Min(dt, 0.1f);
        while (dt > 1e-6f)
        {
            var h = MathF.Min(dt, SubStep);
            dt -= h;

            var omegaX = _whipping ? WhipOmega : FollowOmega;
            var zetaX = _whipping ? WhipZeta : 1f;
            _vx += ((omegaX * omegaX * (_targetX - _x)) - (2f * zetaX * omegaX * _vx)) * h;
            _x += _vx * h;

            _vy += ((ScrollOmega * ScrollOmega * (_targetY - _y)) - (2f * ScrollOmega * _vy)) * h;
            _y += _vy * h;
        }

        if (_whipping && MathF.Abs(_targetX - _x) < 3f && MathF.Abs(_vx) < 160f)
        {
            _whipping = false;
        }
    }

    /// <summary>
    /// How fast the scene slides across the screen (DIP/s): opposite to the camera travel, scaled by zoom and
    /// turned by the editor tilt. Feeds <c>DirectionalMotionBlur13.sksl</c>.
    /// </summary>
    public SKPoint ScreenVelocity(float zoom, float tiltDegrees)
    {
        var radians = tiltDegrees * (MathF.PI / 180f);
        var cos = MathF.Cos(radians);
        var sin = MathF.Sin(radians);
        var vx = -_vx * zoom;
        var vy = -_vy * zoom;
        return new SKPoint((vx * cos) - (vy * sin), (vx * sin) + (vy * cos));
    }
}
