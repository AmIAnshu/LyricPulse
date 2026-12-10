using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using LyricPulse.Core.Models;

namespace LyricPulse.Rendering.Styles;

/// <summary>Syntax role of a Code Glow token, which picks its ink.</summary>
internal enum CodeTokenKind
{
    Keyword,
    Method,
    Identifier,
    String,
    Punctuation
}

/// <summary>When a punctuation token appears relative to the sung words.</summary>
internal enum CodeRevealRule
{
    /// <summary>A sung word: its characters type in while the singer says it.</summary>
    Word,

    /// <summary>Appears the instant word <see cref="CodeTokenSpec.WordIndex"/> starts (it precedes that word).</summary>
    BeforeWord,

    /// <summary>Appears once word <see cref="CodeTokenSpec.WordIndex"/> is fully typed (it closes that word).</summary>
    AfterWord
}

/// <summary>
/// One token of a codified lyric line. Sung words keep their own text (only stray edge punctuation is
/// trimmed); every other token is decorative code syntax that never invents lyric content.
/// </summary>
internal readonly record struct CodeTokenSpec(
    string Text,
    CodeTokenKind Kind,
    int WordIndex,
    CodeRevealRule Rule,
    bool IsPill = false,
    bool IsSquiggle = false);

/// <summary>A lyric line rewritten as one line of glowing TypeScript.</summary>
internal sealed record CodeLineSpec(int LineIndex, ImmutableArray<CodeTokenSpec> Tokens, int WordCount, bool HasLint, bool HasPill);

/// <summary>
/// Style #16 Code Glow: turns lyric lines into deterministic pseudo-TypeScript
/// (<c>but.you(should, know);</c>, <c>while (i.would(rather, burn).forever) {</c>, <c>that.i("died slow");</c>).
/// Words repeated across the song become emerald pills; one standout word on some lines gets a lint squiggle.
/// </summary>
internal static partial class CodeGlowCodifier
{
    public const int MaxArgsPerCall = 2;
    public const int MinPillLetters = 4;
    public const int MinSquiggleLetters = 6;

    private static readonly FrozenSet<string> Keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "if", "while", "for", "when", "until", "return", "let", "do", "try", "else", "new", "break", "await", "yield"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private const string EdgePunctuation = ",.;:!?\"“”‘’'()[]{}…-–—";

    /// <summary>Normalized words (lower case, edge punctuation trimmed) that are sung on two or more lines.</summary>
    public static FrozenSet<string> FindRepeatedWords(LyricsDocument? document)
    {
        if (document is null || document.Lines.IsEmpty)
        {
            return FrozenSet<string>.Empty;
        }

        var firstLine = new Dictionary<string, int>(StringComparer.Ordinal);
        var repeated = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in document.Lines)
        {
            foreach (var word in line.Words)
            {
                var key = Normalize(word.Text);
                if (key.Length < MinPillLetters || Keywords.Contains(key) || StyleLayoutHelper.IsConnectorWord(key))
                {
                    continue;
                }

                if (!firstLine.TryAdd(key, line.Index) && firstLine[key] != line.Index)
                {
                    repeated.Add(key);
                }
            }
        }

