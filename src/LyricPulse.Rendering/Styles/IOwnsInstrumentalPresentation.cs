namespace LyricPulse.Rendering.Styles;

/// <summary>
/// Styles that draw their own intro / instrumental-gap scene (Code Glow's boot and gap terminals). The router
/// skips the shared music-note instrumental indicator for them and keeps rendering them while that indicator would
/// be showing, so the two never overlap and a long intro is never a blank overlay.
/// </summary>
internal interface IOwnsInstrumentalPresentation;
