using LyricPulse.Core.Models;
using LyricPulse.Core.Runtime;
using LyricPulse.Rendering.Color;
using LyricPulse.Rendering.Host;
using LyricPulse.Rendering.Styles.LyricFlow;
using SkiaSharp;

namespace LyricPulse.Rendering.Styles;

/// <summary>
/// Lyric Flow: a cinematic depth tunnel lit by the playing cover.
/// <para>
/// Before the first lyric, and through pauses and long instrumental breaks, the cover sits as a card dead centre,
/// lit from behind by an album-tinted volumetric glow. When vocals start it swoops on a lightly under-damped
/// spring into a small thumbnail docked in the lower-right corner. Lyrics ride a depth conveyor toward the viewer:
/// upcoming words float small and dim behind the focal plane, the spoken word lands crisp at the focal sweet spot,
/// and the finished word rushes forward past the camera through the directional motion blur shader. Vocal bursts
/// and bass kicks fire radial warp streaks; an album-matched neon beam chases the perimeter.
/// </para>
/// <para>
/// Every transform reaching the canvas is affine (translate, uniform scale, and axis rotations for the rim strips);
/// paints, mask filters, paths and shaders are cached, and words are shaped once into text blobs. Reduced Motion
/// shows a still composition; the desktop overlay draws only the words, with a dark halo, inside a 5% inset.
/// </para>
/// <para>
/// <c>LyricFlowVisual</c> draws the matched semantic icon inline beside each word.
/// </para>
/// </summary>
public sealed partial class LyricFlowStyleRenderer :
    IKineticStyleRenderer, IStageCompositeStyle, IOwnsInstrumentalPresentation, IOwnsPerimeterGlow
{
    /// <summary>Centred cover card side as a fraction of the stage height.</summary>
    internal const float CoverCenterFraction = 0.34f;

    /// <summary>Docked thumbnail side in DIPs on the full stage.</summary>
    internal const float DockSizeDip = 50f;

    /// <summary>
    /// Dock spring: critically damped, a cinematic move that eases out of rest and settles in about 1.5 s with no
    /// overshoot, and can be retargeted mid-flight without a jolt.
    /// </summary>
    internal const float DockOmega = 3.2f;

    internal const float DockZeta = 1.0f;

    /// <summary>The cover starts leaving centre this long before the first word lands, so the swoop is under way.</summary>
    internal const float DockLeadSeconds = 1.35f;

    /// <summary>After the last vocal the cover waits this long before it considers gliding back to centre.</summary>
    internal const float UndockDelaySeconds = 1.2f;

    /// <summary>Only a break at least this long brings the cover back; shorter gaps keep it docked.</summary>
    internal const float LongBreakSeconds = 4f;

    /// <summary>Focal plane height as a fraction of the stage: centre-lower, like the reference.</summary>
    internal const float FocalYFraction = 0.58f;

    /// <summary>Shutter for the departing word's directional blur.</summary>
    internal const float DepartShutter = 0.55f;

    /// <summary>The overlay keeps everything inside this inset so the window corners stay transparent.</summary>
    internal const float OverlayInsetFraction = 0.05f;

    private readonly LyricFlowTunnel _tunnel = new();
    private readonly FlowWordCache _wordCache = new();
    private readonly FlowWordCache _labelCache = new();
    private readonly WarpStreakField _streaks = new();
    private readonly ReactiveVisualIconRenderer? _icons;

    private LyricsDocument? _document;
    private float _dock;
    private float _dockVelocity;
    private float _sinceVocal = float.PositiveInfinity;
    private float _beamPhase;
    private float _travel;
    private float _bass;
    private float _lastBeat;
    private int _lastActiveKey = -1;
    private bool _initialized;
    private int _burstCount;
    private bool _disposed;

    public LyricFlowStyleRenderer(bool withVisuals = false)
    {
        _icons = withVisuals ? new ReactiveVisualIconRenderer() : null;
    }

    public OverlayStyleId StyleId => _icons is null ? OverlayStyleId.LyricFlow : OverlayStyleId.LyricFlowVisual;

    /// <summary>0 = cover centred, 1 = docked (may overshoot slightly while the spring settles).</summary>
    internal float DockProgress => _dock;

    internal WarpStreakField Streaks => _streaks;

    internal LyricFlowTint Tint => _tint;

    internal int BurstCount => _burstCount;

    internal bool HasCoverTexture => _cover is not null;

    internal float BeamPhase => _beamPhase;

    public void ResetState()
    {
        _tunnel.Reset();
        _streaks.Clear();
        _dock = 0f;
        _dockVelocity = 0f;
        _sinceVocal = float.PositiveInfinity;
        _lastActiveKey = -1;
        _lastBeat = 0f;
        _initialized = false;
        _document = null;
    }

    /// <summary>Samples the tunnel at the packet's position (for tests and both render paths).</summary>
    internal TunnelFrame SampleTunnel(FrameRenderPacket packet) => _tunnel.Sample(packet);

    public bool Advance(in FrameRenderPacket packet, in LifecycleFrameState lifecycle)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var dt = float.IsFinite(packet.DeltaSeconds) ? Math.Clamp(packet.DeltaSeconds, 0f, 0.1f) : 0f;
        var reduced = packet.ReducedMotion;
        var playing = packet.SceneSnapshot.PlaybackState == MediaPlaybackState.Playing;

        TrackDocument(packet);
        EnsureCover(packet);
        var frame = _tunnel.Sample(packet);

        // Dock while vocals run, starting a beat early; drift back to centre only on a long break, a pause or a new track.
        var vocal = frame.Active is not null || frame.Departing is not null;
        _sinceVocal = vocal ? 0f : _sinceVocal + dt;
        var vocalSoon = frame.NextStartIn <= DockLeadSeconds;
        var shortGap = _sinceVocal < UndockDelaySeconds || frame.NextStartIn < LongBreakSeconds;
        var target = playing && (vocal || vocalSoon || (_dock > 0.5f && shortGap)) ? 1f : 0f;
        var dockMoving = StepDock(target, dt, reduced);

        var audio = packet.EffectiveAudioMetrics;
        var bass = Math.Clamp(audio.BassEnergy, 0f, 1.5f);
        _bass += (bass - _bass) * Math.Min(1f, dt * 6f);

        if (reduced)
        {
            _streaks.Clear();
        }
        else
        {
            FireBursts(frame, playing, audio.BeatPulse, bass);
            _streaks.Step(dt, playing, bass);

            // The tunnel rings ride the same camera as the words, with a slow idle drift while playing.
            _travel += dt * ((playing ? 0.07f : 0f) + Math.Clamp(frame.CursorSpeed, 0f, 6f));
            if (_travel > 4096f)
            {
                _travel -= 4096f;
            }
            var settings = packet.PlaybackSnapshot?.Settings ?? AppSettings.Default;
            if (settings.EdgeGlowAnimation != EdgeGlowAnimationMode.Still)
            {
                var surge = settings.EdgeGlowAnimation == EdgeGlowAnimationMode.MusicSync ? 0.16f * Math.Clamp(audio.BeatPulse, 0f, 1f) : 0f;
                _beamPhase = (_beamPhase + (dt * (0.055f + surge))) % 1f;
            }
        }

        _lastActiveKey = frame.Active?.Key ?? -1;
        _lastBeat = audio.BeatPulse;
        _initialized = true;

        if (reduced)
        {
            return dockMoving;
        }

        return playing || dockMoving || _streaks.LiveCount > 0 || frame.Departing is not null;
    }

    public void Render(in StyleRenderContext context, in LifecycleFrameState lifecycle)
    {
        // The non-composite path: the desktop overlay, or a stage drawn without a backdrop. Words only.
        ObjectDisposedException.ThrowIf(_disposed, this);
        var packet = context.Packet;
        if (packet.ViewportWidthDip <= 0f || packet.ViewportHeightDip <= 0f)
        {
            return;
        }

        TrackDocument(packet);
        EnsureCover(packet);
        var frame = _tunnel.Sample(packet);
        var overlay = packet.SurfaceMode == StageRenderSurfaceMode.DesktopOverlay;
        var canvas = context.Canvas;
        var save = canvas.Save();
        try
        {
            if (overlay)
            {
                var inset = Math.Min(packet.ViewportWidthDip, packet.ViewportHeightDip) * OverlayInsetFraction;
                canvas.ClipRect(new SKRect(inset, inset, packet.ViewportWidthDip - inset, packet.ViewportHeightDip - inset));
            }

            DrawTunnel(canvas, in context, frame, 1f, overlay);
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }

    void IStageCompositeStyle.RenderStageBackdrop(in StyleRenderContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var packet = context.Packet;
        if (packet.ViewportWidthDip <= 0f || packet.ViewportHeightDip <= 0f)
        {
            return;
        }

        EnsureCover(packet);
        DrawAtmosphere(context.Canvas, packet);
        DrawRings(context.Canvas, packet);
    }

    void IStageCompositeStyle.RenderStageForeground(in StyleRenderContext context, in LifecycleFrameState lifecycle)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var packet = context.Packet;
        if (packet.ViewportWidthDip <= 0f || packet.ViewportHeightDip <= 0f)
        {
            return;
        }

        TrackDocument(packet);
        EnsureCover(packet);
        var canvas = context.Canvas;
        DrawCover(canvas, in context);
        if (!packet.ReducedMotion)
        {
            DrawStreaks(canvas, packet);
        }

        var lyricsOpacity = Math.Max(lifecycle.ContentOpacity, lifecycle.ShowInstrumentalIndicator ? lifecycle.InstrumentalOpacity : 0f);
        if (lyricsOpacity > 0.004f)
        {
            DrawTunnel(canvas, in context, _tunnel.Sample(packet), lyricsOpacity, overlay: false);
        }

        DrawPerimeter(canvas, packet);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _wordCache.Dispose();
        _labelCache.Dispose();
        _icons?.Dispose();
        DisposeStage();
    }

    private void TrackDocument(FrameRenderPacket packet)
    {
        var document = packet.SceneSnapshot.Document ?? packet.PlaybackSnapshot?.Document;
        if (!ReferenceEquals(document, _document))
        {
            _document = document;
            _tunnel.Reset();
            _lastActiveKey = -1;
        }
    }

    private bool StepDock(float target, float dt, bool reduced)
    {
        if (reduced || !_initialized)
        {
            var moved = Math.Abs(_dock - target) > 0.0005f;
            _dock = target;
            _dockVelocity = 0f;
            return moved && !reduced;
        }

        const float Step = 1f / 120f;
        var remaining = dt;
        while (remaining > 1e-5f)
        {
            var h = Math.Min(Step, remaining);
            var accel = (DockOmega * DockOmega * (target - _dock)) - (2f * DockZeta * DockOmega * _dockVelocity);
            _dockVelocity += accel * h;
            _dock += _dockVelocity * h;
            remaining -= h;
        }

        if (!float.IsFinite(_dock) || !float.IsFinite(_dockVelocity))
        {
            _dock = target;
            _dockVelocity = 0f;
        }

        var resting = Math.Abs(_dock - target) < 0.0005f && Math.Abs(_dockVelocity) < 0.001f;
        if (resting)
        {
            _dock = target;
            _dockVelocity = 0f;
        }

        return !resting;
    }

    private void FireBursts(TunnelFrame frame, bool playing, float beat, float bass)
    {
        if (!playing)
        {
            return;
        }

        if (beat > 0.55f && _lastBeat <= 0.45f)
        {
            _streaks.Burst(8, 0.55f + (0.35f * Math.Min(1f, bass)));
            _burstCount++;
        }

        var key = frame.Active?.Key ?? -1;
        if (!_initialized || key < 0 || key == _lastActiveKey)
        {
            return;
        }

        if (_lastActiveKey < 0)
        {
            // Word one slams in from the quiet.
            _streaks.Burst(18, 1f);
            _burstCount++;
        }
        else if (frame.PreviousDwell < 0.32f)
        {
            // A rapid vocal burst.
            _streaks.Burst(12, 0.85f);
            _burstCount++;
        }
        else
        {
            _streaks.Burst(4, 0.4f);
        }
    }
}