        return repeated.ToFrozenSet(StringComparer.Ordinal);
    }

    public static CodeLineSpec Codify(LyricLine line, FrozenSet<string> repeatedWords)
    {
        ArgumentNullException.ThrowIfNull(line);
        repeatedWords ??= FrozenSet<string>.Empty;

        string[] words = line.Words.IsEmpty
            ? [TrimEdges(line.RawText.Trim())]
            : line.Words.Select(w => TrimEdges(w.Text)).ToArray();
        var count = words.Length;
        var tokens = ImmutableArray.CreateBuilder<CodeTokenSpec>(count * 3);
        if (count == 0 || (count == 1 && words[0].Length == 0))
        {
            return new CodeLineSpec(line.Index, tokens.ToImmutable(), 0, false, false);
        }

        var pillWord = -1;
        var squiggleWord = -1;
        var bestSquiggleLength = MinSquiggleLetters - 1;
        for (var i = 0; i < count; i++)
        {
            var key = Normalize(words[i]);
            if (pillWord < 0 && repeatedWords.Contains(key))
            {
                pillWord = i;
            }
        }

        // Roughly every third line flags its longest word, like a linter that only nags now and then.
        var lintLine = StyleLayoutHelper.DeterministicHash(line.Index, line.RawText) % 3u == 0u;
        if (lintLine)
        {
            for (var i = 0; i < count; i++)
            {
                var length = Normalize(words[i]).Length;
                if (i != pillWord && length > bestSquiggleLength && !Keywords.Contains(words[i]))
                {
                    squiggleWord = i;
                    bestSquiggleLength = length;
                }
            }
        }

        var index = 0;
        var openCondition = false;
        if (count > 1 && Keywords.Contains(words[0]))
        {
            tokens.Add(Word(words, 0, CodeTokenKind.Keyword, pillWord, squiggleWord));
            tokens.Add(new CodeTokenSpec(" (", CodeTokenKind.Punctuation, 1, CodeRevealRule.BeforeWord));
            openCondition = true;
            index = 1;
        }

        tokens.Add(Word(words, index, CodeTokenKind.Identifier, pillWord, squiggleWord));
        index++;

        // The second call of a longer line becomes a string literal: that.i("died slow").
        var stringCall = count >= 5 && (StyleLayoutHelper.DeterministicHash(line.Index, line.RawText) & 1u) == 1u;
        var callNumber = 0;
        var openArgs = false;
        var argCount = 0;
        var inString = false;
        while (index < count)
        {
            if (!openArgs)
            {
                tokens.Add(new CodeTokenSpec(".", CodeTokenKind.Punctuation, index, CodeRevealRule.BeforeWord));
                tokens.Add(Word(words, index, CodeTokenKind.Method, pillWord, squiggleWord));
                index++;
                callNumber++;
                if (index < count)
                {
                    inString = stringCall && callNumber == 1;
                    tokens.Add(new CodeTokenSpec(inString ? "(\"" : "(", inString ? CodeTokenKind.String : CodeTokenKind.Punctuation, index, CodeRevealRule.BeforeWord));
                    openArgs = true;
                    argCount = 0;
                }

                continue;
            }

            if (argCount > 0)
            {
                tokens.Add(inString
                    ? new CodeTokenSpec(" ", CodeTokenKind.String, index, CodeRevealRule.BeforeWord)
                    : new CodeTokenSpec(", ", CodeTokenKind.Punctuation, index, CodeRevealRule.BeforeWord));
            }

            tokens.Add(Word(words, index, inString ? CodeTokenKind.String : CodeTokenKind.Identifier, inString ? -1 : pillWord, squiggleWord));
            index++;
            argCount++;
            if (argCount >= MaxArgsPerCall || index >= count)
            {
                tokens.Add(new CodeTokenSpec(inString ? "\")" : ")", inString ? CodeTokenKind.String : CodeTokenKind.Punctuation, index - 1, CodeRevealRule.AfterWord));
                openArgs = false;
                inString = false;
            }
        }

        tokens.Add(new CodeTokenSpec(openCondition ? ") {" : ";", CodeTokenKind.Punctuation, count - 1, CodeRevealRule.AfterWord));
        return new CodeLineSpec(line.Index, tokens.ToImmutable(), count, squiggleWord >= 0, tokens.Any(t => t.IsPill));
    }

    /// <summary>Longest identifier the editor header and boot command will show (cut on a word boundary).</summary>
    public const int MaxFunctionNameLength = 18;

    /// <summary>
    /// <c>merryChristmas</c> from "Merry Christmas": the clean title (no featured artists or edition suffixes) in
    /// camelCase, letters and digits only, cut on a word boundary at <see cref="MaxFunctionNameLength"/> characters;
    /// falls back to <c>untitled</c>.
    /// </summary>
    public static string ToFunctionName(string? title)
    {
        var builder = new StringBuilder(MaxFunctionNameLength + 8);
        foreach (var word in SplitIdentifierWords(CleanTrackTitle(title)))
        {
            var piece = builder.Length == 0
                ? (char.IsDigit(word[0]) ? "_" : string.Empty) + word.ToLowerInvariant()
                : char.ToUpperInvariant(word[0]) + word[1..];
            if (builder.Length > 0 && builder.Length + piece.Length > MaxFunctionNameLength)
            {
                break;
            }

            builder.Append(piece);
            if (builder.Length >= MaxFunctionNameLength)
            {
                builder.Length = MaxFunctionNameLength;
                break;
            }
        }

        return builder.Length == 0 ? "untitled" : builder.ToString();
    }

    /// <summary>
    /// The song's own name: drops featured artists and edition tags such as <c>- With …</c>, <c>(feat. …)</c>,
    /// <c>[Remastered]</c>, <c>- Live</c>, keeping the original text when stripping would leave nothing.
    /// </summary>
    public static string CleanTrackTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var text = title.Trim();
        text = BracketedTag().Replace(text, " ");
        text = DashSuffix().Replace(text, string.Empty);
        text = InlineFeature().Replace(text, string.Empty);
        text = text.Trim(' ', '-', '–', '—', '·', ',', ':');
        return text.Length == 0 ? title.Trim() : text;
    }

    private static IEnumerable<string> SplitIdentifierWords(string text)
    {
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var isWordChar = i < text.Length && char.IsLetterOrDigit(text[i]);
            if (isWordChar && start < 0)
            {
                start = i;
            }
            else if (!isWordChar && start >= 0)
            {
                yield return text[start..i];
                start = -1;
            }
        }
    }

    /// <summary>Any <c>[…]</c> group, or a <c>(…)</c> group after the start of the title.</summary>
    [GeneratedRegex(@"\[[^\]]*\]|(?<=\S.*)\s*\([^)]*\)", RegexOptions.CultureInvariant, 200)]
    private static partial Regex BracketedTag();

    /// <summary><c> - With X</c>, <c> – feat. X</c>, <c> - Remastered 2011</c>, <c> - Live at …</c> and similar edition suffixes.</summary>
    [GeneratedRegex(@"\s+[-–—]\s+(?:with|feat\.?|ft\.?|featuring|prod\.?|remaster(?:ed)?|\d{4}\s+remaster(?:ed)?|live|acoustic|radio|single|album|extended|original|edit|version|mix|remix|from|mono|stereo|deluxe|bonus|demo|instrumental|sped|slowed|reverb|lofi|lo-fi)\b.*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 200)]
    private static partial Regex DashSuffix();

    /// <summary>Unbracketed <c>feat. X</c> / <c>ft. X</c> / <c>featuring X</c> to the end of the title.</summary>
    [GeneratedRegex(@"\s+(?:feat\.|ft\.|featuring)\s+.*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 200)]
    private static partial Regex InlineFeature();

    internal static string TrimEdges(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var start = 0;
        var end = text.Length;
        while (start < end && EdgePunctuation.Contains(text[start], StringComparison.Ordinal))
        {
            start++;
        }

        while (end > start && EdgePunctuation.Contains(text[end - 1], StringComparison.Ordinal))
        {
            end--;
        }

        // A word that is nothing but punctuation stays as sung.
        return start < end ? text[start..end] : text;
    }

    internal static string Normalize(string text) => TrimEdges(text).ToLowerInvariant();

    private static CodeTokenSpec Word(string[] words, int index, CodeTokenKind kind, int pillWord, int squiggleWord) =>
        new(words[index], kind, index, CodeRevealRule.Word, IsPill: index == pillWord, IsSquiggle: index == squiggleWord);
}
