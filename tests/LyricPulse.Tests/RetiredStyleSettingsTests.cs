using System.Text.Json;
using AwesomeAssertions;
using LyricPulse.Core.Models;
using LyricPulse.Core.Serialization;
using LyricPulse.Core.Settings;
using Xunit;

namespace LyricPulse.Tests;

/// <summary>
/// Settings files saved before Codestyle, Codestyle Visual and Code Glow Visual were retired must still load,
/// keep every other setting, and land on Code Glow instead of resetting to defaults.
/// </summary>
public sealed class RetiredStyleSettingsTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "lp-retired-" + Guid.NewGuid().ToString("N"));

    public RetiredStyleSettingsTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Theory]
    [InlineData("Codestyle")]
    [InlineData("CodestyleVisual")]
    [InlineData("CodeGlowVisual")]
    public async Task LegacySettingsFile_WithRetiredStyle_LoadsOnCodeGlowAndKeepsOtherSettings(string retired)
    {
        var path = Path.Combine(_tempDir, "settings.json");
        var json = $$"""
            {
              "activeStyle": "{{retired}}",
              "pinnedStyles": ["FisheyeVisual", "{{retired}}", "CodeGlow", "Constellation", "PrismPool"],
              "fontFamily": "Mulish",
              "reducedMotion": true
            }
            """;
        await File.WriteAllTextAsync(path, json);

        using var store = new JsonSettingsStore(path);
        var loaded = await store.LoadAsync();

        loaded.ActiveStyle.Should().Be(OverlayStyleId.CodeGlow);
        loaded.PinnedStyles.Should().Equal(OverlayStyleId.FisheyeVisual, OverlayStyleId.CodeGlow, OverlayStyleId.Constellation);
        loaded.FontFamily.Should().Be("Mulish");
        loaded.ReducedMotion.Should().BeTrue();
    }

    [Theory]
    [InlineData("\"LyricFlowVisual\"")]
    [InlineData("14")]
    public void RetiredLyricFlowVisual_ByNameOrNumber_LoadsAsLyricFlow(string saved)
    {
        var settings = JsonSerializer.Deserialize($$"""{"activeStyle":{{saved}}}""", LyricPulseJsonContext.Secure.AppSettings);

        settings!.ValidateAndNormalize().ActiveStyle.Should().Be(OverlayStyleId.LyricFlow);
    }

    [Fact]
    public void UnknownStyleName_ReadsAsUndefined_AndActiveStyleFallsBackToFisheye()
    {
        var settings = JsonSerializer.Deserialize("""{"activeStyle":"NoSuchStyle"}""", LyricPulseJsonContext.Secure.AppSettings);

        settings.Should().NotBeNull();
        Enum.IsDefined(settings!.ActiveStyle).Should().BeFalse();
        settings.ValidateAndNormalize().ActiveStyle.Should().Be(OverlayStyleId.Fisheye);
    }

    [Fact]
    public void CurrentStyles_RoundTripByName()
    {
        foreach (var style in Enum.GetValues<OverlayStyleId>())
        {
            var json = JsonSerializer.Serialize(AppSettings.Default with { ActiveStyle = style }, LyricPulseJsonContext.Default.AppSettings);
            json.Should().Contain($"\"activeStyle\":\"{style}\"");
            JsonSerializer.Deserialize(json, LyricPulseJsonContext.Default.AppSettings)!.ActiveStyle.Should().Be(style);
        }
    }
}
