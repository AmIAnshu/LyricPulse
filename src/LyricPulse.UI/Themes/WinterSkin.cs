using Avalonia.Controls;

namespace LyricPulse.UI.Themes;

/// <summary>
/// Festive winter skin for the Studio: frosted midnight-pine glass, candlelight gold for selection and focus, and
/// velvet crimson for the primary action. It works by shadowing semantic <c>Lp*</c> tokens with the
/// <c>LpWinter*</c> values from <c>LyricPulseTokens.axaml</c> in a resource dictionary deeper in the tree than the
/// window, so it also wins over the album-colour accents the Studio writes into the window resources at runtime.
/// Removing the overrides restores the normal Dark or Light theme and the album accents.
/// </summary>
public static class WinterSkin
{
    /// <summary>Semantic token to winter token. Every key exists in the Dark theme dictionary.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Mappings { get; } =
    [
        new("LpCanvasBrush", "LpWinterCanvasBrush"),
        new("LpSurfaceBrush", "LpWinterSurfaceBrush"),
        new("LpSurfaceElevatedBrush", "LpWinterSurfaceElevatedBrush"),
        new("LpSurfaceSubtleBrush", "LpWinterSurfaceSubtleBrush"),
        new("LpGlassPillBrush", "LpWinterGlassPillBrush"),
        new("LpGlassPillBorderBrush", "LpWinterFrostRimBrush"),
        new("LpGlassChromeBrush", "LpWinterGlassChromeBrush"),
        new("LpGlassChromeBorderBrush", "LpWinterGlassChromeBorderBrush"),
        new("LpGlassPopoverBrush", "LpWinterGlassPopoverBrush"),
        new("LpGlassDrawerBrush", "LpWinterGlassDrawerBrush"),
        new("LpGlassTileBrush", "LpWinterTileBrush"),
        new("LpGlassTileHoverBrush", "LpWinterTileHoverBrush"),
        new("LpGlassTileBorderBrush", "LpWinterTileBorderBrush"),
        new("LpGlassTileBorderHoverBrush", "LpWinterTileBorderHoverBrush"),
        new("LpGlassDividerBrush", "LpWinterDividerBrush"),
        new("LpTextPrimaryBrush", "LpWinterTextPrimaryBrush"),
        new("LpTextSecondaryBrush", "LpWinterTextSecondaryBrush"),
        new("LpTextTertiaryBrush", "LpWinterTextTertiaryBrush"),
        new("LpBorderDefaultBrush", "LpWinterBorderDefaultBrush"),
        new("LpBorderStrongBrush", "LpWinterBorderStrongBrush"),
        new("LpAccentPrimaryBrush", "LpWinterCrimsonBrush"),
        new("LpAccentPrimaryHoverBrush", "LpWinterCrimsonHoverBrush"),
        new("LpAccentPrimaryPressedBrush", "LpWinterCrimsonPressedBrush"),
        new("LpOnAccentPrimaryBrush", "LpWinterOnCrimsonBrush"),
        new("LpAccentTextBrush", "LpWinterGoldBrush"),
        new("LpAccentBorderBrush", "LpWinterGoldBrush"),
        new("LpAccentSoftBgBrush", "LpWinterGoldSoftBrush"),
        new("LpFocusRingBrush", "LpWinterGoldBrush"),
        new("LpDrawerScrimBrush", "LpWinterScrimBrush"),
        new("LpMediaOutlineBrush", "LpWinterFrostRimBrush")
    ];

    /// <summary>
    /// Fluent control keys (sliders, toggle switches, the keyboard focus adorner) that otherwise follow the Windows
    /// accent colour. Crimson fill would fall under 3:1 on pine, so on-state fills use gold with a dark knob.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> FluentMappings { get; } =
    [
        new("SliderTrackValueFill", "LpWinterGoldBrush"),
        new("SliderTrackValueFillPointerOver", "LpWinterGoldHoverBrush"),
        new("SliderTrackValueFillPressed", "LpWinterGoldBrush"),
        new("SliderThumbBackground", "LpWinterGoldBrush"),
        new("SliderThumbBackgroundPointerOver", "LpWinterGoldHoverBrush"),
        new("SliderThumbBackgroundPressed", "LpWinterGoldBrush"),
        new("ToggleSwitchFillOn", "LpWinterGoldBrush"),
        new("ToggleSwitchFillOnPointerOver", "LpWinterGoldHoverBrush"),
        new("ToggleSwitchFillOnPressed", "LpWinterGoldBrush"),
        new("ToggleSwitchStrokeOn", "LpWinterGoldBrush"),
        new("ToggleSwitchKnobFillOn", "LpWinterOnGoldBrush"),
        new("ToggleSwitchKnobFillOnPointerOver", "LpWinterOnGoldBrush"),
        new("ToggleSwitchKnobFillOnPressed", "LpWinterOnGoldBrush"),
        new("SystemControlFocusVisualPrimaryBrush", "LpWinterGoldBrush")
    ];

    /// <summary>Copies the winter values into <paramref name="target"/>, resolving them from <paramref name="source"/>.</summary>
    public static void Apply(IResourceDictionary target, IResourceHost source)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        foreach (var (semantic, winter) in Mappings.Concat(FluentMappings))
        {
            if (source.TryFindResource(winter, out var value) && value is not null)
            {
                target[semantic] = value;
            }
        }
    }

    /// <summary>Removes every override so the Dark or Light theme and the album accents show again.</summary>
    public static void Remove(IResourceDictionary target)
    {
        ArgumentNullException.ThrowIfNull(target);
        foreach (var (semantic, _) in Mappings.Concat(FluentMappings))
        {
            target.Remove(semantic);
        }
    }
}
