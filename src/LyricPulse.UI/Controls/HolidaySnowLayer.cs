using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace LyricPulse.UI.Controls;

/// <summary>
/// Gentle, low-opacity snowfall drawn over the Studio window. Flakes are seeded deterministically, density
/// scales with the window area (capped), and drift is slow so it never competes with the lyric stage.
/// With Reduced Motion the snow is a still scatter.
/// </summary>
public sealed class HolidaySnowLayer : HolidayAnimatedLayer
{
    private const int MinFlakes = 24;
    private const int MaxFlakes = 90;
    private const double AreaPerFlake = 14_000.0;

    private readonly List<Flake> _flakes = [];

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty)
        {
            EnsureFlakes();
        }
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 1 || h <= 1)
        {
            return;
        }

        EnsureFlakes();
        var t = CurrentSeconds;
        var span = h + 12.0;
        foreach (var flake in _flakes)
        {
            var y = (((flake.Y0 * span) + (t * flake.Speed)) % span) - 6.0;
            var x = (flake.X0 * w) + (Math.Sin((t * flake.SwayHz * Math.Tau) + flake.Phase) * flake.Sway);

            // Fade in at the top edge and out near the bottom so flakes never pop.
            var edge = Math.Clamp(Math.Min((y + 6.0) / 40.0, (h - y) / 60.0), 0.0, 1.0);
            if (edge <= 0.01)
            {
                continue;
            }

            using (context.PushOpacity(edge))
            {
                context.DrawEllipse(flake.Brush, null, new Point(x, y), flake.Radius, flake.Radius);
            }
        }
    }

    private void EnsureFlakes()
    {
        var area = Math.Max(0.0, Bounds.Width * Bounds.Height);
        var target = (int)Math.Clamp(area / AreaPerFlake, MinFlakes, MaxFlakes);
        if (_flakes.Count == target)
        {
            return;
        }

        _flakes.Clear();
        var rng = new Random(1225);
        for (var i = 0; i < target; i++)
        {
            var depth = rng.NextDouble(); // 0 = far (small, slow, faint), 1 = near.
            var alpha = (byte)Math.Round(255 * (0.16 + (0.34 * depth)));
            _flakes.Add(new Flake(
                X0: rng.NextDouble(),
                Y0: rng.NextDouble(),
                Speed: 12.0 + (26.0 * depth),
                Radius: 0.9 + (1.7 * depth),
                Sway: 5.0 + (12.0 * rng.NextDouble()),
                SwayHz: 0.08 + (0.14 * rng.NextDouble()),
                Phase: rng.NextDouble() * Math.Tau,
                Brush: new ImmutableSolidColorBrush(Color.FromArgb(alpha, 0xF8, 0xFA, 0xFC))));
        }
    }

    private readonly record struct Flake(double X0, double Y0, double Speed, double Radius, double Sway, double SwayHz, double Phase, IImmutableSolidColorBrush Brush);
}
