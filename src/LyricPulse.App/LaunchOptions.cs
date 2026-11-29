namespace LyricPulse.App;

/// <summary>
/// Immutable CLI launch options parsed from <c>Program.Main(string[] args)</c>.
/// </summary>
public sealed record LaunchOptions(
    bool StartInDemoMode,
    bool RunSmokeTest,
    bool PreferDirectComposition = false,
    bool PreferWgl = false,
    bool ForceSoftwareRendering = false)
{
    public static LaunchOptions Parse(string[]? args)
    {
        if (args is null || args.Length == 0)
        {
            return new LaunchOptions(StartInDemoMode: false, RunSmokeTest: false);
        }

        var demo = false;
        var smoke = false;
        var directComp = false;
        var wgl = false;
        var software = false;

        foreach (var arg in args)
        {
            if (string.Equals(arg, "--demo", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "-d", StringComparison.OrdinalIgnoreCase))
            {
                demo = true;
            }
            else if (string.Equals(arg, "--smoke-test", StringComparison.OrdinalIgnoreCase))
            {
                smoke = true;
            }
            else if (string.Equals(arg, "--direct-comp", StringComparison.OrdinalIgnoreCase))
            {
                directComp = true;
            }
            else if (string.Equals(arg, "--wgl", StringComparison.OrdinalIgnoreCase))
            {
                wgl = true;
            }
            else if (string.Equals(arg, "--software", StringComparison.OrdinalIgnoreCase))
            {
                software = true;
            }
        }

        return new LaunchOptions(
            StartInDemoMode: demo,
            RunSmokeTest: smoke,
            PreferDirectComposition: directComp,
            PreferWgl: wgl,
            ForceSoftwareRendering: software);
    }
}
