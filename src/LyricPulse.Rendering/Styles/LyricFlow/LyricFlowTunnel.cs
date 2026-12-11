using System.Collections.Immutable;
using System.Text;
using LyricPulse.Core.Lyrics;
using LyricPulse.Core.Models;
using LyricPulse.Core.Runtime;
using LyricPulse.Rendering.Host;

namespace LyricPulse.Rendering.Styles.LyricFlow;

/// <summary>One word on the depth conveyor: which word, where it sits in depth, and how it leans left or right.</summary>
/// <param name="Depth">0 is the focal plane, 1..5 recede into the mist (fractional while the camera dollies); a departing word keeps the depth it left from.</param>
/// <param name="Stagger">-1..1 left/right lean of upcoming words; repeated words alternate and lean further.</param>
/// <param name="Fade">0..1 extra fade for words still far ahead in time.</param>
/// <param name="Depart">0..1 progress of a word rushing past the camera, or -1 for a word not departing.</param>
/// <param name="Key">Stable identity of the word (line index * 4096 + word index) for caching and change detection.</param>
internal readonly record struct TunnelWord(
    string Text,
    WordVisualMatch? Visual,
    float Depth,
    float Stagger,
    float Fade,
    float Depart,
    int Key)
{
    public bool IsDeparting => Depart >= 0f;
}

/// <summary>
/// Everything the tunnel draws on one frame: the word rushing out past the camera, the focal word, and up to four
/// upcoming words travelling in from the far mist. A fixed-size value with no collections, so sampling allocates nothing.
/// </summary>
/// <param name="CursorSpeed">How fast the camera is dollying forward, in depth slots per second.</param>
/// <param name="NextStartIn">Seconds until the next word starts, or infinity when none is near.</param>
internal readonly record struct TunnelFrame(
    TunnelWord? Departing,
    TunnelWord? Active,
    TunnelWord? Up1,
    TunnelWord? Up2,
    TunnelWord? Up3,
    TunnelWord? Up4,
    float ActiveAge,
    float PreviousDwell,
    float CursorSpeed,
    float NextStartIn)
{
    public static TunnelFrame Empty { get; } =
        new(null, null, null, null, null, null, 0f, float.PositiveInfinity, 0f, float.PositiveInfinity);

    public bool IsEmpty => Departing is null && Active is null && Up1 is null;
}

/// <summary>
/// Turns song position into depth-conveyor slots. Pure: the same position always gives the same frame, so a seek,
/// a pause or a gallery preview lands exactly where playback would have been.
/// </summary>
internal sealed class LyricFlowTunnel
{
    /// <summary>
    /// Longest the camera takes to dolly one slot forward when a word starts. Fast words get a shorter move so the
    /// dolly always finishes before the next word lands.
    /// </summary>
    public const float ArriveSeconds = 0.5f;

    /// <summary>Time a finished word takes to rush forward past the camera.</summary>
    public const float DepartSeconds = 0.62f;

    /// <summary>While a word holds, the camera keeps creeping forward up to this fraction of a slot.</summary>
    public const float CreepAmount = 0.12f;

    /// <summary>Time constant of the slow creep.</summary>
    public const float CreepSeconds = 1.6f;

    /// <summary>Extra depth the next word travels in from when it flies out of a break.</summary>
    public const float GapPull = 2.4f;

    /// <summary>Upcoming words shown, nearest first.</summary>
    public const int UpcomingCount = 4;

    /// <summary>A word holds the focal plane through a pause up to this long before it departs on its own.</summary>
    public const float HoldSeconds = 1.4f;

    /// <summary>How long a word lingers after it ends when the next word is far away.</summary>
    public const float LingerSeconds = 0.35f;

    /// <summary>Upcoming words start to fade in this far ahead of their start.</summary>
    public const float PreviewSeconds = 2.6f;

    /// <summary>Before the first lyric and in breaks, upcoming words appear only this close to their start.</summary>
    public const float GapPreviewSeconds = 1.6f;

    /// <summary>The longest a single word holds focus before it lingers out.</summary>
    public const float MaxWordSeconds = 3.5f;

    private const int MaxTokens = 48;
    private const int MaxCachedLines = 8;

    private readonly Dictionary<LyricLine, ImmutableArray<LyricWord>> _words = [];
    private readonly Token[] _tokens = new Token[MaxTokens];

