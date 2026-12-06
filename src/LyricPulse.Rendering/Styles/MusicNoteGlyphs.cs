using SkiaSharp;

namespace LyricPulse.Rendering.Styles;

/// <summary>
/// Font-independent music note glyphs built once as unit-height paths (about 1 DIP tall, centred on the
/// origin) so the instrumental indicator never depends on a font carrying U+266A / U+266B. Callers place
/// them with affine transforms only (translate, rotate, uniform scale).
/// </summary>
internal static class MusicNoteGlyphs
{
    private const float HeadRotationDegrees = -22f;

    /// <summary>Beamed pair of eighth notes (♫).</summary>
    public static SKPath BeamedPair { get; } = BuildBeamedPair();

    /// <summary>Single flagged eighth note (♪).</summary>
    public static SKPath Eighth { get; } = BuildEighth();

    private static SKPath BuildBeamedPair()
    {
        var path = Head(-0.28f, 0.32f);
        path = Union(path, Head(0.26f, 0.22f));
        path = Union(path, Rect(-0.15f, -0.40f, -0.08f, 0.30f));
        path = Union(path, Rect(0.39f, -0.50f, 0.46f, 0.20f));

        using var beam = new SKPath();
        beam.MoveTo(-0.15f, -0.40f);
        beam.LineTo(0.46f, -0.52f);
        beam.LineTo(0.46f, -0.38f);
        beam.LineTo(-0.15f, -0.26f);
        beam.Close();
        return Union(path, beam);
    }

    private static SKPath BuildEighth()
    {
        var path = Head(-0.12f, 0.30f);
        path = Union(path, Rect(0.01f, -0.52f, 0.08f, 0.28f));

        using var flag = new SKPath();
        flag.MoveTo(0.01f, -0.52f);
        flag.CubicTo(0.06f, -0.30f, 0.36f, -0.26f, 0.30f, 0.04f);
        flag.CubicTo(0.26f, -0.14f, 0.14f, -0.22f, 0.04f, -0.26f);
        flag.Close();
        return Union(path, flag);
    }

    private static SKPath Head(float cx, float cy)
    {
        var head = new SKPath();
        head.AddOval(new SKRect(cx - 0.17f, cy - 0.12f, cx + 0.17f, cy + 0.12f));
        head.Transform(SKMatrix.CreateRotationDegrees(HeadRotationDegrees, cx, cy));
        return head;
    }

    private static SKPath Rect(float left, float top, float right, float bottom)
    {
        var rect = new SKPath();
        rect.AddRect(new SKRect(left, top, right, bottom));
        return rect;
    }

    private static SKPath Union(SKPath a, SKPath b)
    {
        var result = a.Op(b, SKPathOp.Union) ?? a;
        if (!ReferenceEquals(result, a))
        {
            a.Dispose();
        }

        if (!ReferenceEquals(result, b))
        {
            b.Dispose();
        }

        return result;
    }
}
