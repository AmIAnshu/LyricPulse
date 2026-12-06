namespace LyricPulse.UI.Controls;

/// <summary>Depth layer of a snowflake: far crystals, mid flakes, or soft foreground bokeh orbs.</summary>
public enum WinterSnowLayer
{
    Crystal = 0,
    Mid = 1,
    Bokeh = 2
}

/// <summary>One flake as drawn this frame. <see cref="Alpha"/> already includes the readability and edge fades.</summary>
public readonly record struct FlakeSample(double X, double Y, double Radius, double Alpha, WinterSnowLayer Layer);

/// <summary>
/// Pure, deterministic model of the Studio's winter snowfall (no Avalonia types, so it is unit-testable).
/// Three depth layers fall at different speeds with organic wind sway; music beat energy widens the sway a little,
/// and flakes thin out across the lyric band so the stage stays readable. With motion off, <see cref="Sample"/>
/// returns the same still frame whatever time or beat it is given.
/// </summary>
public sealed class WinterSnowField
{
    /// <summary>Time used for the still frame, chosen so flakes sit spread across the window.</summary>
    public const double StaticFrameSeconds = 7.3;

    private const double EdgeOverscan = 20.0;
    private const double LyricBandCenter = 0.52;
    private const double LyricBandHalfHeight = 0.26;

    private readonly int _seed;
    private Flake[] _flakes = [];
    private double _width;
    private double _height;

    public WinterSnowField(int seed = 1225)
    {
        _seed = seed;
    }

    public double Width => _width;
    public double Height => _height;
    public int TotalCount => _flakes.Length;

    /// <summary>Density follows window area, capped per layer so large monitors stay calm.</summary>
    public void Resize(double width, double height)
    {
        width = double.IsFinite(width) ? Math.Max(0, width) : 0;
        height = double.IsFinite(height) ? Math.Max(0, height) : 0;
        if (_flakes.Length > 0 && Math.Abs(width - _width) < 0.5 && Math.Abs(height - _height) < 0.5)
        {
            return;
        }

        _width = width;
        _height = height;
        if (width < 1 || height < 1)
        {
            _flakes = [];
            return;
        }

        var area = width * height;
        var crystals = (int)Math.Clamp(area / 16_000.0, 24, 80);
        var mids = (int)Math.Clamp(area / 42_000.0, 10, 30);
        var bokeh = (int)Math.Clamp(area / 120_000.0, 4, 12);

        var rng = new Random(_seed);
        var flakes = new Flake[crystals + mids + bokeh];
        var i = 0;
        for (var n = 0; n < crystals; n++)
        {
            flakes[i++] = new Flake(
                WinterSnowLayer.Crystal,
                X0: rng.NextDouble(),
                Y0: rng.NextDouble(),
                Speed: 9.0 + (6.0 * rng.NextDouble()),
                Radius: 0.7 + (0.7 * rng.NextDouble()),
                Alpha: 0.26 + (0.26 * rng.NextDouble()),
                Sway: 3.0 + (5.0 * rng.NextDouble()),
                SwayHz: 0.06 + (0.08 * rng.NextDouble()),
                Phase: rng.NextDouble() * Math.Tau,
                Twinkle: 0.4 + (0.9 * rng.NextDouble()));
        }

        for (var n = 0; n < mids; n++)
        {
            flakes[i++] = new Flake(
                WinterSnowLayer.Mid,
                X0: rng.NextDouble(),
                Y0: rng.NextDouble(),
                Speed: 17.0 + (8.0 * rng.NextDouble()),
                Radius: 1.5 + (1.1 * rng.NextDouble()),
                Alpha: 0.34 + (0.22 * rng.NextDouble()),
                Sway: 6.0 + (8.0 * rng.NextDouble()),
                SwayHz: 0.07 + (0.1 * rng.NextDouble()),
                Phase: rng.NextDouble() * Math.Tau,
                Twinkle: 0);
        }

        for (var n = 0; n < bokeh; n++)
        {
            flakes[i++] = new Flake(
                WinterSnowLayer.Bokeh,
                X0: rng.NextDouble(),
                Y0: rng.NextDouble(),
                Speed: 24.0 + (10.0 * rng.NextDouble()),
                Radius: 6.0 + (8.0 * rng.NextDouble()),
                Alpha: 0.09 + (0.1 * rng.NextDouble()),
                Sway: 9.0 + (9.0 * rng.NextDouble()),
                SwayHz: 0.05 + (0.06 * rng.NextDouble()),
                Phase: rng.NextDouble() * Math.Tau,
                Twinkle: 0);
        }

        _flakes = flakes;
    }

