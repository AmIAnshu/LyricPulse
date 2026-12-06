using LyricPulse.Core.Color;
using LyricPulse.Core.Models;

namespace LyricPulse.Rendering.Styles;

/// <summary>
/// Dome Grid colour system: a glowing radial spotlight (core → text zone → mid → edge → dark vignette),
/// thin dark grid lines, and three dark high-contrast ink tones.
/// <see cref="Reference"/> reproduces the reference video (lavender spotlight, deep maroon / ink-black / deep teal)
/// for Demo Mode and tracks without art; <see cref="Resolve"/> re-tints that spotlight to the album accent hue in
/// OKLCH and darkens each ink until WCAG contrast is ≥ 4.5:1 against the core and ≥ 3:1 (large display text)
/// against the text zone.
/// <para>
/// Tracks with album art use <see cref="FromCover"/> instead: the blurred cover itself becomes the stage, so the
/// palette is measured from the cover's pixels (key hue, accents, lightness) and picks its ink polarity from the
/// cover's mood. On such a cover stage <see cref="SpotlightCore"/> is the pool tint, <see cref="SpotlightTextZone"/>
/// the typical colour behind the lyrics and <see cref="SpotlightMid"/> the worst case the inks were solved against.
/// </para>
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

    /// <summary>
    /// Cover stage: contrast every ink keeps against the worst 5% of the text zone (the darkest for dark inks,
    /// the brightest for light inks). Lyrics are large display text, so this is the WCAG large-text minimum.
    /// </summary>
    public const double MinWorstCaseContrast = 3.0;

    /// <summary>Share of <see cref="PoolAlpha"/> the cover-stage pool gradient still holds at <see cref="TextZoneStop"/>.</summary>
    public const float PoolTextZoneWeight = 0.92f;

    /// <summary>Text-zone luminance at or below which a cover always gets light inks (a dark, moody stage).</summary>
    private const double DarkCoverLuminance = 0.12;

    /// <summary>Text-zone luminance at or above which a cover always gets dark inks (a lit stage).</summary>
    private const double BrightCoverLuminance = 0.36;

    private const float MaxPoolAlpha = 0.96f;
    private const float PoolAlphaStep = 0.02f;
    private const float SpotlightPoolFloor = 0.30f;
    private const float ShadePoolFloor = 0.18f;
    private const double DarkInkReach = 0.10;
    private const double LightInkReach = 0.05;

    private static readonly double[] LinearChannel = BuildLinearChannelTable();

    // Cover-stage pool gradients: radial stops (0 = centre, 1 = viewport corner) and the share of PoolAlpha held at
    // each. Dark inks get a broad light spotlight that dies before the vignette; light inks a deep shade that thins
    // toward the corners but never quite leaves them.
    private static readonly float[] SpotlightPoolStops = [0f, TextZoneStop, 0.70f, 0.96f];
    private static readonly float[] SpotlightPoolWeights = [1f, PoolTextZoneWeight, 0.70f, 0f];
    private static readonly float[] ShadePoolStops = [0f, TextZoneStop, 0.72f, 1f];
    private static readonly float[] ShadePoolWeights = [1f, PoolTextZoneWeight, 0.75f, 0.55f];

    /// <summary>
    /// True for the album-true living-artwork stage: the blurred cover itself is the stage and
    /// <see cref="PoolColor"/> / <see cref="PoolAlpha"/> describe the legibility pool laid over its centre.
    /// </summary>
    public bool IsCoverStage { get; init; }

    /// <summary>Light inks on a dark stage (dark covers) instead of dark inks under a lit spotlight.</summary>
    public bool LightInks { get; init; }

    /// <summary>Tint of the cover-stage centre pool: a light spotlight for dark inks, a deep shade for light inks.</summary>
    public RgbColor PoolColor { get; init; }

    /// <summary>Pool opacity at the centre (0–1), the weakest that keeps every ink at its contrast targets.</summary>
    public float PoolAlpha { get; init; }

    /// <summary>Grid stroke opacity at rest (0–255); the beat lifts it.</summary>
    public byte GridAlpha { get; init; } = 200;

    /// <summary>Tight word and sticker drop shadow.</summary>
    public RgbColor Shadow { get; init; } = new(0x0B, 0x06, 0x1A);

    /// <summary>Opacity (0–255) of <see cref="Shadow"/> under a fully revealed word.</summary>
    public byte ShadowAlpha { get; init; } = 120;

    /// <summary>Deep disc behind Dome Grid Visual sticker icons (inside their white die-cut edge).</summary>
    public RgbColor StickerDisc { get; init; } = new(0x14, 0x12, 0x2A);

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
    /// Album-true palette for the living-artwork stage. <paramref name="coverPixels"/> (the whole blurred cover)
    /// give the key, accent and third hues and whether the art is greyscale; <paramref name="textZonePixels"/>
    /// (what the stage shows behind the lyrics) decide the ink polarity and the pool. Dark covers get light inks
    /// over a deep shade of their key hue, bright covers dark inks under a light tint of it, and mid-tone covers
    /// whichever needs the weaker pool. The pool is the weakest that keeps every ink at ≥ 4.5:1 against the typical
    /// text-zone colour and ≥ 3:1 against its worst 5%, so the cover shows through as much as legibility allows.
    /// </summary>
    /// <param name="coverPixels">Samples of the whole blurred cover.</param>
    /// <param name="textZonePixels">Samples of the stage behind the lyrics, before the pool.</param>
    /// <param name="textZoneStops">
    /// Radial gradient stop of each text-zone sample, so each is pooled exactly as strongly as the stage pools it;
    /// empty treats every sample as sitting at <see cref="TextZoneStop"/>.
    /// </param>
    public static DomeGridPalette FromCover(
        ReadOnlySpan<RgbColor> coverPixels,
        ReadOnlySpan<RgbColor> textZonePixels,
        ReadOnlySpan<float> textZoneStops = default)
    {
        if (coverPixels.IsEmpty || textZonePixels.IsEmpty)
        {
            return Reference;
        }

        if (!textZoneStops.IsEmpty && textZoneStops.Length != textZonePixels.Length)
        {
            throw new ArgumentException("Every text-zone sample needs its gradient stop.", nameof(textZoneStops));
        }

        var mood = CoverMood.Measure(coverPixels);
        var zone = textZonePixels.ToArray();
        var stops = textZoneStops.ToArray();
        var keys = new double[zone.Length];
        var composites = new RgbColor[zone.Length];
        for (var i = 0; i < zone.Length; i++)
        {
            keys[i] = RelativeLuminance(zone[i]);
        }

        Array.Sort(keys);
        var rawTypical = keys[zone.Length / 2];

        // Clearly dark or bright covers settle the polarity on their own; only the middle band compares the
        // cost of both pools, so most covers solve a single pool (this runs on the render thread per track).
        bool useLightInks;
        PoolSolution pick;
        if (rawTypical <= DarkCoverLuminance)
        {
            useLightInks = true;
            pick = SolvePool(lightInks: true, mood, zone, stops, keys, composites);
        }
        else if (rawTypical >= BrightCoverLuminance)
        {
            useLightInks = false;
            pick = SolvePool(lightInks: false, mood, zone, stops, keys, composites);
        }
        else
        {
            var dark = SolvePool(lightInks: false, mood, zone, stops, keys, composites);
            var light = SolvePool(lightInks: true, mood, zone, stops, keys, composites);
            useLightInks = Math.Abs(light.Cost - dark.Cost) > PoolAlphaStep * 1.5f
                ? light.Cost < dark.Cost
                : rawTypical < 0.20;
            pick = useLightInks ? light : dark;
        }

        return new DomeGridPalette(
            SpotlightCore: pick.Pool,
            SpotlightTextZone: pick.Typical,
            SpotlightMid: pick.Worst,
            SpotlightEdge: useLightInks ? mood.Tone(0.20, 0.5, 0.06) : mood.Tone(0.34, 0.5, 0.06),
            Vignette: useLightInks ? mood.Tone(0.12, 0.3, 0.035) : mood.Tone(0.21, 0.45, 0.05),
            GridLine: useLightInks ? mood.Tone(0.90, 0.4, 0.05) : mood.Tone(0.25, 0.55, 0.06),
            Ink0: pick.Ink0,
            Ink1: pick.Ink1,
            Ink2: pick.Ink2)
        {
            IsCoverStage = true,
            LightInks = useLightInks,
            PoolColor = pick.Pool,
            PoolAlpha = pick.Alpha,
            GridAlpha = useLightInks ? (byte)72 : (byte)170,
            Shadow = useLightInks ? mood.Tone(0.07, 0.25, 0.03) : mood.Tone(0.12, 0.3, 0.04),
            ShadowAlpha = useLightInks ? (byte)195 : (byte)115,
            StickerDisc = mood.Tone(0.19, 0.5, 0.06)
        };
    }

    /// <summary>Radial stops of the cover-stage pool gradient for the given ink polarity (do not modify).</summary>
    internal static float[] PoolStops(bool lightInks) => lightInks ? ShadePoolStops : SpotlightPoolStops;

    /// <summary>Share of <see cref="PoolAlpha"/> held at each of <see cref="PoolStops"/> (do not modify).</summary>
    internal static float[] PoolWeights(bool lightInks) => lightInks ? ShadePoolWeights : SpotlightPoolWeights;

    /// <summary>Share of <see cref="PoolAlpha"/> the pool gradient holds at radial <paramref name="stop"/>.</summary>
    public static float PoolWeightAt(float stop, bool lightInks)
    {
        var stops = PoolStops(lightInks);
        var weights = PoolWeights(lightInks);
        if (stop <= stops[0])
        {
            return weights[0];
        }

        for (var i = 1; i < stops.Length; i++)
        {
            if (stop <= stops[i])
            {
                var t = (stop - stops[i - 1]) / (stops[i] - stops[i - 1]);
                return weights[i - 1] + ((weights[i] - weights[i - 1]) * t);
            }
        }

        return weights[^1];
    }

    /// <summary>
    /// 8-bit sRGB source-over of <paramref name="over"/> at <paramref name="alpha"/> onto an opaque
    /// <paramref name="under"/>: how Skia paints the pool over the cover.
    /// </summary>
    public static RgbColor CompositeOver(RgbColor under, RgbColor over, double alpha)
    {
        var a = Math.Clamp(alpha, 0.0, 1.0);
        return new RgbColor(Blend(under.R, over.R, a), Blend(under.G, over.G, a), Blend(under.B, over.B, a));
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

    public static double RelativeLuminance(RgbColor c) =>
        (0.2126 * LinearChannel[c.R]) + (0.7152 * LinearChannel[c.G]) + (0.0722 * LinearChannel[c.B]);

    public static double ContrastRatio(RgbColor a, RgbColor b) => ContrastRatio(RelativeLuminance(a), RelativeLuminance(b));

    /// <summary>WCAG contrast ratio between two relative luminances.</summary>
    public static double ContrastRatio(double luminanceA, double luminanceB)
    {
        var (hi, lo) = luminanceA >= luminanceB ? (luminanceA, luminanceB) : (luminanceB, luminanceA);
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

    private static double[] BuildLinearChannelTable()
    {
        var table = new double[256];
        for (var v = 0; v < table.Length; v++)
        {
            var s = v / 255.0;
            table[v] = s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return table;
    }

    private static byte Blend(byte under, byte over, double alpha) =>
        (byte)Math.Round((over * alpha) + (under * (1.0 - alpha)));

    /// <summary>
    /// Raises the pool from its floor in small steps until the ink set fits over the pooled text zone. The text zone
    /// is re-composited and re-sorted at every step, so the reported typical and worst colours are what the inks
    /// were actually checked against.
    /// </summary>
    private static PoolSolution SolvePool(
        bool lightInks,
        CoverMood mood,
        RgbColor[] zone,
        float[] stops,
        double[] keys,
        RgbColor[] composites)
    {
        var pool = lightInks ? mood.Tone(0.30, 0.7, 0.085) : mood.Tone(0.93, 0.35, 0.04);
        var floor = lightInks ? ShadePoolFloor : SpotlightPoolFloor;
        var ladder = InkLadder(InkDesigns(lightInks, mood), lightInks);
        var typicalIndex = zone.Length / 2;
        var worstIndex = lightInks ? (int)((zone.Length - 1) * 0.95) : (int)((zone.Length - 1) * 0.05);
        var weights = new float[zone.Length];
        for (var i = 0; i < weights.Length; i++)
        {
            weights[i] = stops.Length == 0 ? PoolTextZoneWeight : PoolWeightAt(stops[i], lightInks);
        }

        for (var alpha = floor; ; alpha = MathF.Min(MaxPoolAlpha, alpha + PoolAlphaStep))
        {
            for (var i = 0; i < zone.Length; i++)
            {
                composites[i] = CompositeOver(zone[i], pool, alpha * weights[i]);
                keys[i] = RelativeLuminance(composites[i]);
            }

            // Only the luminance order matters; sorting bare keys is far cheaper than sorting key/colour pairs.
            Array.Sort(keys);
            var typical = keys[typicalIndex];
            var worst = keys[worstIndex];
            var fitted = TryFitInks(ladder, typical, worst, out var inks);
            if (fitted || alpha >= MaxPoolAlpha)
            {
                return new PoolSolution(
                    alpha,
                    alpha - floor,
                    pool,
                    inks.Ink0,
                    inks.Ink1,
                    inks.Ink2,
                    CompositeWithLuminance(composites, typical),
                    CompositeWithLuminance(composites, worst));
            }
        }
    }

    /// <summary>The first composite whose relative luminance is exactly <paramref name="luminance"/>.</summary>
    private static RgbColor CompositeWithLuminance(RgbColor[] composites, double luminance)
    {
        foreach (var c in composites)
        {
            if (RelativeLuminance(c) == luminance)
            {
                return c;
            }
        }

        return composites[0];
    }

    /// <summary>
    /// Every ink set the fitter may try, from the designed tones (no shift) to the full reach. The ladder does not
    /// depend on the pool, so it is built once per polarity instead of at every pool step.
    /// </summary>
    private static InkSet[] InkLadder(OklchColor[] designs, bool lightInks)
    {
        var reach = lightInks ? LightInkReach : DarkInkReach;
        var ladder = new List<InkSet>();
        var inks = new RgbColor[InkCount];
        var luminances = new double[InkCount];
        for (var shift = 0.0; shift <= reach + 1e-9; shift += 0.01)
        {
            var chromaScale = Math.Pow(lightInks ? 0.92 : 0.94, shift / 0.02);
            for (var i = 0; i < designs.Length; i++)
            {
                var design = designs[i];
                var lightness = lightInks ? Math.Min(0.99, design.L + shift) : Math.Max(0.05, design.L - shift);
                inks[i] = OklabColorMath.OklchToSrgbGamutMapped(design with { L = lightness, C = design.C * chromaScale });
                luminances[i] = RelativeLuminance(inks[i]);
            }

            ladder.Add(new InkSet(inks[0], inks[1], inks[2], luminances[0], luminances[1], luminances[2]));
        }

        return [.. ladder];
    }

    /// <summary>
    /// Shifts the whole ink set darker (or lighter) by the smallest step that clears both contrast targets. Moving
    /// the set together keeps the designed lightness spacing, so the three tones stay distinct. Without a fit, the
    /// furthest-shifted set is returned.
    /// </summary>
    private static bool TryFitInks(InkSet[] ladder, double typical, double worst, out InkSet inks)
    {
        foreach (var set in ladder)
        {
            if (Fits(set.Y0) && Fits(set.Y1) && Fits(set.Y2))
            {
                inks = set;
                return true;
            }
        }

        inks = ladder[^1];
        return false;

        bool Fits(double y) =>
            ContrastRatio(y, typical) >= MinCoreContrast && ContrastRatio(y, worst) >= MinWorstCaseContrast;
    }

    private readonly record struct InkSet(RgbColor Ink0, RgbColor Ink1, RgbColor Ink2, double Y0, double Y1, double Y2);

    /// <summary>
    /// Ink designs before contrast fitting: an accent-hue ink, a near-black (or near-white) key-hue body ink and a
    /// third-hue ink, spaced in lightness so they stay distinct after fitting. Greyscale covers get neutral steps.
    /// </summary>
    private static OklchColor[] InkDesigns(bool lightInks, CoverMood mood)
    {
        if (mood.IsAchromatic)
        {
            return lightInks
                ? [new(0.89, 0, 0), new(0.985, 0, 0), new(0.80, 0, 0)]
                : [new(0.26, 0, 0), new(0.12, 0, 0), new(0.38, 0, 0)];
        }

        return lightInks
            ?
            [
                new(0.90, Math.Clamp(mood.AccentChroma * 0.55, 0.05, 0.10), mood.AccentHue),
                new(0.975, Math.Min(0.022, mood.KeyChroma * 0.2), mood.KeyHue),
                new(0.82, Math.Clamp(mood.ThirdChroma * 0.5, 0.045, 0.09), mood.ThirdHue)
            ]
            :
            [
                new(0.30, Math.Clamp(mood.AccentChroma * 0.8, 0.07, 0.12), mood.AccentHue),
                new(0.16, Math.Min(0.03, mood.KeyChroma * 0.2), mood.KeyHue),
                new(0.36, Math.Clamp(mood.ThirdChroma * 0.6, 0.05, 0.085), mood.ThirdHue)
            ];
    }

    private readonly record struct PoolSolution(
        float Alpha,
        float Cost,
        RgbColor Pool,
        RgbColor Ink0,
        RgbColor Ink1,
        RgbColor Ink2,
        RgbColor Typical,
        RgbColor Worst);

    /// <summary>
    /// Chroma-weighted hue analysis of a blurred cover: the key hue (where most of its colour sits), up to two more
    /// distinct hues (accent and third, else analogous neighbours of the key) and whether the art is greyscale.
    /// </summary>
    private readonly record struct CoverMood(
        double KeyHue,
        double KeyChroma,
        double AccentHue,
        double AccentChroma,
        double ThirdHue,
        double ThirdChroma,
        bool IsAchromatic)
    {
        private const int HueBins = 24;
        private const double BinDegrees = 360.0 / HueBins;
        private const double MinPixelChroma = 0.02;
        private const double MinMeanChroma = 0.012;
        private const double MinHueSeparation = 35.0;

        /// <summary>A stage tone in the key hue; greyscale covers stay neutral.</summary>
        public RgbColor Tone(double lightness, double chromaScale, double maxChroma) =>
            OklabColorMath.OklchToSrgbGamutMapped(new OklchColor(
                lightness,
                IsAchromatic ? 0.0 : Math.Min(maxChroma, KeyChroma * chromaScale),
                KeyHue));

        public static CoverMood Measure(ReadOnlySpan<RgbColor> pixels)
        {
            var weight = new double[HueBins];
            var sumA = new double[HueBins];
            var sumB = new double[HueBins];
            var count = new int[HueBins];
            var chroma = 0.0;
            foreach (var pixel in pixels)
            {
                var lab = OklabColorMath.SrgbToOklab(pixel);
                var c = Math.Sqrt((lab.A * lab.A) + (lab.B * lab.B));
                if (c < MinPixelChroma)
                {
                    continue;
                }

                var hue = OklabColorMath.NormalizeDegrees(Math.Atan2(lab.B, lab.A) * (180.0 / Math.PI));
                var bin = Math.Min(HueBins - 1, (int)(hue / BinDegrees));
                weight[bin] += c;
                sumA[bin] += lab.A;
                sumB[bin] += lab.B;
                count[bin]++;
                chroma += c;
            }

            if (chroma / pixels.Length < MinMeanChroma)
            {
                return new CoverMood(0, 0, 0, 0, 0, 0, IsAchromatic: true);
            }

            var smooth = new double[HueBins];
            for (var i = 0; i < HueBins; i++)
            {
                smooth[i] = weight[(i + HueBins - 1) % HueBins] + (2 * weight[i]) + weight[(i + 1) % HueBins];
            }

            var key = FindPeak(smooth, weight, sumA, sumB, count, minWeight: 0.0, avoid: [])!.Value;
            var accent = FindPeak(smooth, weight, sumA, sumB, count, key.Weight * 0.15, [key.Hue]);
            var accentHue = accent?.Hue ?? OklabColorMath.NormalizeDegrees(key.Hue + 25);
            var third = FindPeak(smooth, weight, sumA, sumB, count, key.Weight * 0.10, [key.Hue, accentHue]);

            return new CoverMood(
                key.Hue,
                key.Chroma,
                accentHue,
                accent?.Chroma ?? key.Chroma,
                third?.Hue ?? OklabColorMath.NormalizeDegrees(key.Hue - 40),
                third?.Chroma ?? key.Chroma,
                IsAchromatic: false);
        }

        /// <summary>Strongest smoothed hue bin at least <see cref="MinHueSeparation"/>° from every avoided hue.</summary>
        private static (double Hue, double Chroma, double Weight)? FindPeak(
            double[] smooth,
            double[] weight,
            double[] sumA,
            double[] sumB,
            int[] count,
            double minWeight,
            double[] avoid)
        {
            var best = -1;
            var bestWeight = minWeight;
            for (var i = 0; i < HueBins; i++)
            {
                var centre = (i + 0.5) * BinDegrees;
                if (smooth[i] <= bestWeight || avoid.Any(h => OklabColorMath.AngularDistanceDegrees(centre, h) < MinHueSeparation))
                {
                    continue;
                }

                best = i;
                bestWeight = smooth[i];
            }

            if (best < 0)
            {
                return null;
            }

            // Vector-average hue and mean chroma over the peak bin and its neighbours.
            double a = 0, b = 0, c = 0;
            var n = 0;
            for (var d = -1; d <= 1; d++)
            {
                var j = (best + d + HueBins) % HueBins;
                a += sumA[j];
                b += sumB[j];
                c += weight[j];
                n += count[j];
            }

            return (OklabColorMath.NormalizeDegrees(Math.Atan2(b, a) * (180.0 / Math.PI)), c / Math.Max(n, 1), bestWeight);
        }
    }
}
