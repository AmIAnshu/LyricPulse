using LyricPulse.Core.Color;
using LyricPulse.Core.Models;

namespace LyricPulse.Rendering.Styles;

/// <summary>
/// Dome Grid colour system: a glowing radial spotlight (core → text zone → mid → edge → dark vignette),
/// thin dark grid lines, and three dark high-contrast ink tones.
/// <see cref="Reference"/> reproduces the reference video (lavender spotlight, deep maroon / ink-black / deep teal)
/// for Demo Mode and monochrome art; chromatic album art re-tints the spotlight to the album hue in OKLCH and
/// derives inks from the album accents, then darkens each ink until WCAG contrast is ≥ 4.5:1 against the core
/// and ≥ 3:1 (large display text) against the text zone.
/// </summary>
public sealed record DomeGridPalette(
    RgbColor SpotlightCore,
    RgbColor SpotlightTextZone,
    RgbColor SpotlightMid,
    RgbColor SpotlightEdge,
    RgbColor Vignette,
    RgbColor GridLine,
    RgbColor Ink0,
    RgbColor Ink1,
    RgbColor Ink2)
{
    public const int InkCount = 3;
    public const double MinCoreContrast = 4.5;
    public const double MinTextZoneContrast = 3.0;

    /// <summary>Gradient stop (0 = core, 1 = viewport corner) at which <see cref="SpotlightTextZone"/> sits.</summary>
    public const float TextZoneStop = 0.40f;

    /// <summary>Sampled from <c>.references/dome_grid_reference.mp4</c>.</summary>
    public static DomeGridPalette Reference { get; } = new(
        SpotlightCore: new RgbColor(0xC9, 0xA4, 0xF4),
        SpotlightTextZone: new RgbColor(0xA4, 0x82, 0xDC),
        SpotlightMid: new RgbColor(0x7A, 0x60, 0xBC),
        SpotlightEdge: new RgbColor(0x4E, 0x40, 0x88),
        Vignette: new RgbColor(0x1C, 0x1B, 0x34),
        GridLine: new RgbColor(0x1E, 0x1A, 0x3E),
        Ink0: new RgbColor(0x4A, 0x0B, 0x1A),
        Ink1: new RgbColor(0x0B, 0x0D, 0x1C),
        Ink2: new RgbColor(0x0A, 0x3A, 0x4C));

    public RgbColor GetInk(int index) => (((index % InkCount) + InkCount) % InkCount) switch
    {
        0 => Ink0,
        1 => Ink1,
        _ => Ink2
    };

    public static DomeGridPalette Resolve(AlbumAccentPalette album, bool isDemoTrack)
    {
        ArgumentNullException.ThrowIfNull(album);

        if (isDemoTrack ||
            album.IsMonochromeFallback ||
            string.IsNullOrEmpty(album.SourceAlbumHash) ||
            string.Equals(album.SourceAlbumHash, AlbumAccentPalette.DemoNeonHorizon.SourceAlbumHash, StringComparison.Ordinal))
        {
            return Reference;
        }

        var accents = new[]
        {
            OklabColorMath.OklabToOklch(OklabColorMath.SrgbToOklab(album.AccentColor1)),
            OklabColorMath.OklabToOklch(OklabColorMath.SrgbToOklab(album.AccentColor2)),
            OklabColorMath.OklabToOklch(OklabColorMath.SrgbToOklab(album.AccentColor3))
        };

        var lead = accents.MaxBy(a => a.C);
        if (lead.C < 0.035)
        {
            // Achromatic album art (white / black / grey covers) keeps the signature lavender mood.
            return Reference;
        }

        var hue = lead.H;
        var chroma = LayoutMath.Clamp(lead.C * 0.85, 0.07, 0.13);

        RgbColor Spot(double l, double cScale) =>
            OklabColorMath.OklchToSrgbGamutMapped(new OklchColor(l, chroma * cScale, hue));

        var core = Spot(0.82, 1.0);
        var textZone = Spot(0.71, 1.0);
        var mid = Spot(0.57, 0.95);
        var edge = Spot(0.42, 0.85);
        var vignette = Spot(0.23, 0.45);
        var grid = Spot(0.24, 0.55);

        // Ink hues follow the remaining album accents (most distinct from the spotlight first).
        var others = accents
            .Where(a => a.C >= 0.035)
            .Select(a => a.H)
            .OrderByDescending(h => OklabColorMath.AngularDistanceDegrees(h, hue))
            .ToArray();
        var warmHue = others.Length > 0 && OklabColorMath.AngularDistanceDegrees(others[0], hue) > 30
            ? others[0]
            : OklabColorMath.NormalizeDegrees(hue + 55);
        var coolHue = OklabColorMath.NormalizeDegrees(warmHue + 150);

        var ink0 = EnsureContrast(new OklchColor(0.30, 0.11, warmHue), core, textZone);
        var ink1 = EnsureContrast(new OklchColor(0.16, 0.025, hue), core, textZone);
        var ink2 = EnsureContrast(new OklchColor(0.34, 0.075, coolHue), core, textZone);

        return new DomeGridPalette(core, textZone, mid, edge, vignette, grid, ink0, ink1, ink2);
    }

    /// <summary>
    /// DesktopOverlay variant: transparent background, so inks become light tints of the same hues
    /// and the legibility pipeline draws a dark halo behind them.
    /// </summary>
    public DomeGridPalette ToDesktopVariant()
    {
        static RgbColor Lighten(RgbColor ink)
        {
            var lch = OklabColorMath.OklabToOklch(OklabColorMath.SrgbToOklab(ink));
            return OklabColorMath.OklchToSrgbGamutMapped(new OklchColor(0.93, Math.Min(lch.C, 0.07), lch.H));
        }

        return this with { Ink0 = Lighten(Ink0), Ink1 = Lighten(SpotlightCore), Ink2 = Lighten(Ink2) };
    }

    public static double RelativeLuminance(RgbColor c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));
    }

    public static double ContrastRatio(RgbColor a, RgbColor b)
    {
        var la = RelativeLuminance(a);
        var lb = RelativeLuminance(b);
        var (hi, lo) = la >= lb ? (la, lb) : (lb, la);
        return (hi + 0.05) / (lo + 0.05);
    }

    private static RgbColor EnsureContrast(OklchColor ink, RgbColor core, RgbColor textZone)
    {
        var current = ink;
        for (var i = 0; i < 40; i++)
        {
            var rgb = OklabColorMath.OklchToSrgbGamutMapped(current);
            if (ContrastRatio(rgb, core) >= MinCoreContrast && ContrastRatio(rgb, textZone) >= MinTextZoneContrast)
            {
                return rgb;
            }

            current = current with { L = Math.Max(0.05, current.L - 0.02), C = current.C * 0.97 };
        }

        return OklabColorMath.OklchToSrgbGamutMapped(current with { L = 0.05 });
    }
}
