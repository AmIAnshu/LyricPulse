namespace LyricPulse.Rendering;

/// <summary>
/// Viewport-safe clamps. <see cref="Math.Clamp(float, float, float)"/> throws when <c>min &gt; max</c>, which
/// happens whenever a layout floor (e.g. "at least 16 DIP") exceeds a viewport-derived ceiling on a tiny,
/// collapsed or very narrow overlay/Stage window. These overloads return the ceiling instead (the content shrinks
/// to fit) and are otherwise identical to <see cref="Math.Clamp(float, float, float)"/>.
/// </summary>
internal static class LayoutMath
{
    public static float Clamp(float value, float min, float max) =>
        max < min ? max : Math.Clamp(value, min, max);

    public static double Clamp(double value, double min, double max) =>
        max < min ? max : Math.Clamp(value, min, max);

    public static int Clamp(int value, int min, int max) =>
        max < min ? max : Math.Clamp(value, min, max);
}
