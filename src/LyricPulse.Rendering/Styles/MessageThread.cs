using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using LyricPulse.Core.Models;

namespace LyricPulse.Rendering.Styles;

internal static partial class MessageThread
{
    internal readonly record struct Message(string? Text, bool Outgoing, bool SpeakerChanged, bool StartsReply);

    private static readonly ConditionalWeakTable<LyricsDocument, Message[]> Threads = new();

    internal static ReadOnlySpan<Message> ForDocument(LyricsDocument document) => Threads.GetValue(document, Build);

    private static Message[] Build(LyricsDocument document)
    {
        var messages = new Message[document.Lines.Length];
        var speakers = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var outgoing = true;
        var hasSpeakerCue = false;
        var nextNamedSpeakerOutgoing = true;
        var turnLength = 0;
        var previousStart = TimeSpan.Zero;
        string? previousText = null;
        var previousOutgoing = true;

        for (var i = 0; i < messages.Length; i++)
        {
            var line = document.Lines[i];
            var text = line.RawText.Trim();
            if (line.IsInstrumentalBreak || text.Length == 0 || InstrumentalCue().IsMatch(text))
            {
                previousText = null;
                continue;
            }

            var cue = SpeakerCue().Match(text);
            if (cue.Success)
            {
                var speaker = (cue.Groups["speaker"].Success ? cue.Groups["speaker"] : cue.Groups["role"]).Value.Trim();
                if (speaker.Equals("Sender", StringComparison.OrdinalIgnoreCase))
                {
                    outgoing = true;
                }
                else if (speaker.Equals("Receiver", StringComparison.OrdinalIgnoreCase))
                {
                    outgoing = false;
                }
                else if (!speakers.TryGetValue(speaker, out outgoing))
                {
                    outgoing = nextNamedSpeakerOutgoing;
                    speakers.Add(speaker, outgoing);
                    nextNamedSpeakerOutgoing = !nextNamedSpeakerOutgoing;
                }

                text = text[cue.Length..].TrimStart();
                hasSpeakerCue = true;
            }

            text = SectionCue().Replace(text, string.Empty).TrimStart();
            if (text.Length == 0)
            {
                continue;
            }

            var startsReply = !hasSpeakerCue && previousText is not null &&
                ((EndsInQuestion(previousText) && !EndsInQuestion(text)) || ReplyOpening().IsMatch(text));
            // Keep explicitly assigned verses together. Infer turns for unmarked lyrics.
            if (!hasSpeakerCue && turnLength > 0 &&
                (turnLength >= 3 || previousText is null || EndsInQuestion(previousText) || startsReply ||
                 (!ContinuesTurn(previousText, text, line.StartTime - previousStart) &&
                  (turnLength >= 2 || EndsInQuestion(text) || line.StartTime - previousStart > TimeSpan.FromSeconds(4)))))
            {
                outgoing = !outgoing;
                turnLength = 0;
            }

            var speakerChanged = hasSpeakerCue && previousText is not null && outgoing != previousOutgoing;
            messages[i] = new Message(text, outgoing, speakerChanged, startsReply);
            previousOutgoing = outgoing;
            previousText = text;
            previousStart = line.StartTime;
            turnLength++;
        }

        return messages;
    }

    private static bool EndsInQuestion(string text) =>
        text.AsSpan().TrimEnd("\"'”’") is [.., '?' or '？' or '؟'];

    private static bool ContinuesTurn(string previous, string text, TimeSpan interval) =>
        previous[^1] is ',' or '،' or '，' or '…' or '—' || previous.EndsWith("...", StringComparison.Ordinal) ||
        Continuation().IsMatch(text) ||
        (interval > TimeSpan.Zero && interval <= TimeSpan.FromSeconds(1.5));

    [GeneratedRegex(@"^(?:\[(?<role>sender|receiver)\]|(?<role>sender|receiver):|\[(?:speaker|verse(?: \d+)?|chorus|bridge):\s*(?<speaker>[^\]\s][^\]]*)\])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpeakerCue();

    [GeneratedRegex(@"^\[(?:intro|verse|pre-chorus|chorus|post-chorus|bridge|refrain|hook|outro)(?: \d+)?\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SectionCue();

    [GeneratedRegex(@"^\[(?:instrumental|solo|break)\]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstrumentalCue();

    [GeneratedRegex(@"^(?:and|but|or|then)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Continuation();

    [GeneratedRegex(@"^(?:yes|yeah|nope|sorry|of course|me too|so do i|i did too)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReplyOpening();
}
