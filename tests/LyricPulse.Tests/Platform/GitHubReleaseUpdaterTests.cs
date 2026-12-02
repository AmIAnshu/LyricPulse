using System.Security.Cryptography;
using System.Text.Json;
using LyricPulse.App.Platform;
using Xunit;

namespace LyricPulse.Tests.Platform;

public sealed class GitHubReleaseUpdaterTests
{
    private const string InstallerUrl = "https://github.com/AmIAnshu/LyricPulse/releases/download/v1.3.3/LyricPulse-v1.3.3-win-x64-setup.exe";
    private static readonly Version InstalledVersion = new(1, 3, 2);

    [Theory]
    [InlineData("v1.3.2", false, false)]
    [InlineData("v1.3.1", false, false)]
    [InlineData("v1.3.3-rc.1", false, false)]
    [InlineData("v1.3.3", true, false)]
    [InlineData("v1.3.3", false, true)]
    public void ReadUpdate_IgnoresNonNewerAndNonStableReleases(string tag, bool draft, bool prerelease)
    {
        using var document = BuildRelease(tag, draft, prerelease, InstallerUrl, new string('a', 64));
        Assert.Null(GitHubReleaseUpdater.ReadUpdate(document.RootElement, InstalledVersion));
    }

    [Fact]
    public void ReadUpdate_AcceptsExactSetupAssetWithDigest()
    {
        using var document = BuildRelease("v1.3.3", false, false, InstallerUrl, new string('a', 64));
        var update = Assert.IsType<AvailableUpdate>(GitHubReleaseUpdater.ReadUpdate(document.RootElement, InstalledVersion));
        Assert.Equal(new Version(1, 3, 3), update.Version);
        var installer = Assert.IsType<UpdateInstaller>(update.Installer);
        Assert.Equal(InstallerUrl, installer.DownloadUri.AbsoluteUri);
    }

    [Theory]
    [InlineData("https://example.com/setup.exe", true)]
    [InlineData(InstallerUrl, false)]
    public void ReadUpdate_OffersReleasePageWhenInstallerCannotBeVerified(string assetUrl, bool hasValidHash)
    {
        using var document = BuildRelease("v1.3.3", false, false, assetUrl, new string(hasValidHash ? 'a' : 'z', 64));
        var update = Assert.IsType<AvailableUpdate>(GitHubReleaseUpdater.ReadUpdate(document.RootElement, InstalledVersion));
        Assert.Null(update.Installer);
        Assert.Equal("https://github.com/AmIAnshu/LyricPulse/releases/tag/v1.3.3", update.ReleasePage.AbsoluteUri);
    }

    [Fact]
    public async Task CopyAndVerifyAsync_RejectsTamperedTruncatedAndOversizedDownloads()
    {
        var payload = new byte[] { 1, 2, 3 };
        var installer = new UpdateInstaller(new Uri(InstallerUrl), payload.Length, Convert.ToHexString(SHA256.HashData(payload)));
        using var verified = new MemoryStream();
        using var source = new MemoryStream(payload);
        await GitHubReleaseUpdater.CopyAndVerifyAsync(source, verified, installer, CancellationToken.None);
        Assert.Equal(payload, verified.ToArray());

        foreach (var bytes in new byte[][] { [1, 2, 4], [1, 2], [1, 2, 3, 4] })
        {
            using var invalid = new MemoryStream(bytes);
            using var destination = new MemoryStream();
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                GitHubReleaseUpdater.CopyAndVerifyAsync(invalid, destination, installer, CancellationToken.None));
        }
    }

    private static JsonDocument BuildRelease(string tag, bool draft, bool prerelease, string assetUrl, string hash) =>
        JsonDocument.Parse($$"""
            {"tag_name":"{{tag}}","draft":{{(draft ? "true" : "false")}},"prerelease":{{(prerelease ? "true" : "false")}},
             "assets":[{"name":"LyricPulse-v1.3.3-win-x64-setup.exe","browser_download_url":"{{assetUrl}}","size":3,"digest":"sha256:{{hash}}"}]}
            """);
}
