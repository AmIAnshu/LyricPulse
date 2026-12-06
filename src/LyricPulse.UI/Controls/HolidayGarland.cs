using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace LyricPulse.UI.Controls;

/// <summary>
/// A string of Christmas lights swagged across the top of the window: a dark-green wire with red, gold,
/// green and snow-white bulbs that twinkle slowly out of phase. With Reduced Motion every bulb glows steadily.
/// </summary>
public sealed class HolidayGarland : HolidayAnimatedLayer
{
    private const double SwagWidth = 190.0;
    private const double BulbSpacing = 32.0;
    private const double WireTop = 3.0;

    private static readonly IImmutableSolidColorBrush[] BulbBrushes =
    [
        new ImmutableSolidColorBrush(Color.Parse("#E01E3C")),
        new ImmutableSolidColorBrush(Color.Parse("#F2C14E")),
        new ImmutableSolidColorBrush(Color.Parse("#2FA36B")),
        new ImmutableSolidColorBrush(Color.Parse("#F8FAFC"))
    ];

    private static readonly IImmutableBrush[] GlowBrushes = BulbBrushes.Select(b => (IImmutableBrush)new ImmutableRadialGradientBrush(
        [
            new ImmutableGradientStop(0.0, Color.FromArgb(0x8C, b.Color.R, b.Color.G, b.Color.B)),
            new ImmutableGradientStop(1.0, Color.FromArgb(0x00, b.Color.R, b.Color.G, b.Color.B))
        ], radius: 0.5)).ToArray();

    private static readonly IImmutableSolidColorBrush CapBrush = new ImmutableSolidColorBrush(Color.Parse("#8A6A2A"));
    private static readonly ImmutablePen WirePen = new(new ImmutableSolidColorBrush(Color.Parse("#CC1F7A4D")), 1.6, lineCap: PenLineCap.Round);

    /// <summary>Maximum sag of each swag below <see cref="WireTop"/>, in DIP.</summary>
    public static readonly StyledProperty<double> SagProperty =
        AvaloniaProperty.Register<HolidayGarland, double>(nameof(Sag), 14.0);

    public double Sag
    {
        get => GetValue(SagProperty);
        set => SetValue(SagProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        if (w <= 4 || Bounds.Height <= 4)
        {
            return;
        }

        var swags = Math.Max(1, (int)Math.Round(w / SwagWidth));
        var swagWidth = w / swags;
        var sag = Math.Clamp(Sag, 2.0, Math.Max(2.0, Bounds.Height - 14.0));

        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(0, WireTop), false);
            for (var s = 0; s < swags; s++)
            {
                var x0 = s * swagWidth;
                g.QuadraticBezierTo(new Point(x0 + (swagWidth * 0.5), WireTop + (sag * 2.0)), new Point(x0 + swagWidth, WireTop));
            }

            g.EndFigure(false);
        }

        context.DrawGeometry(null, WirePen, geometry);

        var t = CurrentSeconds;
        var perSwag = Math.Max(2, (int)Math.Round(swagWidth / BulbSpacing));
        var index = 0;
        for (var s = 0; s < swags; s++)
        {
            for (var k = 1; k < perSwag; k++, index++)
            {
                var u = k / (double)perSwag;
                var x = (s * swagWidth) + (u * swagWidth);

                // Quadratic swag y(u) with control point at 2x sag, i.e. peak depth = sag.
                var y = WireTop + (4.0 * sag * u * (1.0 - u));
                var color = index % BulbBrushes.Length;
                var twinkle = IsAnimated
                    ? 0.55 + (0.45 * (0.5 + (0.5 * Math.Sin((t * (0.9 + (0.23 * (index % 5)))) + (index * 1.7)))))
                    : 1.0;
                DrawBulb(context, new Point(x, y), color, twinkle);
            }
        }
    }

    private static void DrawBulb(DrawingContext context, Point anchor, int color, double twinkle)
    {
        var center = new Point(anchor.X, anchor.Y + 6.5);
        using (context.PushOpacity(0.35 + (0.65 * twinkle)))
        {
            context.DrawEllipse(GlowBrushes[color], null, center, 10.0, 10.0);
        }

        context.DrawRectangle(CapBrush, null, new Rect(anchor.X - 1.8, anchor.Y, 3.6, 2.8), 0.8, 0.8);
        using (context.PushOpacity(0.7 + (0.3 * twinkle)))
        {
            context.DrawEllipse(BulbBrushes[color], null, center, 2.9, 4.2);
        }
    }
}
