using System.Reflection;

namespace LyricPulse.Core.Runtime;

/// <summary>
/// Release channel identity. A Beta build (informational version containing a <c>beta</c> prerelease tag,
/// e.g. <c>1.4.0-beta.1</c>) runs fully isolated from the installed stable app: its own
/// <c>%LOCALAPPDATA%\LyricPulse-Beta\</c> data folder, its own <c>Local\LyricPulse.Beta.*</c>
/// single-instance mutex and activation events, and a <c>[BETA]</c> window title/badge.
/// </summary>
public sealed record AppChannel(
    bool IsBeta,
    string DataFolderName,
    string KernelObjectPrefix,
    string WindowTitle)
{
    public static AppChannel Stable { get; } = new(false, "LyricPulse", "LyricPulse", "LyricPulse");

    public static AppChannel Beta { get; } = new(true, "LyricPulse-Beta", "LyricPulse.Beta", "LyricPulse [BETA]");

    private static readonly Lazy<AppChannel> s_current = new(() =>
        FromInformationalVersion(
            Assembly.GetEntryAssembly()?
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                .InformationalVersion));

    /// <summary>Channel of the running process, resolved once from the entry assembly's informational version.</summary>
    public static AppChannel Current => s_current.Value;

    /// <summary>XAML-friendly flag for the <c>[BETA]</c> title-bar badge.</summary>
    public static bool IsBetaBuild => Current.IsBeta;

    public string SingleInstanceMutexName => $@"Local\{KernelObjectPrefix}.SingleInstance";

    public string ShowWindowEventName => $@"Local\{KernelObjectPrefix}.ShowWindow";

    public string StartDemoEventName => $@"Local\{KernelObjectPrefix}.StartDemo";

    /// <summary><c>%LOCALAPPDATA%\LyricPulse</c> (stable) or <c>%LOCALAPPDATA%\LyricPulse-Beta</c> (beta).</summary>
    public string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        DataFolderName);

    public string SettingsFilePath => Path.Combine(DataDirectory, "settings.json");

    public static AppChannel FromInformationalVersion(string? informationalVersion)
    {
        if (string.IsNullOrWhiteSpace(informationalVersion))
        {
            return Stable;
        }

        var version = informationalVersion.Trim();
        var metadataIndex = version.IndexOf('+', StringComparison.Ordinal);
        if (metadataIndex >= 0)
        {
            version = version[..metadataIndex];
        }

        var prereleaseIndex = version.IndexOf('-', StringComparison.Ordinal);
        if (prereleaseIndex < 0)
        {
            return Stable;
        }

        return version[(prereleaseIndex + 1)..].Contains("beta", StringComparison.OrdinalIgnoreCase)
            ? Beta
            : Stable;
    }
}