    private readonly record struct Token(LyricWord Word, int LineIndex, int WordIndex, TimeSpan Start, TimeSpan End);

    public void Reset() => _words.Clear();

    /// <summary>Samples the conveyor at the packet's song position.</summary>
    public TunnelFrame Sample(FrameRenderPacket packet)
    {
        var slice = StyleLayoutHelper.ResolveSlice(packet);
        var position = packet.PlaybackSnapshot?.EffectivePosition ?? packet.SceneSnapshot.EffectivePosition;
        var document = packet.SceneSnapshot.Document ?? packet.PlaybackSnapshot?.Document;
        if (document is null || document.Lines.IsDefaultOrEmpty)
        {
            return TunnelFrame.Empty;
        }

        var messages = MessageThread.ForDocument(document);
        var count = 0;
        AppendLine(slice.PreviousLine, messages, ref count);
        AppendLine(slice.CurrentLine, messages, ref count);
        AppendLine(slice.NextLine, messages, ref count);
        if (slice.NextLine is { } next && next.Index + 1 < document.Lines.Length)
        {
            AppendLine(document.Lines[next.Index + 1], messages, ref count);
        }

        if (count == 0)
        {
            return TunnelFrame.Empty;
        }

        var reduced = packet.ReducedMotion;

        // The active word is the last one started whose display window still covers the position.
        var cursorIndex = -1;
        var activeIndex = -1;
        var departingIndex = -1;
        var departProgress = 0f;
        for (var i = 0; i < count; i++)
        {
            if (_tokens[i].Start > position)
            {
                break;
            }

            cursorIndex = i;
            var displayEnd = DisplayEnd(i, count);
            if (position < displayEnd)
            {
                activeIndex = i;
            }
            else
            {
                var sinceEnd = (float)(position - displayEnd).TotalSeconds;
                if (sinceEnd < DepartSeconds)
                {
                    departingIndex = i;
                    departProgress = sinceEnd / DepartSeconds;
                }
            }
        }

        // The camera cursor: word i sits at depth i - cursor. It dollies one slot forward as each word starts, then
        // keeps creeping while the word holds, so the whole tunnel is always gently moving toward the viewer.
        var firstUpcoming = cursorIndex >= 0 ? cursorIndex + 1 : FirstAfter(position, count);
        var nextStartIn = firstUpcoming >= 0 && firstUpcoming < count
            ? (float)(_tokens[firstUpcoming].Start - position).TotalSeconds
            : float.PositiveInfinity;
        var (cursor, speed) = cursorIndex >= 0 ? Cursor(cursorIndex, count, position, reduced) : (-1f, 0f);
        var inGap = activeIndex < 0;
        if (inGap && !reduced && float.IsFinite(nextStartIn))
        {
            // Out of a break, the next word flies in from deep in the mist as its entry nears.
            var q = Math.Clamp(nextStartIn / GapPreviewSeconds, 0f, 1f);
            cursor -= GapPull * q * q;
            speed += GapPull * 2f * q / GapPreviewSeconds;
        }

        TunnelWord? active = null;
        var activeAge = 0f;
        if (activeIndex >= 0)
        {
            var token = _tokens[activeIndex];
            activeAge = (float)(position - token.Start).TotalSeconds;
            active = Make(token, depth: activeIndex - cursor, depart: -1f, fade: 1f, previous: activeIndex > 0 ? _tokens[activeIndex - 1] : null);
        }

        TunnelWord? departing = null;
        if (departingIndex >= 0 && departingIndex != activeIndex && !reduced)
        {
            // It leaves from wherever the creep had carried it, so the hand-off never pops.
            var token = _tokens[departingIndex];
            var held = (float)(DisplayEnd(departingIndex, count) - token.Start).TotalSeconds - ArriveWindow(departingIndex, count);
            departing = Make(token, depth: -Creep(held), depart: departProgress, fade: 1f,
                previous: departingIndex > 0 ? _tokens[departingIndex - 1] : null);
        }

        Span<TunnelWord?> upcoming = [null, null, null, null];
        for (var rank = 0; rank < UpcomingCount && firstUpcoming >= 0 && firstUpcoming + rank < count; rank++)
        {
            var index = firstUpcoming + rank;
            var token = _tokens[index];
            var ahead = (float)(token.Start - position).TotalSeconds;
            // In a break the cover owns centre stage, so words only appear as the vocal is about to return.
            var window = inGap ? GapPreviewSeconds : PreviewSeconds;
            var fade = Math.Clamp((window - ahead) / 0.45f, 0f, 1f);
            if (fade <= 0f)
            {
                break;
            }

            var depth = index - cursor;
            if (depth >= TunnelProjection.FarDepth)
            {
                break;
            }

            upcoming[rank] = Make(token, depth: depth, depart: -1f, fade: fade, previous: index > 0 ? _tokens[index - 1] : null);
        }

        var previousDwell = activeIndex > 0
            ? (float)(_tokens[activeIndex].Start - _tokens[activeIndex - 1].Start).TotalSeconds
            : float.PositiveInfinity;
        return new TunnelFrame(departing, active, upcoming[0], upcoming[1], upcoming[2], upcoming[3], activeAge, previousDwell,
            reduced ? 0f : speed, nextStartIn);
    }

