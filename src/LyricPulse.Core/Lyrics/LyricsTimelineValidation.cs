using LyricPulse.Core.Models;

namespace LyricPulse.Core.Lyrics;

internal static class LyricsTimelineValidation
{
    public const double MaxRecordingDurationDifferenceSeconds = 8.0;

    public static bool FitsTrack(LyricsDocument document)
    {
        if (document.TimingKind is TimingKind.None or TimingKind.PlainUnsynced || document.Lines.IsDefaultOrEmpty)
        {
            return false;
        }

        if (document.Track.Duration <= TimeSpan.Zero)
        {
            return true;
        }

        // Allow small metadata and LRC rounding differences. Only check vocal starts,
        // since estimated word endings and empty instrumental markers may extend further.
        var latestStart = document.Track.Duration + TimeSpan.FromSeconds(2.5);
        foreach (var line in document.Lines)
        {
            if (!line.IsInstrumentalBreak && !string.IsNullOrWhiteSpace(line.RawText) &&
                (line.StartTime > latestStart ||
                 (document.TimingKind == TimingKind.WordNative && !line.Words.IsDefaultOrEmpty &&
                  line.Words.Any(word => word.StartTime > latestStart))))
            {
                return false;
            }
        }

        return true;
    }
}
