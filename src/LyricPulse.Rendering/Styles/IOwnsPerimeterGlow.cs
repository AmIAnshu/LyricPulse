namespace LyricPulse.Rendering.Styles;

/// <summary>
/// Marks a composite stage style that lights its own viewport perimeter. On its stage the router skips the global
/// <see cref="EdgeGlowRenderer"/> so two rims never collide; the style still honours the user's edge glow settings,
/// including <c>EdgeGlowMode.Off</c>.
/// </summary>
internal interface IOwnsPerimeterGlow;