    /// <summary>Camera position and speed while word <paramref name="k"/> is the latest one started.</summary>
    private (float Cursor, float Speed) Cursor(int k, int count, TimeSpan position, bool reduced)
    {
        if (reduced)
        {
            return (k, 0f);
        }

        var sinceStart = (float)(position - _tokens[k].Start).TotalSeconds;
        var arrive = ArriveWindow(k, count);
        var from = k - 1f;
        if (k > 0)
        {
            var previousHeld = (float)(_tokens[k].Start - _tokens[k - 1].Start).TotalSeconds - ArriveWindow(k - 1, count);
            from += Creep(previousHeld);
        }

        if (sinceStart < arrive)
        {
            var u = Math.Max(0f, sinceStart / arrive);
            return (from + ((k - from) * Ease(u)), (k - from) * EaseSlope(u) / arrive);
        }

        var held = sinceStart - arrive;
        return (k + Creep(held), CreepAmount / CreepSeconds * MathF.Exp(-held / CreepSeconds));
    }

    private float ArriveWindow(int index, int count)
    {
        if (index + 1 >= count)
        {
            return ArriveSeconds;
        }

        var gap = (float)(_tokens[index + 1].Start - _tokens[index].Start).TotalSeconds;
        return Math.Clamp(0.92f * gap, 0.06f, ArriveSeconds);
    }

    private static float Creep(float held) => held <= 0f ? 0f : CreepAmount * (1f - MathF.Exp(-held / CreepSeconds));

    /// <summary>A soft ease-out: half smoothstep, half cubic, so the dolly launches gently and settles long.</summary>
    internal static float Ease(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        var u = 1f - t;
        return 0.5f * ((t * t * (3f - (2f * t))) + (1f - (u * u * u)));
    }

    private static float EaseSlope(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        var u = 1f - t;
        return 0.5f * ((6f * t * u) + (3f * u * u));
    }

    /// <summary>Words of a line with display-only speaker cues stripped and bracketed backing vocals grouped.</summary>
    internal ImmutableArray<LyricWord> GetWords(LyricLine line, string? visibleText)
    {
        if (_words.TryGetValue(line, out var words))
        {
            return words;
        }

        if (_words.Count >= MaxCachedLines)
        {
            _words.Clear();
        }

        if (string.IsNullOrWhiteSpace(visibleText))
        {
            words = [];
        }
        else if (line.Words.IsDefaultOrEmpty)
        {
            words = WordTimingInterpolator.SynthesizeWords(visibleText, line.StartTime, line.EndTime, line.EndTime, out _);
        }
        else
        {
            var raw = line.RawText.Trim();
            var prefix = raw[..Math.Max(0, raw.Length - visibleText.Length)].Count(c => !char.IsWhiteSpace(c));
            if (prefix == 0)
            {
                words = line.Words;
            }
            else
            {
                // Remove display-only speaker/section cues without moving the remaining
                // words onto newly interpolated timestamps or changing their indexes.
                var visible = ImmutableArray.CreateBuilder<LyricWord>(line.Words.Length);
                foreach (var word in line.Words)
                {
                    var start = 0;
                    while (start < word.Text.Length && prefix > 0)
                    {
                        if (!char.IsWhiteSpace(word.Text[start++]))
                        {
                            prefix--;
                        }
                    }

                    visible.Add(start == 0 ? word : word with { Text = word.Text[start..].TrimStart() });
                }

                words = visible.MoveToImmutable();
            }
        }

        words = GroupBracketedPhrases(words);
        _words.Add(line, words);
        return words;
    }

