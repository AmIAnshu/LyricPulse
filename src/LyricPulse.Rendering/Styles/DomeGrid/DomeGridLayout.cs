using System.Collections.Immutable;
using LyricPulse.Core.Models;
using SkiaSharp;

namespace LyricPulse.Rendering.Styles;

/// <summary>One lyric word placed in Dome Grid world space (DIP at zoom 1).</summary>
public readonly record struct DomeWord(
    int WordIndex,
    string DisplayText,
    SKPoint Center,
    float Scale,
    float TiltDegrees,
    int InkIndex,
    float Width,
    float Height,
    bool IsHero)
{
    /// <summary>Unrotated axis-aligned box used for overlap checks and camera framing.</summary>
    public SKRect Bounds => new(
        Center.X - (Width * 0.5f),
        Center.Y - (Height * 0.5f),
        Center.X + (Width * 0.5f),
        Center.Y + (Height * 0.5f));
}

/// <summary>A lyric line laid out as a staggered spatial phrase cluster in its own region of the grid.</summary>
public sealed record DomePhrase(int LineIndex, SKPoint Origin, ImmutableArray<DomeWord> Words, SKRect Bounds);

/// <summary>
/// Deterministic world-space phrase layout for Style #12 Dome Grid, matching the reference: connector words
/// small, content words medium, one oversized hero word per phrase on its own row; words stagger right and
/// down across half-grid-cells with playful ±6° tilts. Phrases are placed on a finite phrase sheet: slots are
/// filled left→right, top→down and, once the sheet is exhausted, wrap back to the top — so the camera always
/// whips to a phrase near the top of the grid instead of receding outward toward the end of the song. Pure
/// function of (lines, em size, measurer) so seeks and Gallery previews always rebuild the identical world.
/// </summary>
public sealed class DomeGridLayout
{
    public const float MaxTiltDegrees = 6.0f;
    public const float GridCellEm = 1.6f;
    public const float ConnectorScale = 0.62f;
    public const float ContentScale = 1.0f;
    public const float HeroScale = 1.85f;
    public const float BoxHeightEm = 0.92f;

    /// <summary>Finite phrase sheet: slots fill left→right, top→down and wrap back to the top.</summary>
    public const int SheetColumns = 5;
    public const int SheetRows = 10;

    /// <summary>Center-to-center spacing between sheet slots, in grid cells.</summary>
    public const float SheetSlotPitchCells = 8f;

    /// <summary>Extra clearance (in grid cells) kept between a slot's cluster and any occupied slot's.</summary>
    public const float SheetSlotMarginCells = 3f;

    private DomeGridLayout(ImmutableArray<DomePhrase> phrases, float emSize)
    {
        Phrases = phrases;
        LastSungLineIndex = phrases.LastOrDefault(p => !p.Words.IsEmpty)?.LineIndex ?? -1;
        EmSize = emSize;
        GridCell = emSize * GridCellEm;
    }

    public ImmutableArray<DomePhrase> Phrases { get; }

    /// <summary>Last line with words; most synced lyrics end with an empty timestamp line after it.</summary>
    public int LastSungLineIndex { get; }

    public float EmSize { get; }

    public float GridCell { get; }

    public DomePhrase? GetPhrase(int lineIndex) =>
        lineIndex >= 0 && lineIndex < Phrases.Length ? Phrases[lineIndex] : null;

    /// <param name="measureWidth">Returns the advance width of <c>text</c> at a font size in DIP.</param>
    public static DomeGridLayout Build(IReadOnlyList<LyricLine> lines, float emSize, Func<string, float, float> measureWidth)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(measureWidth);

        var em = float.IsFinite(emSize) && emSize > 1f ? emSize : 48f;
        var cell = em * GridCellEm;
        var phrases = ImmutableArray.CreateBuilder<DomePhrase>(lines.Count);
        var slots = SheetColumns * SheetRows;
        var slotPitch = cell * (SheetSlotPitchCells + SheetSlotMarginCells);
        var slotClearance = cell * SheetSlotMarginCells;
        var placedBounds = new List<SKRect>(lines.Count);

