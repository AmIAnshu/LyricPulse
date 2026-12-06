using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace LyricPulse.UI.Controls;

/// <summary>
/// Winter window-frame treatment for the festive Studio skin. Draws a hairline candlelight-gold and emerald rim
/// with a slow travelling shimmer and, when <see cref="ShowFiligree"/> is on, frost crystals creeping in from the
/// corners (fuller at the bottom, like frost on a real pane). It is an overlay: it never takes layout space,
/// input, or focus. Reduced Motion freezes the shimmer on one still frame.
/// </summary>
public sealed class WinterFrameRim : HolidayAnimatedLayer
{
    public static readonly StyledProperty<bool> ShowFiligreeProperty =
        AvaloniaProperty.Register<WinterFrameRim, bool>(nameof(ShowFiligree), true);

    public static readonly StyledProperty<double> RimCornerRadiusProperty =
        AvaloniaProperty.Register<WinterFrameRim, double>(nameof(RimCornerRadius));

    public static readonly StyledProperty<double> RimThicknessProperty =
        AvaloniaProperty.Register<WinterFrameRim, double>(nameof(RimThickness), 1.0);

    /// <summary>Top band (DIP) the top-right filigree stays below, so it never sits under the window caption buttons.</summary>
    public static readonly StyledProperty<double> CaptionClearanceProperty =
        AvaloniaProperty.Register<WinterFrameRim, double>(nameof(CaptionClearance));

    private static readonly Color Gold = Color.FromRgb(0xF4, 0xC8, 0x6A);
    private static readonly Color Emerald = Color.FromRgb(0x2E, 0x8B, 0x66);
    private static readonly Color Frost = Color.FromRgb(0xE0, 0xF4, 0xFF);

    private static readonly ImmutablePen FrostPen = new(new ImmutableSolidColorBrush(Color.FromArgb(0x5C, Frost.R, Frost.G, Frost.B)), 1.0, lineCap: PenLineCap.Round);
    private static readonly ImmutablePen FrostFinePen = new(new ImmutableSolidColorBrush(Color.FromArgb(0x3D, Frost.R, Frost.G, Frost.B)), 0.8, lineCap: PenLineCap.Round);
    private static readonly double[] BarbSides = [-55.0, 55.0];
    private static readonly IImmutableSolidColorBrush FrostDot = new ImmutableSolidColorBrush(Color.FromArgb(0x70, Frost.R, Frost.G, Frost.B));

    public bool ShowFiligree
    {
        get => GetValue(ShowFiligreeProperty);
        set => SetValue(ShowFiligreeProperty, value);
    }

    public double RimCornerRadius
    {
        get => GetValue(RimCornerRadiusProperty);
        set => SetValue(RimCornerRadiusProperty, value);
    }

    public double RimThickness
    {
        get => GetValue(RimThicknessProperty);
        set => SetValue(RimThicknessProperty, value);
    }

    public double CaptionClearance
    {
        get => GetValue(CaptionClearanceProperty);
        set => SetValue(CaptionClearanceProperty, value);
    }