    /// <summary>Normalises a word for repeat detection: case-folded, punctuation trimmed.</summary>
    internal static bool IsRepeat(string a, string b)
    {
        var x = a.AsSpan().Trim(" ,.!?;:'\"’”()[]-");
        var y = b.AsSpan().Trim(" ,.!?;:'\"’”()[]-");
        return x.Length > 0 && x.Equals(y, StringComparison.OrdinalIgnoreCase);
    }

    private void AppendLine(LyricLine? line, ReadOnlySpan<MessageThread.Message> messages, ref int count)
    {
        if (line is null || line.IsInstrumentalBreak)
        {
            return;
        }

        var haveMessage = (uint)line.Index < (uint)messages.Length;
        var words = GetWords(line, haveMessage ? messages[line.Index].Text : line.RawText);
        for (var i = 0; i < words.Length && count < MaxTokens; i++)
        {
            var word = words[i];
            if (i > 0 && ReferenceEquals(words[i - 1], word))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(word.Text))
            {
                continue;
            }

            // Lines can overlap slightly; keep the stream in start order.
            if (count > 0 && word.StartTime < _tokens[count - 1].Start)
            {
                continue;
            }

            _tokens[count++] = new Token(word, line.Index, i, word.StartTime, word.EndTime);
        }
    }

    private TimeSpan DisplayEnd(int index, int count)
    {
        var token = _tokens[index];
        // Untimed tails can stretch to the next line; no single word holds the focal plane past MaxWordSeconds.
        var end = token.End > token.Start ? token.End : token.Start + TimeSpan.FromSeconds(0.2);
        var cap = token.Start + TimeSpan.FromSeconds(MaxWordSeconds);
        if (end > cap)
        {
            end = cap;
        }
        if (index + 1 < count)
        {
            var next = _tokens[index + 1].Start;
            if ((next - end).TotalSeconds <= HoldSeconds)
            {
                return next;
            }
        }

        return end + TimeSpan.FromSeconds(LingerSeconds);
    }

    private int FirstAfter(TimeSpan position, int count)
    {
        for (var i = 0; i < count; i++)
        {
            if (_tokens[i].Start > position)
            {
                return i;
            }
        }

        return -1;
    }

    private static TunnelWord Make(Token token, float depth, float depart, float fade, Token? previous)
    {
        // Neighbouring words alternate sides; the magnitude is a stable hash so the layout never jitters.
        var key = (token.LineIndex * 4096) + token.WordIndex;
        var side = ((token.LineIndex + token.WordIndex) & 1) == 0 ? -1f : 1f;
        var magnitude = 0.55f + (0.45f * Hash01(key));
        if (previous is { } before && IsRepeat(before.Word.Text, token.Word.Text))
        {
            magnitude = 1.3f;
        }

        return new TunnelWord(token.Word.Text, token.Word.Visual, depth, side * magnitude, fade, depart, key);
    }

    internal static float Hash01(int value)
    {
        unchecked
        {
            var x = (uint)value * 0x9E3779B1u;
            x ^= x >> 15;
            x *= 0x85EBCA77u;
            x ^= x >> 13;
            return (x & 0xFFFF) / 65535f;
        }
    }

    private static ImmutableArray<LyricWord> GroupBracketedPhrases(ImmutableArray<LyricWord> words)
    {
        var brackets = new Stack<char>();
        ImmutableArray<LyricWord>.Builder? grouped = null;
        var first = -1;
        for (var i = 0; i < words.Length; i++)
        {
            foreach (var character in words[i].Text)
            {
                if (character is '(' or '[')
                {
                    if (brackets.Count == 0)
                    {
                        first = i;
                    }

                    brackets.Push(character == '(' ? ')' : ']');
                }
                else if (character is ')' or ']' && brackets.Count > 0)
                {
                    if (brackets.Pop() != character)
                    {
                        brackets.Clear();
                        first = -1;
                    }
                    else if (brackets.Count == 0 && first < i)
                    {
                        grouped ??= words.ToBuilder();
                        var text = new StringBuilder(words[first].Text);
                        for (var j = first + 1; j <= i; j++)
                        {
                            if (words[j - 1].IsSpaceSeparated)
                            {
                                text.Append(' ');
                            }

                            text.Append(words[j].Text);
                        }

                        var phrase = words[first] with { Text = text.ToString(), EndTime = words[i].EndTime };
                        for (var j = first; j <= i; j++)
                        {
                            grouped[j] = phrase;
                        }
                    }
                }
            }
        }

        return grouped?.MoveToImmutable() ?? words;
    }
}

