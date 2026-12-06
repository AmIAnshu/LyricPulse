using System.Collections.Frozen;
using System.Collections.Immutable;
using LyricPulse.Core.Models;
using SkiaSharp;

namespace LyricPulse.Rendering.Styles;

/// <summary>Kinds of phrase decoration drawn by Dome Grid Visual.</summary>
public enum DomeDecorationKind
{
    /// <summary>Die-cut vector sticker for a word with a semantic visual match (fire, heart, moon…).</summary>
    Sticker = 0,

    /// <summary>Hand-drawn underline that draws on beneath the hero word.</summary>
    Swoosh = 1,

    /// <summary>Short burst rays flaring off a loud or high-energy word.</summary>
    Burst = 2,

    /// <summary>Twinkling four-point sparkles beside a soft or dreamy word.</summary>
    Sparkles = 3,

    /// <summary>Loose circle scribble around a repeated or stressed word.</summary>
    Scribble = 4
}

/// <summary>
/// One decoration placed in Dome Grid world space (DIP at zoom 1). <see cref="Center"/> is the decoration's own
/// anchor: the sticker centre for stickers, the target word centre for ink graphics (which are drawn in that
/// word's tilted frame around its <see cref="WordSize"/> box).
/// </summary>
public readonly record struct DomeDecoration(
    DomeDecorationKind Kind,
    int WordIndex,
    SKPoint Center,
    float Size,
    float TiltDegrees,
    int InkIndex,
    SKSize WordSize,
    float Side,
    WordVisualMatch? Visual)
{
    /// <summary>Axis-aligned world bounds the decoration may paint into.</summary>
    public SKRect Bounds => Kind switch
    {
        DomeDecorationKind.Sticker => new SKRect(Center.X - (Size * 0.5f), Center.Y - (Size * 0.5f), Center.X + (Size * 0.5f), Center.Y + (Size * 0.5f)),
        _ => SKRect.Inflate(
            new SKRect(Center.X - (WordSize.Width * 0.5f), Center.Y - (WordSize.Height * 0.5f), Center.X + (WordSize.Width * 0.5f), Center.Y + (WordSize.Height * 0.5f)),
            Size,
            Size)
    };
}

/// <summary>
/// Deterministic per-phrase decoration planner for Style #13 Dome Grid Visual: at most one sticker and one ink
/// graphic per phrase, never on connector words, and a sticker is only placed where it overlaps no word box.
/// Pure function of (phrase, line) so seeks and Gallery previews always rebuild the identical decorations.
/// </summary>
public static class DomeGridDecorations
{
    public const float StickerSizeEm = 1.45f;
    public const float HeroStickerSizeEm = 1.9f;
    public const float MaxStickerTiltDegrees = 12f;

    private static readonly FrozenSet<string> EnergyWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "fire", "burn", "burning", "explode", "boom", "bang", "wild", "loud", "run", "running", "fly", "flying",
        "high", "jump", "crazy", "power", "fight", "scream", "shout", "thunder", "lightning", "rush", "dance",
        "break", "go", "now", "alive", "rise", "electric", "blast", "aag", "jalwa", "dhoom", "nach", "naach"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> SoftWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "night", "tonight", "midnight", "dream", "dreams", "dreaming", "star", "stars", "moon", "love", "light",
        "shine", "shining", "glow", "sky", "heart", "silver", "angel", "magic", "gold", "golden", "soft", "quiet",
        "beautiful", "sparkle", "glitter", "heaven", "baby", "pyaar", "pyar", "chand", "sapna", "sapne", "raat",
        "dil", "ishq", "tara", "taare"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Plans the decorations for one phrase. <paramref name="em"/> is the layout em size in DIP.</summary>
    public static ImmutableArray<DomeDecoration> Plan(DomePhrase phrase, LyricLine line, float em)
    {
        ArgumentNullException.ThrowIfNull(phrase);
        ArgumentNullException.ThrowIfNull(line);
        if (phrase.Words.IsEmpty || line.Words.IsEmpty)
        {
            return ImmutableArray<DomeDecoration>.Empty;
        }

        var hash = StyleLayoutHelper.DeterministicHash(phrase.LineIndex, line.RawText + "|dome-fx");
        var result = ImmutableArray.CreateBuilder<DomeDecoration>(2);

        var sticker = PlanSticker(phrase, line, em, hash);
        if (sticker is { } s)
        {
            result.Add(s);
        }

        var graphic = PlanGraphic(phrase, line, em, hash, sticker?.WordIndex ?? -1);
        if (graphic is { } g)
        {
            result.Add(g);
        }

        return result.ToImmutable();
    }

