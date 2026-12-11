using LyricPulse.Core.Models;
using LyricPulse.Rendering.Fonts;
using SkiaSharp;

namespace LyricPulse.Rendering.Styles.LyricFlow;

/// <summary>A word shaped once at <see cref="FlowWordCache.ReferenceSize"/> and drawn at any depth by scaling.</summary>
internal sealed class FlowWord : IDisposable
{
    public FlowWord(SKTextBlob? blob, float width, float ascent, float descent, int key, string text)
    {
        Blob = blob;
        Width = width;
        Ascent = ascent;
        Descent = descent;
        Key = key;
        Text = text;
    }

    public SKTextBlob? Blob { get; }

    public float Width { get; }

    /// <summary>Negative, as Skia reports it.</summary>
    public float Ascent { get; }

    public float Descent { get; }

    public int Key { get; }

    public string Text { get; }

    public long LastUsed { get; set; }

    public void Dispose() => Blob?.Dispose();
}

/// <summary>
/// Shapes each lyric word once per font into a text blob, so the tunnel draws every depth slot with nothing but
/// an affine transform. Holds a handful of words; the least recently used one makes room for the next.
/// </summary>
internal sealed class FlowWordCache : IDisposable
{
    public const float ReferenceSize = 96f;
    private const int Capacity = 12;

    private readonly FlowWord?[] _entries = new FlowWord?[Capacity];
    private LyricFontId _font = (LyricFontId)(-1);
    private long _clock;

    public FlowWord Get(FontAssetRegistry fonts, LyricFontId fontId, int key, string text)
    {
        if (fontId != _font)
        {
            Clear();
            _font = fontId;
        }

        _clock++;
        var slot = 0;
        var oldest = long.MaxValue;
        for (var i = 0; i < Capacity; i++)
        {
            var entry = _entries[i];
            if (entry is null)
            {
                if (oldest != long.MinValue)
                {
                    slot = i;
                    oldest = long.MinValue;
                }

                continue;
            }

            if (entry.Key == key && string.Equals(entry.Text, text, StringComparison.Ordinal))
            {
                entry.LastUsed = _clock;
                return entry;
            }

            if (entry.LastUsed < oldest)
            {
                slot = i;
                oldest = entry.LastUsed;
            }
        }

        _entries[slot]?.Dispose();
        var created = Shape(fonts, fontId, key, text);
        created.LastUsed = _clock;
        _entries[slot] = created;
        return created;
    }

    public void Clear()
    {
        for (var i = 0; i < Capacity; i++)
        {
            _entries[i]?.Dispose();
            _entries[i] = null;
        }
    }

    public void Dispose() => Clear();

    private static FlowWord Shape(FontAssetRegistry fonts, LyricFontId fontId, int key, string text)
    {
        var font = fonts.GetOrCreateFont(fontId, ReferenceSize, enforceMinOverlayFloor: false);
        FontAssetRegistry.InspectScriptRequirements(font, text, out var missing, out _);
        if (missing != 0)
        {
            font = fonts.GetOrCreateFallbackFont(fonts.MatchFallbackForCodepoint(missing), ReferenceSize);
        }

        var metrics = font.Metrics;
        var shaped = fonts.ShapeSynchronized(font.Typeface, text, font);
        var glyphs = shaped.Codepoints;
        var points = shaped.Points;
        if (glyphs is null || points is null || glyphs.Length == 0)
        {
            return new FlowWord(null, font.MeasureText(text), metrics.Ascent, metrics.Descent, key, text);
        }

        var width = float.IsFinite(shaped.Width) && shaped.Width > 0f ? shaped.Width : font.MeasureText(text);
        using var builder = new SKTextBlobBuilder();
        var run = builder.AllocatePositionedRun(font, glyphs.Length);
        var runGlyphs = run.Glyphs;
        var runPositions = run.Positions;
        for (var i = 0; i < glyphs.Length; i++)
        {
            runGlyphs[i] = (ushort)glyphs[i];
            runPositions[i] = points[i];
        }

        return new FlowWord(builder.Build(), width, metrics.Ascent, metrics.Descent, key, text);
    }
}
