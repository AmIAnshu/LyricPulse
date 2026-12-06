using System.Text;
using AwesomeAssertions;
using LyricPulse.Core.Lyrics;
using LyricPulse.Core.Models;
using Xunit;

namespace LyricPulse.Tests.Lyrics;

/// <summary>"Load local .lrc" from the No Synced Lyrics card: validate, copy into the sidecar folder, then resolve.</summary>
public sealed class LocalLyricsImporterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lp-lrc-import-" + Guid.NewGuid().ToString("N"));
    private readonly TrackIdentity _track = new TitleNormalizer().CreateIdentity("Song: Title?", "Artist", "Album", TimeSpan.FromMinutes(3));

    public LocalLyricsImporterTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src"));
    }

    private string SidecarDir => Path.Combine(_root, "custom-lyrics");

    [Fact]
    public async Task ValidSyncedFile_IsCopiedUnderTheTrackKey_AndThenResolvesAsSynced()
    {
        var source = WriteSource("mine.lrc", "[00:01.00]Hello there\n[00:03.50]General lyrics\n");

        var result = await LocalLyricsImporter.ImportAsync(source, _track, SidecarDir, new LyricsParser());

        result.Should().Be(LocalLyricsImportResult.Imported);
        var expected = Path.Combine(SidecarDir, LocalLrcSidecarProvider.SanitizeFileName(_track.CacheKey) + ".lrc");
        File.Exists(expected).Should().BeTrue();

        var provider = new LocalLrcSidecarProvider(SidecarDir, new LyricsParser());
        var fetched = await provider.FetchAsync(_track);
        fetched.Status.Should().Be(LyricsStatus.Synced);
        fetched.Document!.Lines.Should().HaveCount(2);
    }

    [Fact]
    public async Task WrongExtension_PlainText_TooLarge_AndNoTrack_AreRejected()
    {
        var parser = new LyricsParser();

        (await LocalLyricsImporter.ImportAsync(WriteSource("notes.txt", "[00:01.00]Hi\n"), _track, SidecarDir, parser))
            .Should().Be(LocalLyricsImportResult.InvalidFile);

        (await LocalLyricsImporter.ImportAsync(WriteSource("plain.lrc", "Just words\nwith no timestamps\n"), _track, SidecarDir, parser))
            .Should().Be(LocalLyricsImportResult.NoSyncedLines);

        var huge = new StringBuilder();
        while (huge.Length <= 1_100_000)
        {
            huge.Append("[00:01.00]filler line for size\n");
        }

        (await LocalLyricsImporter.ImportAsync(WriteSource("huge.lrc", huge.ToString()), _track, SidecarDir, parser))
            .Should().Be(LocalLyricsImportResult.TooLarge);

        (await LocalLyricsImporter.ImportAsync(WriteSource("ok.lrc", "[00:01.00]Hi\n"), null, SidecarDir, parser))
            .Should().Be(LocalLyricsImportResult.NoTrack);

        (await LocalLyricsImporter.ImportAsync(Path.Combine(_root, "src", "missing.lrc"), _track, SidecarDir, parser))
            .Should().Be(LocalLyricsImportResult.InvalidFile);

        Directory.Exists(SidecarDir).Should().BeFalse("nothing is written unless the file is valid");
    }

    private string WriteSource(string name, string content)
    {
        var path = Path.Combine(_root, "src", name);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
