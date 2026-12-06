using LyricPulse.Core.Models;
using SkiaSharp;

namespace LyricPulse.Rendering.Styles;

/// <summary>
/// Living-artwork stage for Dome Grid on tracks with album art: the blurred cover itself is the colour field behind
/// the dome. It is drawn as three aligned copies at growing scales (the larger ones translucent, like a halation of
/// the cover) that sway, drift and zoom slowly while the music plays, so the stage keeps the cover's composition,
/// colours and mood instead of a single tinted hue. Phase 0 (Reduced Motion) holds the copies aligned and still.
/// All transforms are affine (translate, rotate, scale).
/// </summary>
internal static class DomeGridLivingArt
{
    /// <summary>Ambient phase advance in radians per second of playback.</summary>
    public const float PhaseSpeed = 0.35f;

    /// <summary>Headroom on the smallest base side that keeps every viewport corner covered through sway and drift.</summary>
    public const float CoverMargin = 1.03f;

    /// <summary>Saturation lift baked into the texture, restoring colour the blur averaged away.</summary>
    public const float Saturation = 1.12f;

    /// <summary>Scale added to every copy at full beat.</summary>
    public const float BeatZoom = 0.025f;

    // Text zone sampled for the palette: a little wider than the camera's phrase-overview frame (78% × 66%).
    private const float ZoneHalfWidth = 0.40f;
    private const float ZoneHalfHeight = 0.34f;

    // 16:9 analysis raster, small enough to render several times per track change.
    private const int AnalysisWidth = 112;
    private const int AnalysisHeight = 63;

    private static readonly float[] AnalysisPhases = [0f, 5f, 10f, 15f, 20f, 25f];
    private static readonly bool[] AnalysisQualities = [true, false];

