using LyricPulse.Rendering.Host;

namespace LyricPulse.Rendering.Styles;

/// <summary>
/// Styles that own the whole Stage Canvas / Gallery Card composition (their own backdrop instead of
/// <see cref="StageBackdropRenderer"/>, exempt from the pitch-black Neon Rush stage, and a foreground that
/// keeps rendering through lifecycle fades): Glass Stage (<see cref="VinylGrooveStyleRenderer"/>) and
/// Dome Grid (<see cref="DomeGridStyleRenderer"/>) and Code Glow (<see cref="CodeGlowStyleRenderer"/>,
/// including its <c>CodeGlowVisual</c> inlay-chip variant).
/// </summary>
internal interface IStageCompositeStyle
{
    void RenderStageBackdrop(in StyleRenderContext context);

    void RenderStageForeground(in StyleRenderContext context, in LifecycleFrameState lifecycle);
}