    private static DomeDecoration? PlanSticker(DomePhrase phrase, LyricLine line, float em, uint hash)
    {
        DomeWord? best = null;
        WordVisualMatch? bestVisual = null;
        var bestScore = float.NegativeInfinity;
        foreach (var word in phrase.Words)
        {
            if (word.WordIndex >= line.Words.Length)
            {
                continue;
            }

            var lyricWord = line.Words[word.WordIndex];
            if (lyricWord.Visual is not { } visual || StyleLayoutHelper.IsConnectorWord(lyricWord.Text))
            {
                continue;
            }

            // Exact lexicon hits beat stems/semantic neighbours, then confidence; ties go to the later
            // (usually stressed) word.
            var score = visual.Confidence + (visual.IsExactMatch ? 1f : 0f);
            if (score >= bestScore)
            {
                best = word;
                bestVisual = visual;
                bestScore = score;
            }
        }

        if (best is not { } target || bestVisual is null)
        {
            return null;
        }

        var size = em * (target.IsHero ? HeroStickerSizeEm : StickerSizeEm);
        var gap = em * 0.12f;
        var half = size * 0.5f;
        var b = target.Bounds;

        // Candidate slots hug the word's corners and sides; the hash picks which side is tried first.
        Span<SKPoint> slots =
        [
            new(b.Right + half + gap, b.Top + (half * 0.35f)),
            new(b.Left - half - gap, b.Top + (half * 0.35f)),
            new(b.Right + half + gap, b.Bottom - (half * 0.35f)),
            new(b.Left - half - gap, b.Bottom - (half * 0.35f)),
            new(b.MidX + (b.Width * 0.25f), b.Top - half - gap),
            new(b.MidX - (b.Width * 0.25f), b.Bottom + half + gap)
        ];

        var preferLeft = ((hash >> 3) & 1u) == 1u;
        for (var attempt = 0; attempt < slots.Length; attempt++)
        {
            var index = preferLeft && attempt < 4 ? attempt ^ 1 : attempt;
            var center = slots[index];
            var box = new SKRect(center.X - half, center.Y - half, center.X + half, center.Y + half);
            if (OverlapsAnyWord(phrase, box, gap * 0.5f))
            {
                continue;
            }

            var tiltSign = ((hash >> 7) & 1u) == 0u ? 1f : -1f;
            var tilt = tiltSign * (6f + (((hash >> 9) & 0x7u) * (MaxStickerTiltDegrees - 6f) / 7f));
            return new DomeDecoration(
                DomeDecorationKind.Sticker,
                target.WordIndex,
                center,
                size,
                tilt,
                target.InkIndex,
                new SKSize(target.Width, target.Height),
                center.X >= target.Center.X ? 1f : -1f,
                bestVisual);
        }

        return null;
    }

    private static DomeDecoration? PlanGraphic(DomePhrase phrase, LyricLine line, float em, uint hash, int stickerWordIndex)
    {
        var energy = FindWord(phrase, line, w => EnergyWords.Contains(w), stickerWordIndex);
        var lineIsLoud = line.RawText.Contains('!', StringComparison.Ordinal);
        if (energy is null && lineIsLoud)
        {
            energy = FindHero(phrase);
        }

        if (energy is { } e)
        {
            return Graphic(DomeDecorationKind.Burst, e, em * 0.55f, hash);
        }

        var repeated = FindRepeatedWord(phrase, line);
        if (repeated is { } r)
        {
            return Graphic(DomeDecorationKind.Scribble, r, em * 0.22f, hash);
        }

        var soft = FindWord(phrase, line, w => SoftWords.Contains(w), stickerWordIndex) ??
                   FindWord(phrase, line, w => SoftWords.Contains(w), -1);
        if (soft is { } so)
        {
            return Graphic(DomeDecorationKind.Sparkles, so, em * 0.5f, hash);
        }

        if (FindHero(phrase) is { } hero)
        {
            return Graphic(DomeDecorationKind.Swoosh, hero, em * 0.3f, hash);
        }

        return null;
    }

    private static DomeDecoration Graphic(DomeDecorationKind kind, DomeWord word, float size, uint hash) => new(
        kind,
        word.WordIndex,
        word.Center,
        size,
        word.TiltDegrees,
        word.InkIndex,
        new SKSize(word.Width, word.Height),
        ((hash >> 11) & 1u) == 0u ? 1f : -1f,
        Visual: null);

    private static DomeWord? FindHero(DomePhrase phrase)
    {
        foreach (var word in phrase.Words)
        {
            if (word.IsHero)
            {
                return word;
            }
        }

        return null;
    }

    private static DomeWord? FindWord(DomePhrase phrase, LyricLine line, Func<string, bool> predicate, int skipWordIndex)
    {
        DomeWord? found = null;
        foreach (var word in phrase.Words)
        {
            if (word.WordIndex >= line.Words.Length || word.WordIndex == skipWordIndex)
            {
                continue;
            }

            var text = StyleLayoutHelper.TrimPunctuation(line.Words[word.WordIndex].Text);
            if (text.Length > 0 && !StyleLayoutHelper.IsConnectorWord(text) && predicate(text))
            {
                // Prefer the hero, else the last match (stress usually lands late in the line).
                if (found is null || word.IsHero || found is { IsHero: false })
                {
                    found = word;
                }
            }
        }

        return found;
    }

    private static DomeWord? FindRepeatedWord(DomePhrase phrase, LyricLine line)
    {
        for (var i = 0; i < phrase.Words.Length; i++)
        {
            var a = phrase.Words[i];
            if (a.WordIndex >= line.Words.Length)
            {
                continue;
            }

            var textA = StyleLayoutHelper.TrimPunctuation(line.Words[a.WordIndex].Text);
            if (textA.Length < 2 || StyleLayoutHelper.IsConnectorWord(textA))
            {
                continue;
            }

            for (var j = i + 1; j < phrase.Words.Length; j++)
            {
                var b = phrase.Words[j];
                if (b.WordIndex < line.Words.Length &&
                    string.Equals(textA, StyleLayoutHelper.TrimPunctuation(line.Words[b.WordIndex].Text), StringComparison.OrdinalIgnoreCase))
                {
                    return a;
                }
            }
        }

        return null;
    }

    private static bool OverlapsAnyWord(DomePhrase phrase, SKRect box, float pad)
    {
        foreach (var word in phrase.Words)
        {
            if (SKRect.Inflate(word.Bounds, pad, pad).IntersectsWith(box))
            {
                return true;
            }
        }

        return false;
    }
}
