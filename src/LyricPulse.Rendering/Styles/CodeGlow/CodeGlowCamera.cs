using SkiaSharp;

namespace LyricPulse.Rendering.Styles;

/// <summary>Where the camera rig wants to be: bank, yaw skew, lateral sway (DIP, screen space) and zoom.</summary>
internal readonly record struct CameraRigTarget(float RollDegrees, float Skew, float SwayX, float Zoom)
{
    public static CameraRigTarget Neutral => new(0f, 0f, 0f, 1f);
}

/// <summary>
/// Code Glow camera: glides along with the typing caret while a line is typed, and whip-pans back to the
/// left margin (a fast, slightly under-damped snap) on every carriage return. Positions are in editor space.
/// <para>
/// On top of the caret dolly sits an After Effects-style gimbal rig: four sub-stepped springs for bank
/// (<see cref="RollDegrees"/>), pseudo-3D yaw (<see cref="Skew"/>, an affine shear), lateral <see cref="SwayX"/>
/// and <see cref="Zoom"/>. Over each line the rig leans right through the first half and counter-banks left
/// through the second (<see cref="LineRig"/>), and every carriage return lands a small pull-out punch.
/// </para>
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

    /// <summary>Peak bank either side of level, in degrees.</summary>
    public const float MaxRollDegrees = 7f;

    /// <summary>Peak yaw shear; text stays sharp well under the 0.075 cap.</summary>
    public const float MaxSkew = 0.06f;

    /// <summary>Hard cap on |skew| whatever the spring does.</summary>
    public const float SkewLimit = 0.075f;

    /// <summary>Bank and yaw swing: a soft graph-editor S-curve with a little float past the target.</summary>
    public const float RollOmega = 4.6f;

    public const float RollZeta = 0.78f;

    public const float SwayOmega = 3.8f;

    public const float SwayZeta = 0.8f;

    /// <summary>Zoom is springier so the carriage-return punch rings once and settles.</summary>
    public const float ZoomOmega = 10f;

    public const float ZoomZeta = 0.5f;

    /// <summary>Largest beat push-in.</summary>
    public const float MaxBeatPush = 0.05f;

    private const float SubStep = 1f / 240f;

    /// <summary>Zoom velocity kicked in by a full-strength carriage-return punch (gives a ~0.97x dip, ~1.015x rebound).</summary>
    private const float PunchZoomVelocity = -0.62f;

    /// <summary>Extra bank velocity (deg/s) so the swing back to the new line overshoots a touch.</summary>
    private const float PunchRollVelocity = 22f;

    private float _x;
    private float _y;
    private float _vx;
    private float _vy;
    private float _targetX;
    private float _targetY;
    private bool _whipping;

    private float _roll;
    private float _rollV;
    private float _skew;
    private float _skewV;
    private float _sway;
    private float _swayV;
    private float _zoom = 1f;
    private float _zoomV;
    private CameraRigTarget _rig = CameraRigTarget.Neutral;

    public SKPoint Position => new(_x, _y);

    public SKPoint Velocity => new(_vx, _vy);

    public SKPoint Target => new(_targetX, _targetY);

    public bool IsWhipping => _whipping;

    /// <summary>Dynamic bank on top of the editor's base tilt (degrees, clockwise positive).</summary>
    public float RollDegrees => _roll;

    /// <summary>Horizontal shear standing in for yaw; always within ±<see cref="SkewLimit"/>.</summary>
    public float Skew => Math.Clamp(_skew, -SkewLimit, SkewLimit);

    /// <summary>Lateral screen-space drift of the whole rig (DIP).</summary>
    public float SwayX => _sway;

    public float SwayVelocity => _swayV;

    public float Zoom => _zoom;

    /// <summary>Cosine foreshortening that goes with the yaw: 1.00 level, ~0.96 at full skew.</summary>
    public float ForeshortenX => 1f - (0.55f * MathF.Abs(Skew));

    public CameraRigTarget RigTarget => _rig;

    public bool IsAtRest =>
        MathF.Abs(_targetX - _x) < 0.25f && MathF.Abs(_targetY - _y) < 0.25f &&
        MathF.Abs(_vx) < 2f && MathF.Abs(_vy) < 2f &&
        MathF.Abs(_rig.RollDegrees - _roll) < 0.02f && MathF.Abs(_rollV) < 0.1f &&
        MathF.Abs(_rig.SwayX - _sway) < 0.25f && MathF.Abs(_swayV) < 1f &&
        MathF.Abs(_rig.Zoom - _zoom) < 0.0005f && MathF.Abs(_zoomV) < 0.005f;

    /// <summary>
    /// The rig pose for a line typed <paramref name="progress"/> of the way across: bank and yaw follow
    /// <c>cos(πp)</c> (full right at the start, level at the middle, full left at the end) while the sway
    /// drifts steadily right. <paramref name="amplitude"/> scales the whole move (1 stage, ~0.38 overlay, 0 off).
    /// </summary>
    public static CameraRigTarget LineRig(float progress, float amplitude, float swingDip, float beatPush)
    {
        var p = float.IsFinite(progress) ? Math.Clamp(progress, 0f, 1f) : 0.5f;
        var a = Math.Clamp(amplitude, 0f, 1f);
        var bank = MathF.Cos(MathF.PI * p);
        return new CameraRigTarget(
            MaxRollDegrees * a * bank,
            MaxSkew * a * bank,
            swingDip * a * (p - 0.5f),
            1f + Math.Clamp(beatPush, 0f, MaxBeatPush) * a);
    }

    public void SnapTo(SKPoint target)
    {
        _x = _targetX = target.X;
        _y = _targetY = target.Y;
        _vx = _vy = 0f;
        _whipping = false;
    }

    /// <summary>Puts the rig exactly on <paramref name="target"/> with no motion (Reduced Motion, first frame).</summary>
    public void SnapRig(in CameraRigTarget target)
    {
        _rig = Sanitize(target);
        _roll = _rig.RollDegrees;
        _skew = _rig.Skew;
        _sway = _rig.SwayX;
        _zoom = _rig.Zoom;
        _rollV = _skewV = _swayV = _zoomV = 0f;
    }

    public void SetRig(in CameraRigTarget target) => _rig = Sanitize(target);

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

    /// <summary>
    /// Carriage-return recoil: a brief pull-out that springs back past 1x, and a shove on the bank toward the new
    /// line's lean so it overshoots slightly. <paramref name="strength"/> 0..1 (overlay and cards use less).
    /// </summary>
    public void Punch(float strength)
    {
        var s = Math.Clamp(strength, 0f, 1f);
        _zoomV += PunchZoomVelocity * s;
        _rollV += MathF.Sign(_rig.RollDegrees - _roll) * PunchRollVelocity * s;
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

            Spring(ref _roll, ref _rollV, _rig.RollDegrees, RollOmega, RollZeta, h);
            Spring(ref _skew, ref _skewV, _rig.Skew, RollOmega, RollZeta, h);
            Spring(ref _sway, ref _swayV, _rig.SwayX, SwayOmega, SwayZeta, h);
            Spring(ref _zoom, ref _zoomV, _rig.Zoom, ZoomOmega, ZoomZeta, h);
        }

        if (_whipping && MathF.Abs(_targetX - _x) < 3f && MathF.Abs(_vx) < 160f)
        {
            _whipping = false;
        }

        if (!float.IsFinite(_roll + _skew + _sway + _zoom + _rollV + _skewV + _swayV + _zoomV))
        {
            SnapRig(_rig);
        }
    }

    /// <summary>
    /// How fast the scene slides across the screen (DIP/s): opposite to the camera travel, scaled by zoom and
    /// turned by the editor's current bank, plus the rig's lateral sway. Feeds <c>DirectionalMotionBlur13.sksl</c>.
    /// </summary>
    public SKPoint ScreenVelocity(float zoom, float rollDegrees)
    {
        var radians = rollDegrees * (MathF.PI / 180f);
        var cos = MathF.Cos(radians);
        var sin = MathF.Sin(radians);
        var vx = -_vx * zoom;
        var vy = -_vy * zoom;
        return new SKPoint((vx * cos) - (vy * sin) + _swayV, (vx * sin) + (vy * cos));
    }

    private static void Spring(ref float value, ref float velocity, float target, float omega, float zeta, float h)
    {
        velocity += ((omega * omega * (target - value)) - (2f * zeta * omega * velocity)) * h;
        value += velocity * h;
    }

    private static CameraRigTarget Sanitize(in CameraRigTarget t) => new(
        float.IsFinite(t.RollDegrees) ? Math.Clamp(t.RollDegrees, -15f, 15f) : 0f,
        float.IsFinite(t.Skew) ? Math.Clamp(t.Skew, -SkewLimit, SkewLimit) : 0f,
        float.IsFinite(t.SwayX) ? t.SwayX : 0f,
        float.IsFinite(t.Zoom) ? Math.Clamp(t.Zoom, 0.8f, 1.2f) : 1f);
}