        for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
        {
            var line = lines[lineIndex];
            var local = LayoutPhraseLocal(line, lineIndex, em, cell, measureWidth);

            // Finite phrase sheet: slots fill left→right, top→down and, once the sheet is
            // exhausted, wrap back to the top — so the camera always whips within one bounded
            // sheet instead of receding outward toward the end of the song.
            var slot = lineIndex % slots;
            var origin = SlotOrigin(slot, slotPitch);
            var inflated = Inflate(Shift(local.Bounds, origin), slotClearance);
            for (var tries = 0; tries < slots && IntersectsAny(inflated, placedBounds); tries++)
            {
                slot = (slot + 1) % slots;
                origin = SlotOrigin(slot, slotPitch);
                inflated = Inflate(Shift(local.Bounds, origin), slotClearance);
            }

            var words = local.Words
                .Select(w => w with { Center = new SKPoint(w.Center.X + origin.X, w.Center.Y + origin.Y) })
                .ToImmutableArray();
            var bounds = words.IsEmpty
                ? new SKRect(origin.X - cell, origin.Y - cell, origin.X + cell, origin.Y + cell)
                : Union(words.Select(w => w.Bounds));
            phrases.Add(new DomePhrase(lineIndex, origin, words, bounds));
            placedBounds.Add(bounds);
        }

