using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace LyricPulse.App.Platform;

internal sealed record UpdateInstaller(Uri DownloadUri, long Size, string Sha256);
internal sealed record AvailableUpdate(Version Version, Uri ReleasePage, UpdateInstaller? Installer);

internal static class GitHubReleaseUpdater
{
    private const string RepoUrl = "https://github.com/AmIAnshu/LyricPulse";
    private const string InstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\LyricPulse.Desktop_is1";
    private const long MaxInstallerBytes = 512 * 1024 * 1024;
    private static readonly Uri LatestReleaseApi = new("https://api.github.com/repos/AmIAnshu/LyricPulse/releases/latest");
    internal static Version CurrentVersion { get; } = new(
        typeof(GitHubReleaseUpdater).Assembly.GetName().Version!.ToString(3));
    private static readonly HttpClient MetadataClient = CreateMetadataClient();
    private static readonly HttpClient DownloadClient = new();

    private static HttpClient CreateMetadataClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LyricPulse", CurrentVersion.ToString()));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    internal static async Task<AvailableUpdate?> CheckAsync(CancellationToken cancellationToken)
    {
        using var response = await MetadataClient.GetAsync(LatestReleaseApi, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
        return ReadUpdate(document.RootElement, CurrentVersion);
    }

    internal static AvailableUpdate? ReadUpdate(JsonElement release, Version currentVersion)
    {
        var tag = ReadString(release, "tag_name");
        if (tag is null || !tag.StartsWith('v') || !Version.TryParse(tag.AsSpan(1), out var version) ||
            version.Build < 0 || version.Revision >= 0 || !string.Equals(tag, $"v{version}", StringComparison.Ordinal) ||
            version <= currentVersion || !IsFalse(release, "draft") || !IsFalse(release, "prerelease"))
        {
            return null;
        }

        var releasePage = new Uri($"{RepoUrl}/releases/tag/{tag}");
        var installerName = $"LyricPulse-{tag}-win-x64-setup.exe";
        var downloadUrl = $"{RepoUrl}/releases/download/{tag}/{installerName}";
        if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                if (!string.Equals(ReadString(asset, "name"), installerName, StringComparison.Ordinal) ||
                    !string.Equals(ReadString(asset, "browser_download_url"), downloadUrl, StringComparison.Ordinal) ||
                    !asset.TryGetProperty("size", out var length) || length.ValueKind != JsonValueKind.Number ||
                    !length.TryGetInt64(out var size) || size is <= 0 or > MaxInstallerBytes)
                {
                    continue;
                }

                var digest = ReadString(asset, "digest");
                if (digest is { Length: 71 } && digest.StartsWith("sha256:", StringComparison.Ordinal) &&
                    TryReadSha256(digest.AsSpan(7)))
                {
                    return new AvailableUpdate(version, releasePage, new UpdateInstaller(new Uri(downloadUrl), size, digest[7..]));
                }
            }
        }

        return new AvailableUpdate(version, releasePage, null);
    }

    private static string? ReadString(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool IsFalse(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.False;

    private static bool TryReadSha256(ReadOnlySpan<char> value)
    {
        Span<byte> hash = stackalloc byte[32];
        return Convert.FromHexString(value, hash, out _, out _) == System.Buffers.OperationStatus.Done;
    }

    internal static bool IsInstalledCopy()
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using var setup = root.OpenSubKey(InstallKey);
        var installPath = setup?.GetValue("InstallLocation") as string ?? setup?.GetValue("Inno Setup: App Path") as string;
        return !string.IsNullOrEmpty(installPath) &&
               string.Equals(Path.TrimEndingDirectorySeparator(installPath),
                   Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task<string> DownloadAsync(UpdateInstaller installer, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        using var response = await DownloadClient.GetAsync(installer.DownloadUri, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length != installer.Size)
        {
            throw new InvalidDataException("The installer size did not match the GitHub release.");
        }

        var directory = Directory.CreateTempSubdirectory("LyricPulse-update-");
        var path = Path.Combine(directory.FullName, Path.GetFileName(installer.DownloadUri.AbsolutePath));
        try
        {
            await using var source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            await using (var destination = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                await CopyAndVerifyAsync(source, destination, installer, timeout.Token).ConfigureAwait(false);
            }
            await File.WriteAllTextAsync(path + ":Zone.Identifier",
                $"[ZoneTransfer]\r\nZoneId=3\r\nHostUrl={installer.DownloadUri.AbsoluteUri}\r\n", timeout.Token).ConfigureAwait(false);
            return path;
        }
        catch
        {
            File.Delete(path);
            directory.Delete();
            throw;
        }
    }

    internal static async Task CopyAndVerifyAsync(Stream source, Stream destination, UpdateInstaller installer, CancellationToken cancellationToken)
    {
        var buffer = new byte[65536];
        long total = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
        {
            total += read;
            if (total > installer.Size)
            {
                throw new InvalidDataException("The installer download exceeded its expected size.");
            }

            hash.AppendData(buffer.AsSpan(0, read));
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        if (total != installer.Size || !hash.GetHashAndReset().AsSpan().SequenceEqual(Convert.FromHexString(installer.Sha256)))
        {
            throw new InvalidDataException("The installer download did not match the GitHub release. Setup was not started.");
        }
    }
}
