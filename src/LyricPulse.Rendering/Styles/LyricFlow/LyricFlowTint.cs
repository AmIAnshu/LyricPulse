using LyricPulse.Core.Color;
using LyricPulse.Core.Models;
using SkiaSharp;

namespace LyricPulse.Rendering.Styles.LyricFlow;

/// <summary>
/// The colours Lyric Flow lights its stage with, resolved once per track from the playing cover.
/// A black-and-white or near-grey cover, a missing cover and Demo Mode all get the warm silver-champagne look of
/// the reference; a colourful cover lends its dominant hue to the spotlights, the perimeter neon and the text core.
/// </summary>
internal readonly record struct LyricFlowTint(
    RgbColor Glow,
    RgbColor Rim,
    RgbColor Horizon,
    RgbColor TextCore,
    RgbColor Base,
    bool IsChampagne)
{
    /// <summary>Below this mean OKLCH chroma a cover reads as monochrome.</summary>
    internal const double MonochromeChroma = 0.045;

    /// <summary>Warm silver-champagne, sampled from the reference's black-and-white cover lighting.</summary>
    public static LyricFlowTint Champagne { get; } = new(
        new RgbColor(0xE8, 0xD9, 0xBC),
        new RgbColor(0xF7, 0xEF, 0xE0),
        new RgbColor(0xCD, 0xB8, 0x92),
        new RgbColor(0xFF, 0xF8, 0xEE),
        new RgbColor(0x0B, 0x0A, 0x0C),
        true);

    /// <summary>Builds the vivid tint for a cover whose dominant hue is <paramref name="hue"/> (degrees).</summary>
    public static LyricFlowTint FromHue(double hue, double secondHue, double chroma)
    {
        var c = Math.Clamp(chroma, 0.06, 0.16);
        return new LyricFlowTint(
            Lch(0.74, c, hue),
            Lch(0.87, Math.Min(0.13, c), hue),
            Lch(0.60, Math.Min(0.15, c + 0.02), BlendHue(hue, secondHue, 0.35)),
            Lch(0.975, 0.022, hue),
            Lch(0.135, 0.022, hue),
            false);
    }

    /// <summary>
    /// Resolves the tint from cover pixel statistics when a cover decoded, otherwise from the album palette.
    /// </summary>
    public static LyricFlowTint Resolve(CoverStats? cover, AlbumAccentPalette? palette, bool demoMode)
    {
        if (demoMode)
        {
            return Champagne;
        }

        if (cover is { } stats)
        {
            if (stats.MeanChroma < MonochromeChroma)
            {
                return Champagne;
            }

            var second = SecondHue(palette, stats.DominantHue);
            return FromHue(stats.DominantHue, second, stats.DominantChroma);
        }

        // No decodable cover: trust a real album palette, never the app's default or a monochrome fallback.
        if (palette is null || palette.IsMonochromeFallback || palette.SourceAlbumHash is null)
        {
            return Champagne;
        }

        var lead = OklabColorMath.OklabToOklch(OklabColorMath.SrgbToOklab(palette.AccentColor1));
        if (lead.C < MonochromeChroma)
        {
            return Champagne;
        }

        return FromHue(lead.H, SecondHue(palette, lead.H), lead.C);
    }

    /// <summary>Mean colour statistics of a decoded cover.</summary>
    internal readonly record struct CoverStats(double MeanChroma, double DominantHue, double DominantChroma, double MeanLightness);

    /// <summary>
    /// Measures a cover once per track: mean chroma, and the chroma-weighted circular mean hue of its colourful
    /// pixels. Runs on a small downscaled copy so it costs well under a millisecond.
    /// </summary>
    public static CoverStats? Measure(SKImage? cover)
    {
        if (cover is null || cover.Width <= 0 || cover.Height <= 0)
        {
            return null;
        }

        const int Side = 24;
        var info = new SKImageInfo(Side, Side, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        using (var canvas = new SKCanvas(bitmap))
        using (var paint = new SKPaint())
        {
            canvas.Clear(SKColors.Black);
            canvas.DrawImage(cover, new SKRect(0, 0, Side, Side), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
        }

        double chromaSum = 0, lightSum = 0, x = 0, y = 0, weight = 0;
        var colourful = 0;
        var pixels = bitmap.Pixels;
        foreach (var pixel in pixels)
        {
            var lch = OklabColorMath.OklabToOklch(OklabColorMath.SrgbToOklab(new RgbColor(pixel.Red, pixel.Green, pixel.Blue)));
            chromaSum += lch.C;
            lightSum += lch.L;
            if (lch.C > 0.05 && lch.L is > 0.12 and < 0.96)
            {
                var radians = lch.H * Math.PI / 180.0;
                x += Math.Cos(radians) * lch.C;
                y += Math.Sin(radians) * lch.C;
                weight += lch.C;
                colourful++;
            }
        }

        var count = Math.Max(1, pixels.Length);
        var hue = weight > 0 ? OklabColorMath.NormalizeDegrees(Math.Atan2(y, x) * 180.0 / Math.PI) : 0.0;
        var dominant = colourful > 0 ? weight / colourful : 0.0;
        return new CoverStats(chromaSum / count, hue, Math.Max(dominant, chromaSum / count), lightSum / count);
    }

    private static double SecondHue(AlbumAccentPalette? palette, double lead)
    {
        if (palette is { IsMonochromeFallback: false, SourceAlbumHash: not null })
        {
            foreach (var accent in (ReadOnlySpan<RgbColor>)[palette.AccentColor2, palette.AccentColor3])
            {
                var lch = OklabColorMath.OklabToOklch(OklabColorMath.SrgbToOklab(accent));
                if (lch.C >= MonochromeChroma && OklabColorMath.AngularDistanceDegrees(lch.H, lead) >= 25.0)
                {
                    return lch.H;
                }
            }
        }

        return OklabColorMath.NormalizeDegrees(lead + 38.0);
    }

    private static double BlendHue(double from, double to, double t)
    {
        var delta = ((to - from + 540.0) % 360.0) - 180.0;
        return OklabColorMath.NormalizeDegrees(from + (delta * t));
    }

    private static RgbColor Lch(double l, double c, double h) =>
        OklabColorMath.OklchToSrgbGamutMapped(new OklchColor(l, c, OklabColorMath.NormalizeDegrees(h)));
}
