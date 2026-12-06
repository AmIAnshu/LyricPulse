using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;

namespace LyricPulse.UI.Controls;

/// <summary>
/// Base for the seasonal decoration layers: a non-interactive control that redraws on the compositor's
/// animation frame while visible and attached, and freezes on a single static frame when
/// <see cref="IsAnimated"/> is false (Reduced Motion). The loop stops itself when hidden or detached.
/// </summary>
public abstract class HolidayAnimatedLayer : Control
{
    public static readonly StyledProperty<bool> IsAnimatedProperty =
        AvaloniaProperty.Register<HolidayAnimatedLayer, bool>(nameof(IsAnimated), true);

    /// <summary>Time used for the static Reduced Motion frame, chosen so every element sits mid-cycle.</summary>
    protected const double StaticFrameSeconds = 7.3;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private bool _loopRunning;
    private bool _attached;

    protected HolidayAnimatedLayer()
    {
        IsHitTestVisible = false;
        Focusable = false;
    }

    public bool IsAnimated
    {
        get => GetValue(IsAnimatedProperty);
        set => SetValue(IsAnimatedProperty, value);
    }

    /// <summary>Seconds since the layer was created, or the fixed static frame time when not animated.</summary>
    protected double CurrentSeconds => IsAnimated ? _clock.Elapsed.TotalSeconds : StaticFrameSeconds;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        EnsureLoop();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsAnimatedProperty || change.Property == IsVisibleProperty || change.Property == BoundsProperty)
        {
            InvalidateVisual();
            EnsureLoop();
        }
    }

    private bool ShouldAnimate => _attached && IsAnimated && IsEffectivelyVisible && Bounds.Width > 0 && Bounds.Height > 0;

    private void EnsureLoop()
    {
        if (_loopRunning || !ShouldAnimate)
        {
            return;
        }

        var top = TopLevel.GetTopLevel(this);
        if (top is null)
        {
            return;
        }

        _loopRunning = true;
        top.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan _)
    {
        _loopRunning = false;
        if (!ShouldAnimate)
        {
            return;
        }

        InvalidateVisual();
        EnsureLoop();
    }
}
