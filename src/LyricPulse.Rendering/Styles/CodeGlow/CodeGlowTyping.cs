using LyricPulse.Core.Models;

namespace LyricPulse.Rendering.Styles;

/// <summary>
/// Where the typing caret is inside a line: <see cref="Word"/> is the latest word the singer has reached
/// (-1 before the first one) and <see cref="Fraction"/> how much of that word is typed (0..1).
/// </summary>
internal readonly record struct CodeCursor(int Word, double Fraction)
{
    public static CodeCursor NotStarted => new(-1, 0.0);

    public static CodeCursor Complete(int wordCount) => new(wordCount - 1, 1.0);

    public bool IsComplete(int wordCount) => Word >= wordCount - 1 && Fraction >= 1.0;
}

/// <summary>
/// Spoken-only reveal timing for Code Glow: a word starts typing exactly when it is sung and finishes
/// within its own duration (capped to a brisk typing pace), so nothing unsung ever lights up.
/// </summary>
internal static class CodeGlowTyping
{
    /// <summary>Longest share of a word's sung duration spent typing it.</summary>
    public const double TypingShareOfWord = 0.9;

    /// <summary>Typing pace for long held words, so a sustained note does not crawl.</summary>
    public const double SecondsPerCharacter = 0.075;

    public const double MinTypingSeconds = 0.08;

    public static CodeCursor ComputeCursor(LyricLine line, TimeSpan position, bool unsynced)
    {
        ArgumentNullException.ThrowIfNull(line);
        var words = line.Words;
        if (unsynced)
        {
            return CodeCursor.Complete(Math.Max(1, words.Length));
        }

        if (words.IsEmpty)
        {
            // Plain line without word timings: type the whole line across its own duration.
            return position < line.StartTime
                ? CodeCursor.NotStarted
                : new CodeCursor(0, TypedFraction(position - line.StartTime, line.EndTime - line.StartTime, line.RawText.Length));
        }

        if (position < words[0].StartTime)
        {
            return CodeCursor.NotStarted;
        }

        for (var j = words.Length - 1; j >= 0; j--)
        {
            var word = words[j];
            if (position >= word.StartTime)
            {
                return new CodeCursor(j, TypedFraction(position - word.StartTime, word.EndTime - word.StartTime, word.Text.Length));
            }
        }

        return CodeCursor.NotStarted;
    }

    /// <summary>Visible share (0..1) of a token at <paramref name="cursor"/>.</summary>
    public static float Reveal(in CodeTokenSpec token, CodeCursor cursor) => token.Rule switch
    {
        CodeRevealRule.Word => token.WordIndex < cursor.Word ? 1f
            : token.WordIndex == cursor.Word ? (float)Math.Clamp(cursor.Fraction, 0.0, 1.0)
            : 0f,
        CodeRevealRule.BeforeWord => token.WordIndex <= cursor.Word ? 1f : 0f,
        CodeRevealRule.AfterWord => token.WordIndex < cursor.Word || (token.WordIndex == cursor.Word && cursor.Fraction >= 1.0) ? 1f : 0f,
        _ => 0f
    };

    private static double TypedFraction(TimeSpan elapsed, TimeSpan duration, int characters)
    {
        var sung = Math.Max(duration.TotalSeconds, 0.06);
        var typing = Math.Min(sung * TypingShareOfWord, Math.Max(MinTypingSeconds, SecondsPerCharacter * Math.Max(1, characters)));
        return Math.Clamp(elapsed.TotalSeconds / typing, 0.0, 1.0);
    }
}