    public int Count(WinterSnowLayer layer)
    {
        var count = 0;
        foreach (var flake in _flakes)
        {
            if (flake.Layer == layer)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Opacity multiplier by vertical position (0 = top, 1 = bottom): full at the edges, thinned to about a fifth
    /// across the band where lyrics sit.
    /// </summary>
    public static double ReadabilityFade(double normalizedY)
    {
        if (!double.IsFinite(normalizedY))
        {
            return 1.0;
        }

        var d = Math.Clamp(Math.Abs(normalizedY - LyricBandCenter) / LyricBandHalfHeight, 0.0, 1.0);
        var smooth = d * d * (3.0 - (2.0 * d));
        return 0.2 + (0.8 * smooth);
    }

    /// <summary>Wind sway multiplier: 1 at rest, up to 1.9 on a full beat. Energy outside 0..1 is clamped.</summary>
    public static double SwayAmplitude(double beatEnergy)
    {
        var e = double.IsFinite(beatEnergy) ? Math.Clamp(beatEnergy, 0.0, 1.0) : 0.0;
        return 1.0 + (0.9 * e);
    }

    /// <summary>Allocates a new frame. Rendering uses <see cref="Fill"/> to reuse a buffer.</summary>
    public IReadOnlyList<FlakeSample> Sample(double seconds, double beatEnergy, bool animate)
    {
        var list = new List<FlakeSample>(_flakes.Length);
        Fill(list, seconds, beatEnergy, animate);
        return list.ToArray();
    }

    public void Fill(List<FlakeSample> target, double seconds, double beatEnergy, bool animate)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.Clear();
        if (_flakes.Length == 0)
        {
            return;
        }

        var t = animate && double.IsFinite(seconds) ? seconds : StaticFrameSeconds;
        var sway = animate ? SwayAmplitude(beatEnergy) : SwayAmplitude(0);
        var w = _width;
        var h = _height;
        var spanX = w + (2 * EdgeOverscan);
        var spanY = h + (2 * EdgeOverscan);

        // One slow, shared gust so the whole field leans together like real wind.
        var gust = Math.Sin(t * 0.045 * Math.Tau) * 14.0;

        foreach (var flake in _flakes)
        {
            var depth = flake.Layer switch
            {
                WinterSnowLayer.Bokeh => 1.0,
                WinterSnowLayer.Mid => 0.65,
                _ => 0.35
            };

            var fall = (flake.Y0 * spanY) + (t * flake.Speed);
            var y = PositiveModulo(fall, spanY) - EdgeOverscan;

            var swayX = Math.Sin((t * flake.SwayHz * Math.Tau) + flake.Phase) * flake.Sway * sway;
            var x = PositiveModulo((flake.X0 * spanX) + swayX + (gust * depth), spanX) - EdgeOverscan;

            var ny = h > 0 ? y / h : 0;
            var edge = Math.Clamp(Math.Min((y + EdgeOverscan) / 48.0, (h + EdgeOverscan - y) / 64.0), 0.0, 1.0);
            var alpha = flake.Alpha * ReadabilityFade(ny) * edge;
            if (flake.Twinkle > 0)
            {
                alpha *= 0.75 + (0.25 * Math.Sin((t * flake.Twinkle) + flake.Phase));
            }

            if (alpha <= 0.004)
            {
                continue;
            }

            target.Add(new FlakeSample(x, y, flake.Radius, alpha, flake.Layer));
        }
    }

    private static double PositiveModulo(double value, double modulus)
    {
        if (modulus <= 0)
        {
            return 0;
        }

        var r = value % modulus;
        return r < 0 ? r + modulus : r;
    }

    private readonly record struct Flake(
        WinterSnowLayer Layer,
        double X0,
        double Y0,
        double Speed,
        double Radius,
        double Alpha,
        double Sway,
        double SwayHz,
        double Phase,
        double Twinkle);
}