        return new DomeGridLayout(phrases.MoveToImmutable(), em);
    }

    /// <summary>
    /// Display casing: hero words are set in caps, alternating (by hash) between FULL CAPS and the
    /// reference's playful "ROaD / BeCaME / CaRe" form where a/e/i drop to lowercase after the first letter.
    /// </summary>
    public static string StyleHeroText(string text, uint hash)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var upper = text.ToUpperInvariant();
        if ((hash & 1u) == 0u)
        {
            return upper;
        }

        var chars = upper.ToCharArray();
        for (var i = 1; i < chars.Length; i++)
        {
            if (chars[i] is 'A' or 'E' or 'I')
            {
                chars[i] = char.ToLowerInvariant(chars[i]);
            }
        }

        return new string(chars);
    }

    private static (ImmutableArray<DomeWord> Words, SKRect Bounds) LayoutPhraseLocal(
        LyricLine line,
        int lineIndex,
        float em,
        float cell,
        Func<string, float, float> measureWidth)
    {
        var source = line.Words;
        if (source.IsEmpty)
        {
            return (ImmutableArray<DomeWord>.Empty, SKRect.Empty);
        }

        var heroIndex = PickHeroIndex(source);
        var halfCell = cell * 0.5f;
        var rowLimit = cell * 7.0f;
        var placed = new List<DomeWord>(source.Length);
        var rowX = 0f;
        var rowY = 0f;
        var rowMaxHeight = 0f;

        for (var i = 0; i < source.Length; i++)
        {
            var raw = source[i].Text.Trim();
            var wordHash = StyleLayoutHelper.DeterministicHash((lineIndex * 131) + i, raw);
            var isHero = i == heroIndex;
            var isConnector = !isHero && StyleLayoutHelper.IsConnectorWord(raw);
            var scale = isHero ? HeroScale : isConnector ? ConnectorScale : ContentScale;
            var display = isHero ? StyleHeroText(raw, wordHash >> 3) : raw;
            if (display.Length == 0)
            {
                display = "·";
            }

            var size = em * scale;
            var width = MathF.Max(size * 0.4f, measureWidth(display, size));
            var height = size * BoxHeightEm;
            var tiltLimit = isHero ? 2.5f : MaxTiltDegrees;
            var tilt = ((((wordHash >> 8) & 0xFFFF) / 65535f) * 2f - 1f) * tiltLimit;
            var ink = isHero ? 0 : isConnector ? 1 + (int)((wordHash >> 4) % 2u) : (int)((wordHash >> 5) % 3u);

            float cx;
            float cy;
            if (placed.Count == 0)
            {
                cx = width * 0.5f;
                cy = 0f;
                rowMaxHeight = height;
            }
            else if (isHero || rowX + width > rowLimit)
            {
                // New row: hero words drop below the cluster, slightly indented like "CONTROL" / "VICTIM".
                rowY += (rowMaxHeight * 0.5f) + (height * 0.5f) + (halfCell * 0.35f);
                rowX = isHero ? -halfCell : halfCell * (((wordHash >> 2) & 1u) == 0u ? 0f : 1f);
                cx = rowX + (width * 0.5f);
                cy = rowY;
                rowMaxHeight = height;
            }
            else
            {
                // Same row: step right with a playful vertical stagger (Life → out ↘ / of ↙ in the reference).
                var stagger = (((wordHash >> 12) & 3u) - 1.5f) * (halfCell * 0.32f);
                cx = rowX + (halfCell * 0.25f) + (width * 0.5f);
                cy = rowY + stagger;
                rowMaxHeight = MathF.Max(rowMaxHeight, height + MathF.Abs(stagger) * 2f);
            }

            // Snap to the grid's quarter-cells so words visibly sit "in" cells.
            var quarter = cell * 0.25f;
            cy = MathF.Round(cy / quarter) * quarter;

            var word = new DomeWord(i, display, new SKPoint(cx, cy), scale, tilt, ink, width, height, isHero);
            word = ResolveOverlap(word, placed, quarter);
            placed.Add(word);
            rowX = word.Bounds.Right;
        }

        var bounds = Union(placed.Select(w => w.Bounds));
        // Center the cluster on its local origin so the camera frames it symmetrically.
        var shift = new SKPoint(-bounds.MidX, -bounds.MidY);
        var centered = placed
            .Select(w => w with { Center = new SKPoint(w.Center.X + shift.X, w.Center.Y + shift.Y) })
            .ToImmutableArray();
        return (centered, Union(centered.Select(w => w.Bounds)));
    }

    private static int PickHeroIndex(ImmutableArray<LyricWord> words)
    {
        var best = -1;
        var bestScore = -1f;
        for (var i = 0; i < words.Length; i++)
        {
            var text = StyleLayoutHelper.TrimPunctuation(words[i].Text);
            if (text.Length == 0 || StyleLayoutHelper.IsConnectorWord(text))
            {
                continue;
            }

            // Prefer long words late in the line (reference heroes: CONTROL, ROaD, VICTIM, Schedule, CaRe).
            var score = text.Length + (i / (float)Math.Max(1, words.Length - 1) * 2.5f);
            if (score >= bestScore)
            {
                bestScore = score;
                best = i;
            }
        }

        return best >= 0 ? best : words.Length - 1;
    }

    private static DomeWord ResolveOverlap(DomeWord word, List<DomeWord> placed, float step)
    {
        var candidate = word;
        for (var attempt = 0; attempt < 24; attempt++)
        {
            var collision = placed.FirstOrDefault(p => Inflate(p.Bounds, step * 0.15f).IntersectsWith(candidate.Bounds));
            if (collision.DisplayText is null)
            {
                return candidate;
            }

            candidate = candidate with { Center = new SKPoint(candidate.Center.X, candidate.Center.Y + step) };
        }

        return candidate;
    }

    /// <summary>World origin of sheet slot <paramref name="slot"/>: column-major across a 5 × 10 grid, 8 cells of pitch.</summary>
    private static SKPoint SlotOrigin(int slot, float slotPitch)
    {
        var column = slot % SheetColumns;
        var row = slot / SheetColumns;
        return new SKPoint(column * slotPitch, row * slotPitch);
    }

    private static bool IntersectsAny(SKRect candidate, List<SKRect> placedBounds)
    {
        for (var i = 0; i < placedBounds.Count; i++)
        {
            if (placedBounds[i].IntersectsWith(candidate))
            {
                return true;
            }
        }

        return false;
    }

    private static SKRect Shift(SKRect r, SKPoint by) =>
        new(r.Left + by.X, r.Top + by.Y, r.Right + by.X, r.Bottom + by.Y);

    private static SKRect Inflate(SKRect r, float by) => new(r.Left - by, r.Top - by, r.Right + by, r.Bottom + by);

    private static SKRect Union(IEnumerable<SKRect> rects)
    {
        var any = false;
        var result = SKRect.Empty;
        foreach (var r in rects)
        {
            if (!any)
            {
                result = r;
                any = true;
            }
            else
            {
                result = SKRect.Union(result, r);
            }
        }

        return result;
    }
}