    private static readonly Layer[] Layers =
    [
        new(Scale: 1.00f, Alpha: 255, SwayDegrees: 5f, SwayRate: 0.90f, Drift: 0.020f, DriftRateX: 0.70f, DriftRateY: 0.55f),
        new(Scale: 1.38f, Alpha: 97, SwayDegrees: -13f, SwayRate: 0.61f, Drift: 0.035f, DriftRateX: 0.43f, DriftRateY: 0.77f),
        new(Scale: 1.85f, Alpha: 61, SwayDegrees: 21f, SwayRate: 0.37f, Drift: 0.050f, DriftRateX: 0.29f, DriftRateY: 0.33f)
    ];

    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.None);

    /// <summary>Bakes the saturation lift into an opaque copy of the blurred cover (once per track).</summary>
    public static SKImage? Bake(SKImage blurred)
    {
        var info = new SKImageInfo(blurred.Width, blurred.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        if (surface is null)
        {
            return null;
        }

        using var filter = SKColorFilter.CreateColorMatrix(SaturationMatrix(Saturation));
        using var paint = new SKPaint { ColorFilter = filter };
        surface.Canvas.Clear(SKColors.Black);
        surface.Canvas.DrawImage(blurred, new SKRect(0f, 0f, blurred.Width, blurred.Height), Sampling, paint);
        return surface.Snapshot();
    }

    /// <summary>
    /// Paints the living cover over the whole viewport. <paramref name="fullQuality"/> adds the two halation copies;
    /// the CPU fallback draws only the base copy to stay inside its frame budget.
    /// </summary>
    public static void Draw(SKCanvas canvas, SKImage art, float w, float h, float phase, float beat, bool fullQuality, SKPaint paint)
    {
        var baseSide = CoverSide(w, h) * (1f + (BeatZoom * beat));
        var layerCount = fullQuality ? Layers.Length : 1;
        for (var i = 0; i < layerCount; i++)
        {
            var layer = Layers[i];
            var half = baseSide * layer.Scale * 0.5f;
            var sway = layer.SwayDegrees * MathF.Sin(phase * layer.SwayRate);
            var dx = layer.Drift * baseSide * MathF.Sin(phase * layer.DriftRateX);
            var dy = layer.Drift * baseSide * MathF.Sin(phase * layer.DriftRateY);

            var save = canvas.Save();
            try
            {
                canvas.Translate((w * 0.5f) + dx, (h * 0.5f) + dy);
                canvas.RotateDegrees(sway);
                paint.Color = SKColors.White.WithAlpha(layer.Alpha);
                canvas.DrawImage(art, new SKRect(-half, -half, half, half), Sampling, paint);
            }
            finally
            {
                canvas.RestoreToCount(save);
            }
        }
    }

    /// <summary>
    /// Base copy side (before the beat zoom): the smallest square that, for every copy at its widest sway and drift,
    /// still covers the whole <paramref name="w"/> × <paramref name="h"/> viewport, times <see cref="CoverMargin"/>.
    /// Sizing to the viewport instead of its diagonal shows more of the cover's composition: about half its height
    /// and nine tenths of its width on a 16:9 stage.
    /// </summary>
    public static float CoverSide(float w, float h)
    {
        var longSide = MathF.Max(w, h);
        var shortSide = MathF.Min(w, h);
        var critical = MathF.Atan2(shortSide, longSide);
        var side = 0f;
        foreach (var layer in Layers)
        {
            var radians = MathF.Abs(layer.SwayDegrees) * (MathF.PI / 180f);
            var cos = MathF.Cos(radians);
            var sin = MathF.Sin(radians);

            // Widest extent of the viewport in the copy's rotated frame over every angle up to the sway amplitude:
            // it grows until the angle reaches atan(short / long), where it peaks at the diagonal.
            var extent = radians >= critical
                ? MathF.Sqrt((w * w) + (h * h))
                : (longSide * cos) + (shortSide * sin);

            // The drift moves the copy up to Drift × side along each screen axis, so up to Drift × side × (cos + sin)
            // along each of its own axes; both sides of the extent need that headroom.
            side = MathF.Max(side, extent / (layer.Scale - (2f * layer.Drift * (cos + sin))));
        }

        return side * CoverMargin;
    }

    /// <summary>
    /// Measures a baked cover once per track: the whole texture for its hues, and the stage's text zone as it is
    /// actually painted (both quality levels, several phases of the sway) for legibility, each sample tagged with its
    /// radial stop so the palette pools it exactly as strongly as the stage will.
    /// </summary>
    public static DomeGridPalette Analyze(SKImage art)
    {
        var cover = new List<RgbColor>((art.Width / 2) * (art.Height / 2));
        using (var bitmap = SKBitmap.FromImage(art))
        {
            for (var y = 0; y < bitmap.Height; y += 2)
            {
                for (var x = 0; x < bitmap.Width; x += 2)
                {
                    var c = bitmap.GetPixel(x, y);
                    cover.Add(new RgbColor(c.Red, c.Green, c.Blue));
                }
            }
        }

        var zone = new List<RgbColor>();
        var stops = new List<float>();
        var info = new SKImageInfo(AnalysisWidth, AnalysisHeight, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        if (surface is not null)
        {
            using var paint = new SKPaint { IsAntialias = true };
            foreach (var fullQuality in AnalysisQualities)
            {
                foreach (var phase in AnalysisPhases)
                {
                    surface.Canvas.Clear(SKColors.Black);
                    Draw(surface.Canvas, art, AnalysisWidth, AnalysisHeight, phase, 0f, fullQuality, paint);
                    using var frame = surface.Snapshot();
                    using var bitmap = SKBitmap.FromImage(frame);
                    SampleTextZone(bitmap, zone, stops);
                }
            }
        }

        return zone.Count == 0
            ? DomeGridPalette.FromCover(cover.ToArray(), cover.ToArray())
            : DomeGridPalette.FromCover(cover.ToArray(), zone.ToArray(), stops.ToArray());
    }

    private static void SampleTextZone(SKBitmap bitmap, List<RgbColor> zone, List<float> stops)
    {
        // Same geometry as the stage's pool and vignette: centred at (0.5w, 0.48h), radius = half the diagonal.
        var cx = bitmap.Width * 0.5f;
        var cy = bitmap.Height * 0.48f;
        var radius = 0.5f * MathF.Sqrt((bitmap.Width * bitmap.Width) + (bitmap.Height * bitmap.Height));
        for (var y = 0; y < bitmap.Height; y += 2)
        {
            for (var x = 0; x < bitmap.Width; x += 2)
            {
                var px = x + 0.5f - cx;
                var py = y + 0.5f - cy;
                var nx = px / (bitmap.Width * ZoneHalfWidth);
                var ny = py / (bitmap.Height * ZoneHalfHeight);
                if ((nx * nx) + (ny * ny) > 1f)
                {
                    continue;
                }

                var c = bitmap.GetPixel(x, y);
                zone.Add(new RgbColor(c.Red, c.Green, c.Blue));
                stops.Add(MathF.Sqrt((px * px) + (py * py)) / radius);
            }
        }
    }

    private static float[] SaturationMatrix(float s)
    {
        const float LumaR = 0.2126f;
        const float LumaG = 0.7152f;
        const float LumaB = 0.0722f;
        var r = (1f - s) * LumaR;
        var g = (1f - s) * LumaG;
        var b = (1f - s) * LumaB;
        return
        [
            r + s, g, b, 0f, 0f,
            r, g + s, b, 0f, 0f,
            r, g, b + s, 0f, 0f,
            0f, 0f, 0f, 1f, 0f
        ];
    }

    private readonly record struct Layer(
        float Scale,
        byte Alpha,
        float SwayDegrees,
        float SwayRate,
        float Drift,
        float DriftRateX,
        float DriftRateY);
}
