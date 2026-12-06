using System.Globalization;
using System.Xml.Linq;
using AwesomeAssertions;
using LyricPulse.UI.Themes;
using Xunit;

namespace LyricPulse.Tests.UI;

/// <summary>
/// WCAG AA checks for the Studio chrome tokens in <c>LyricPulseTokens.axaml</c> across the Dark, Light and
/// Christmas (winter) skins: text at least 4.5:1, focus rings and strong borders at least 3:1, including
/// text on the translucent glass chrome composited over the stage.
/// </summary>
public sealed class StudioSkinContrastTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly string[] TextKeys =
        ["LpTextPrimaryBrush", "LpTextSecondaryBrush", "LpTextTertiaryBrush", "LpAccentTextBrush"];

    private static readonly string[] SurfaceKeys = ["LpSurfaceBrush", "LpSurfaceElevatedBrush"];

    private static readonly string[] NonTextUiKeys = ["LpFocusRingBrush", "LpBorderStrongBrush"];

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    [InlineData("Winter")]
    public void SkinTokens_MeetWcagAa(string skin)
    {
        var tokens = LoadSkin(skin);

        foreach (var surface in SurfaceKeys)
        {
            foreach (var text in TextKeys)
            {
                Ratio(tokens[text], tokens[surface]).Should().BeGreaterThanOrEqualTo(4.5, $"{skin}: {text} on {surface}");
            }

            foreach (var ui in NonTextUiKeys)
            {
                Ratio(tokens[ui], tokens[surface]).Should().BeGreaterThanOrEqualTo(3.0, $"{skin}: {ui} on {surface}");
            }
        }

        Ratio(tokens["LpOnAccentPrimaryBrush"], tokens["LpAccentPrimaryBrush"])
            .Should().BeGreaterThanOrEqualTo(4.5, $"{skin}: label on the primary button");

        // Floating chrome is translucent glass over the always-dark lyric stage.
        var glass = Composite(tokens["LpGlassPillBrush"], tokens["LpStageBackgroundBrush"]);
        Ratio(tokens["LpTextPrimaryBrush"], glass).Should().BeGreaterThanOrEqualTo(4.5, $"{skin}: primary text on glass");
        Ratio(tokens["LpTextSecondaryBrush"], glass).Should().BeGreaterThanOrEqualTo(4.5, $"{skin}: secondary text on glass");
        Ratio(tokens["LpFocusRingBrush"], glass).Should().BeGreaterThanOrEqualTo(3.0, $"{skin}: focus ring on glass");
    }

    [Fact]
    public void WinterSkin_OverridesOnlyRealTokens_WithTheSeasonalPalette()
    {
        var (dark, _, root) = LoadDictionaries();
        WinterSkin.Mappings.Should().NotBeEmpty();
        foreach (var (semantic, winter) in WinterSkin.Mappings)
        {
            dark.Keys.Should().Contain(semantic, "each winter override replaces an existing themed token");
            root.Keys.Should().Contain(winter, "each winter value is a token in LyricPulseTokens.axaml");
        }

        // The skin must cover every chrome surface and text role, or navy leaks through under the pine glass.
        WinterSkin.Mappings.Select(m => m.Key).Should().Contain(
        [
            "LpSurfaceBrush", "LpSurfaceElevatedBrush", "LpGlassPillBrush", "LpGlassPillBorderBrush",
            "LpGlassChromeBrush", "LpGlassDrawerBrush", "LpGlassPopoverBrush", "LpTextPrimaryBrush",
            "LpTextSecondaryBrush", "LpAccentPrimaryBrush", "LpAccentTextBrush", "LpFocusRingBrush"
        ]);

        var winterHexes = root.Values.Select(v => v.ToUpperInvariant()).ToHashSet();
        winterHexes.Should().Contain(["#0C1A16", "#132620", "#F4C86A", "#A61C33", "#38E0F4FF"]);
    }

    private static Dictionary<string, (double R, double G, double B, double A)> LoadSkin(string skin)
    {
        var (dark, light, root) = LoadDictionaries();
        var source = skin == "Light" ? light : dark;
        var merged = new Dictionary<string, string>(source, StringComparer.Ordinal);
        if (skin == "Winter")
        {
            foreach (var (semantic, winter) in WinterSkin.Mappings)
            {
                if (root.TryGetValue(winter, out var hex))
                {
                    merged[semantic] = hex;
                }
            }

            merged["LpStageBackgroundBrush"] = "#000000";
        }

        return merged.ToDictionary(kv => kv.Key, kv => ParseHex(kv.Value), StringComparer.Ordinal);
    }

    private static (Dictionary<string, string> Dark, Dictionary<string, string> Light, Dictionary<string, string> Root) LoadDictionaries()
    {
        var path = Path.Combine(FindRepoRoot(), "src", "LyricPulse.UI", "Themes", "LyricPulseTokens.axaml");
        var doc = XDocument.Load(path);
        var rootElement = doc.Root!;
        Dictionary<string, string> dark = new(StringComparer.Ordinal);
        Dictionary<string, string> light = new(StringComparer.Ordinal);
        Dictionary<string, string> root = new(StringComparer.Ordinal);

        foreach (var themed in rootElement.Descendants().Where(e => e.Name.LocalName == "ResourceDictionary" && e.Attribute(XamlNs + "Key") is not null))
        {
            var target = themed.Attribute(XamlNs + "Key")!.Value == "Light" ? light : dark;
            foreach (var brush in themed.Elements().Where(e => e.Name.LocalName == "SolidColorBrush"))
            {
                target[brush.Attribute(XamlNs + "Key")!.Value] = brush.Attribute("Color")!.Value;
            }

            // Gradient brushes count as keys for the mapping check.
            foreach (var other in themed.Elements().Where(e => e.Name.LocalName != "SolidColorBrush" && e.Attribute(XamlNs + "Key") is not null))
            {
                target.TryAdd(other.Attribute(XamlNs + "Key")!.Value, FirstStopColor(other));
            }
        }

        foreach (var element in rootElement.Elements().Where(e => e.Attribute(XamlNs + "Key") is not null))
        {
            var key = element.Attribute(XamlNs + "Key")!.Value;
            if (element.Name.LocalName == "SolidColorBrush")
            {
                root[key] = element.Attribute("Color")!.Value;
            }
            else if (element.Name.LocalName.EndsWith("GradientBrush", StringComparison.Ordinal))
            {
                root[key] = FirstStopColor(element);
            }
        }

        return (dark, light, root);
    }

    private static string FirstStopColor(XElement brush) =>
        brush.Descendants().FirstOrDefault(e => e.Name.LocalName == "GradientStop")?.Attribute("Color")?.Value ?? "#00000000";

    private static (double R, double G, double B, double A) ParseHex(string hex)
    {
        var h = hex.TrimStart('#');
        byte a = 0xFF;
        if (h.Length == 8)
        {
            a = byte.Parse(h[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            h = h[2..];
        }

        var r = byte.Parse(h[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var g = byte.Parse(h[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var b = byte.Parse(h[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return (r / 255.0, g / 255.0, b / 255.0, a / 255.0);
    }

    private static (double R, double G, double B, double A) Composite(
        (double R, double G, double B, double A) top,
        (double R, double G, double B, double A) bottom) =>
        ((top.R * top.A) + (bottom.R * (1 - top.A)),
         (top.G * top.A) + (bottom.G * (1 - top.A)),
         (top.B * top.A) + (bottom.B * (1 - top.A)),
         1.0);

    private static double Ratio((double R, double G, double B, double A) a, (double R, double G, double B, double A) b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance((double R, double G, double B, double A) c) =>
        (0.2126 * Linear(c.R)) + (0.7152 * Linear(c.G)) + (0.0722 * Linear(c.B));

    private static double Linear(double channel) =>
        channel <= 0.03928 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "LyricPulse.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate LyricPulse.sln above test output directory.");
    }
}
