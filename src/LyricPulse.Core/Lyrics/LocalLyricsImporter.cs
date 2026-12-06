using System.Text;
using LyricPulse.Core.Abstractions;
using LyricPulse.Core.Models;
using LyricPulse.Core.Security;

namespace LyricPulse.Core.Lyrics;

public enum LocalLyricsImportResult
{
    Imported = 0,
    InvalidFile = 1,
    TooLarge = 2,
    NoSyncedLines = 3,
    NoTrack = 4,
    Failed = 5
}

/// <summary>
/// Copies a user-picked <c>.lrc</c> file into the local sidecar folder under the current track's cache key, so the
/// priority-0 <see cref="LocalLrcSidecarProvider"/> resolves it on the next fetch. Validates before writing anything:
/// <c>.lrc</c> extension, the sidecar size cap, no reparse points (via <see cref="SafeFileGuard"/>), and at least one
/// time-synced line.
/// </summary>
public static class LocalLyricsImporter
{
    public static async Task<LocalLyricsImportResult> ImportAsync(
        string sourcePath,
        TrackIdentity? track,
        string sidecarDirectory,
        ILyricsParser parser,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parser);
        ArgumentException.ThrowIfNullOrWhiteSpace(sidecarDirectory);

        if (track is not { IsValid: true })
        {
            return LocalLyricsImportResult.NoTrack;
        }

        if (string.IsNullOrWhiteSpace(sourcePath) ||
            !string.Equals(Path.GetExtension(sourcePath), ".lrc", StringComparison.OrdinalIgnoreCase))
        {
            return LocalLyricsImportResult.InvalidFile;
        }

        FileInfo info;
        try
        {
            info = new FileInfo(Path.GetFullPath(sourcePath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return LocalLyricsImportResult.InvalidFile;
        }

        if (!info.Exists)
        {
            return LocalLyricsImportResult.InvalidFile;
        }

        if (info.Length > SafeFileGuard.MaxSidecarLrcFileBytes)
        {
            return LocalLyricsImportResult.TooLarge;
        }

        if (!SafeFileGuard.TryOpenSafeReadStream(info.FullName, SafeFileGuard.MaxSidecarLrcFileBytes, out var stream))
        {
            return LocalLyricsImportResult.InvalidFile;
        }

        string content;
        await using (stream)
        using (var reader = new StreamReader(stream))
        {
            content = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }

        var document = parser.ParseLrc(track, content, LyricsSourceKind.LocalSidecar, "LocalSidecar", isFromCache: false);
        if (document.Lines.IsEmpty || document.TimingKind == TimingKind.PlainUnsynced)
        {
            return LocalLyricsImportResult.NoSyncedLines;
        }

        var stem = LocalLrcSidecarProvider.SanitizeFileName(track.CacheKey);
        if (stem.Length == 0)
        {
            stem = LocalLrcSidecarProvider.SanitizeFileName($"{track.RawArtist} - {track.RawTitle}");
        }

        if (stem.Length == 0)
        {
            return LocalLyricsImportResult.NoTrack;
        }

        string? temp = null;
        try
        {
            var root = Path.GetFullPath(sidecarDirectory);
            var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
            var destination = Path.GetFullPath(Path.Combine(root, stem + ".lrc"));
            if (!destination.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
            {
                return LocalLyricsImportResult.InvalidFile;
            }

            Directory.CreateDirectory(root);
            temp = destination + ".importing";
            await File.WriteAllTextAsync(temp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken)
                .ConfigureAwait(false);
            File.Move(temp, destination, overwrite: true);
            temp = null;
            return LocalLyricsImportResult.Imported;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return LocalLyricsImportResult.Failed;
        }
        finally
        {
            // A failed or cancelled write must not leave a half-written file in the sidecar folder.
            if (temp is not null)
            {
                TryDelete(temp);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort; the next import overwrites it.
        }
    }
}
