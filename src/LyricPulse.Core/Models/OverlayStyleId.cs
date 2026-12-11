using System.Text.Json.Serialization;
using LyricPulse.Core.Serialization;

namespace LyricPulse.Core.Models;

/// <summary>
/// Canonical identifiers for the 14 kinetic desktop lyric overlay styles.
/// </summary>
[JsonConverter(typeof(OverlayStyleIdJsonConverter))]
public enum OverlayStyleId
{
    Fisheye = 0,
    FisheyeVisual = 1,
    VisualStack = 4,
    Constellation = 5,
    SpidersWeb = 6,
    NodeLine = 7,
    KineticWall = 8,
    Messages = 9,
    VinylGroove = 10,
    DomeGrid = 11,
    DomeGridVisual = 12,
    LyricFlow = 13,
    LyricFlowVisual = 14,
    CodeGlow = 15
}