    /// <summary>Shimmer centre along the rim, 0..1 left to right, for a given time. Sweeps every ~40 s.</summary>
    public static double ShimmerPosition(double seconds) =>
        (((seconds / 40.0) % 1.0) + 1.0) % 1.0 * 1.4 - 0.2;

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4 || h <= 4)
        {
            return;
        }

        var thickness = Math.Max(0.5, RimThickness);
        var inset = thickness / 2;
        var rect = new Rect(inset, inset, w - thickness, h - thickness);
        var radius = Math.Max(0, RimCornerRadius - inset);

        // Base rim: warm gold fading through emerald and back, very quiet.
        var baseBrush = new ImmutableLinearGradientBrush(
            [
                new ImmutableGradientStop(0.0, WithAlpha(Gold, 0.34)),
                new ImmutableGradientStop(0.5, WithAlpha(Emerald, 0.30)),
                new ImmutableGradientStop(1.0, WithAlpha(Gold, 0.34))
            ],
            startPoint: new RelativePoint(0, 0, RelativeUnit.Relative),
            endPoint: new RelativePoint(1, 1, RelativeUnit.Relative));
        context.DrawRectangle(null, new ImmutablePen(baseBrush, thickness), rect, radius, radius);

        // Travelling candlelight shimmer.
        var p = ShimmerPosition(CurrentSeconds);
        var shimmer = new ImmutableLinearGradientBrush(
            [
                new ImmutableGradientStop(Math.Clamp(p - 0.12, 0, 1), WithAlpha(Gold, 0)),
                new ImmutableGradientStop(Math.Clamp(p, 0, 1), WithAlpha(Gold, 0.75)),
                new ImmutableGradientStop(Math.Clamp(p + 0.12, 0, 1), WithAlpha(Gold, 0))
            ],
            startPoint: new RelativePoint(0, 0.5, RelativeUnit.Relative),
            endPoint: new RelativePoint(1, 0.5, RelativeUnit.Relative));
        context.DrawRectangle(null, new ImmutablePen(shimmer, thickness), rect, radius, radius);

        if (!ShowFiligree)
        {
            return;
        }

        var scale = Math.Clamp(Math.Min(w, h) / 820.0, 0.7, 1.15);
        var top = Math.Max(0, CaptionClearance);

        // Bottom corners carry the fuller frost; top corners stay delicate.
        DrawFrostCorner(context, new Point(0, h), flipX: false, flipY: true, size: 92 * scale);
        DrawFrostCorner(context, new Point(w, h), flipX: true, flipY: true, size: 92 * scale);
        DrawFrostCorner(context, new Point(0, top), flipX: false, flipY: false, size: 54 * scale);
        DrawFrostCorner(context, new Point(w, top), flipX: true, flipY: false, size: 54 * scale);
    }

    /// <summary>A frost spine along the corner diagonal with feathered side branches and a few ice sparkles.</summary>
    private static void DrawFrostCorner(DrawingContext context, Point corner, bool flipX, bool flipY, double size)
    {
        var sx = flipX ? -1.0 : 1.0;
        var sy = flipY ? -1.0 : 1.0;
        using (context.PushTransform(Matrix.CreateScale(sx, sy) * Matrix.CreateTranslation(corner.X, corner.Y)))
        {
            DrawFrond(context, angleDegrees: 45, length: size, depth: 0);
            DrawFrond(context, angleDegrees: 18, length: size * 0.62, depth: 1);
            DrawFrond(context, angleDegrees: 72, length: size * 0.62, depth: 1);
            DrawFrond(context, angleDegrees: 4, length: size * 0.34, depth: 2);
            DrawFrond(context, angleDegrees: 86, length: size * 0.34, depth: 2);

            context.DrawEllipse(FrostDot, null, Polar(52, size * 0.86), 1.3, 1.3);
            context.DrawEllipse(FrostDot, null, Polar(34, size * 0.72), 1.0, 1.0);
            context.DrawEllipse(FrostDot, null, Polar(62, size * 0.5), 0.9, 0.9);
        }
    }

    private static void DrawFrond(DrawingContext context, double angleDegrees, double length, int depth)
    {
        var pen = depth == 0 ? FrostPen : FrostFinePen;
        var end = Polar(angleDegrees, length);
        context.DrawLine(pen, new Point(0, 0), end);

        // Feathered barbs, shrinking toward the tip, alternating sides at +-55 degrees.
        var barbs = depth == 0 ? 6 : 4;
        for (var i = 1; i <= barbs; i++)
        {
            var along = length * i / (barbs + 1.0);
            var barbLength = length * 0.2 * (1.0 - (i / (barbs + 1.5)));
            var origin = Polar(angleDegrees, along);
            foreach (var side in BarbSides)
            {
                var tip = origin + Polar(angleDegrees + side, barbLength);
                context.DrawLine(FrostFinePen, origin, tip);
            }
        }
    }

    private static Point Polar(double angleDegrees, double length)
    {
        var a = angleDegrees * Math.PI / 180.0;
        return new Point(Math.Cos(a) * length, Math.Sin(a) * length);
    }

    private static Color WithAlpha(Color c, double alpha) =>
        Color.FromArgb((byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255), c.R, c.G, c.B);
}