/// <summary>
/// Affine pseudo-perspective for the depth conveyor: maps a word's depth to a uniform scale, a focal-relative
/// offset toward a vanishing point and an opacity. Only translate and uniform scale ever reach the canvas.
/// </summary>
internal static class TunnelProjection
{
    /// <summary>Perspective strength: depth 1 is 0.68x, depth 3 about 0.40x, depth 5 about 0.24x.</summary>
    public const float Perspective = 0.47f;

    /// <summary>Depth at which a word is lost in the mist.</summary>
    public const float FarDepth = 5f;

    /// <summary>Scale a departing word reaches as it passes the camera.</summary>
    public const float DepartScale = 2.4f;

    /// <summary>
    /// Projected scale. Past two slots the falloff steepens, so the farthest words read as distant specks; slightly
    /// negative depths (the creep in front of the focal plane) give a gentle push past 1x.
    /// </summary>
    public static float Scale(float depth)
    {
        var d = Math.Max(-0.5f, depth);
        var far = Math.Max(0f, d - 2f);
        return 1f / (1f + (Perspective * d) + (0.09f * far * far));
    }

    /// <summary>Opacity at a depth: 1 at focus, ~52% one slot back, ~22% three slots back, fading out by FarDepth.</summary>
    public static float Opacity(float depth)
    {
        if (depth <= 0f)
        {
            return 1f;
        }

        if (depth <= 1f)
        {
            return 1f - (0.48f * depth);
        }

        if (depth <= 3f)
        {
            return 0.52f - (0.15f * (depth - 1f));
        }

        return 0.22f * Smooth(FarDepth, 3f, depth);
    }

    /// <summary>0 near the camera, 1 deep in the mist: drives blur and atmospheric tint.</summary>
    public static float Fog(float depth) => Smooth(1.1f, 4.2f, depth);

    /// <summary>
    /// Focal-relative offset of an upcoming word, in viewport fractions. Words lean out to their side as they near
    /// and converge on the vanishing point far away, so each travels a gentle arc toward the viewer.
    /// </summary>
    public static (float X, float Y) Offset(float depth, float stagger)
    {
        var shrink = 1f - Scale(depth);
        var lean = Math.Min(1f, shrink / 0.32f) * (1f - (0.75f * Smooth(2.4f, FarDepth, depth)));
        return (stagger * 0.11f * lean, -0.36f * shrink);
    }

    /// <summary>
    /// Departing word at progress 0..1: the camera passes it, so it grows with true perspective (accelerating) and fades
    /// as it comes forward, while it slides down out of the focal zone quickly so the arriving word reads clean.
    /// </summary>
    public static (float Scale, float Drop, float Opacity) Depart(float progress)
    {
        var p = Math.Clamp(progress, 0f, 1f);
        var e = MathF.Pow(p, 1.35f);
        var scale = 1f / (1f - ((1f - (1f / DepartScale)) * e));
        var clear = 1f - ((1f - p) * (1f - p));
        return (scale, 0.3f * clear, MathF.Pow(1f - p, 2.2f));
    }

    /// <summary>Apparent speed of a departing word in viewport heights per second, for its motion blur.</summary>
    public static float DepartSpeed(float progress)
    {
        var p = Math.Clamp(progress, 0f, 1f);
        return ((0.6f * (1f - p)) + (0.35f * p)) / LyricFlowTunnel.DepartSeconds;
    }

    private static float Smooth(float from, float to, float x)
    {
        var t = Math.Clamp((x - from) / (to - from), 0f, 1f);
        return t * t * (3f - (2f * t));
    }
}
