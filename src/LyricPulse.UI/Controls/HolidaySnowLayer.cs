using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace LyricPulse.UI.Controls;

/// <summary>
/// Multi-layer winter snowfall over the Studio stage: fine distant crystals, mid flakes, and a few soft
/// out-of-focus bokeh orbs in front. Wind sway breathes with the music (<see cref="BeatEnergy"/>, smoothed so it
/// reads as gusts, never flicker) and flakes thin out across the lyric band. With Reduced Motion the snow is one
/// still frame. The model lives in <see cref="WinterSnowField"/>.
/// </summary>
public sealed class HolidaySnowLayer : HolidayAnimatedLayer
{
    public static readonly StyledProperty<double> BeatEnergyProperty =
        AvaloniaProperty.Register<HolidaySnowLayer, double>(nameof(BeatEnergy));

    private static readonly Color FrostWhite = Color.FromRgb(0xF4, 0xFA, 0xFF);

    private readonly WinterSnowField _field = new(seed: 1225);
    private readonly List<FlakeSample> _frame = [];
    private readonly ImmutableRadialGradientBrush[] _bokehBrushes;
    private readonly IImmutableSolidColorBrush[] _flakeBrushes;
    private readonly ImmutablePen[] _crystalPens;
    private double _smoothedEnergy;
    private double _lastFrameSeconds = double.NaN;

    public HolidaySnowLayer()
    {
        // Pre-baked alpha buckets keep the per-frame render allocation-free.
        _flakeBrushes = new IImmutableSolidColorBrush[16];
        _crystalPens = new ImmutablePen[16];
        _bokehBrushes = new ImmutableRadialGradientBrush[16];
        for (var i = 0; i < 16; i++)
        {
            var a = (i + 1) / 16.0;
            var color = Color.FromArgb((byte)Math.Round(255 * a), FrostWhite.R, FrostWhite.G, FrostWhite.B);
            _flakeBrushes[i] = new ImmutableSolidColorBrush(color);
            _crystalPens[i] = new ImmutablePen(new ImmutableSolidColorBrush(color), 0.6);
            _bokehBrushes[i] = new ImmutableRadialGradientBrush(
                [
                    new ImmutableGradientStop(0.0, Color.FromArgb((byte)Math.Round(255 * a), FrostWhite.R, FrostWhite.G, FrostWhite.B)),
                    new ImmutableGradientStop(0.55, Color.FromArgb((byte)Math.Round(255 * a * 0.55), FrostWhite.R, FrostWhite.G, FrostWhite.B)),
                    new ImmutableGradientStop(1.0, Color.FromArgb(0, FrostWhite.R, FrostWhite.G, FrostWhite.B))
                ],
                radius: 0.5);
        }
    }

    /// <summary>Recent music energy, 0..1 (bass or beat pulse). Updated a few times per second by the Studio.</summary>
    public double BeatEnergy
    {
        get => GetValue(BeatEnergyProperty);
        set => SetValue(BeatEnergyProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 1 || h <= 1)
        {
            return;
        }

        _field.Resize(w, h);
        var t = CurrentSeconds;
        var dt = double.IsNaN(_lastFrameSeconds) ? 0 : Math.Clamp(t - _lastFrameSeconds, 0, 0.25);
        _lastFrameSeconds = t;

        // Exponential smoothing (~0.6 s) turns beat spikes into soft gusts.
        var target = double.IsFinite(BeatEnergy) ? Math.Clamp(BeatEnergy, 0, 1) : 0;
        _smoothedEnergy += (target - _smoothedEnergy) * (1 - Math.Exp(-dt / 0.6));

        _field.Fill(_frame, t, _smoothedEnergy, IsAnimated);
        foreach (var flake in _frame)
        {
            var bucket = Math.Clamp((int)Math.Round(flake.Alpha * 16) - 1, 0, 15);
            var center = new Point(flake.X, flake.Y);
            switch (flake.Layer)
            {
                case WinterSnowLayer.Bokeh:
                    context.DrawEllipse(_bokehBrushes[bucket], null, center, flake.Radius, flake.Radius);
                    break;
                case WinterSnowLayer.Crystal when flake.Radius > 1.15:
                    DrawCrystal(context, _crystalPens[bucket], center, flake.Radius * 2.2);
                    break;
                default:
                    context.DrawEllipse(_flakeBrushes[bucket], null, center, flake.Radius, flake.Radius);
                    break;
            }
        }
    }

    /// <summary>A tiny six-spoke ice crystal; affine lines only.</summary>
    private static void DrawCrystal(DrawingContext context, IPen pen, Point c, double r)
    {
        const double cos60 = 0.5;
        const double sin60 = 0.8660254;
        context.DrawLine(pen, new Point(c.X - r, c.Y), new Point(c.X + r, c.Y));
        context.DrawLine(pen, new Point(c.X - (r * cos60), c.Y - (r * sin60)), new Point(c.X + (r * cos60), c.Y + (r * sin60)));
        context.DrawLine(pen, new Point(c.X - (r * cos60), c.Y + (r * sin60)), new Point(c.X + (r * cos60), c.Y - (r * sin60)));
    }
}
