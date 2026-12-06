using System.Diagnostics;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using LyricPulse.Core.Abstractions;
using LyricPulse.Core.Models;
using LyricPulse.Rendering.Host;

namespace LyricPulse.App.Platform;

/// <summary>
/// Borderless, transparent, always-on-top click-through desktop overlay window sized strictly
/// within <c>screen.WorkingArea</c> using <see cref="WindowState.Normal"/> (never Maximized overshoot).
/// Stores mutable <see cref="CurrentBoundsConfig"/> updated atomically in <see cref="ApplyPlacement"/>
/// so runtime AnchorZone / SafeMarginPx / PerDisplayBounds changes take effect immediately.
/// Hover-to-unlock: the cursor is polled (the window never receives mouse messages while click-through),
/// and WS_EX_TRANSPARENT is lifted only while the cursor is over the hover pill.
/// </summary>
public sealed class OverlayWindow : Window, IDisposable
{
    /// <summary>Cursor poll period for hover-to-unlock: quick enough to feel instant, cheap enough to run all day.</summary>
    public static readonly TimeSpan HoverPollInterval = TimeSpan.FromMilliseconds(50);

    /// <summary>How long a hotkey confirmation stays on screen.</summary>
    public static readonly TimeSpan ToastDuration = TimeSpan.FromMilliseconds(1800);

    private const double ToastGap = 8;
    private const double ToastMaxWidth = 420;
    private static readonly TimeSpan ToastFadeDuration = TimeSpan.FromMilliseconds(160);

    private readonly IOverlayWindowPlatform _platform;
    private readonly LyricCanvasControl _canvas;
    private readonly OverlayHoverModel _hoverModel = new();
    private readonly OverlayHoverBar _hoverBar = new();
    private readonly Border _toast;
    private readonly TextBlock _toastText;
    private readonly DoubleTransition _toastFade = new() { Property = OpacityProperty, Duration = ToastFadeDuration, Easing = new CubicEaseOut() };
    private readonly DispatcherTimer _hoverTimer = new() { Interval = HoverPollInterval };
    private readonly DispatcherTimer _toastTimer = new() { Interval = ToastDuration };
    private readonly long _hoverEpoch = Stopwatch.GetTimestamp();
    private OverlayWindowPlacement _lastPlacement;
    private OverlayBoundsConfig _currentBoundsConfig;
    private Win32Properties.CustomWndProcHookCallback? _wndProcCallback;
    private bool _hoverEnabled;
    private bool _hoverLocked = true;
    private bool _reducedMotion;
    private bool _hitTestOpen;
    private bool _disposed;

    public OverlayWindow(
        string displayKey,
        IOverlayWindowPlatform platform,
        OverlayWindowPlacement initialPlacement,
        Func<OverlayWindow, LyricCanvasControl> canvasFactory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayKey);
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(initialPlacement);
        ArgumentNullException.ThrowIfNull(canvasFactory);

        DisplayKey = displayKey;
        _platform = platform;
        _lastPlacement = initialPlacement;
        _currentBoundsConfig = initialPlacement.BoundsConfig;

        Title = $"LyricPulse Overlay ({displayKey})";
        WindowState = WindowState.Normal;
        CanResize = false;
        SystemDecorations = SystemDecorations.None;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome;
        ExtendClientAreaTitleBarHeightHint = 0;

        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        TransparencyBackgroundFallback = Brushes.Transparent;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;

        // Only the hover pill ever takes input, and only while the cursor is over it with WS_EX_TRANSPARENT lifted.
        IsHitTestVisible = true;

        _canvas = canvasFactory(this);
        _canvas.IsHitTestVisible = false;

        _toastText = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = OverlayHoverBar.TextBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = ToastMaxWidth,
        };
        _toast = new Border
        {
            Background = OverlayHoverBar.InkBrush,
            BorderBrush = OverlayHoverBar.RimBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(14, 8),
            Child = _toastText,
            Opacity = 0,
            IsHitTestVisible = false,
            Transitions = new Transitions { _toastFade },
        };

        _hoverBar.ActionInvoked += OnHoverBarActionInvoked;
        var hoverLayer = new Canvas();
        hoverLayer.Children.Add(_toast);
        hoverLayer.Children.Add(_hoverBar);

        var root = new Panel();
        root.Children.Add(_canvas);
        root.Children.Add(hoverLayer);
        Content = root;

        _hoverTimer.Tick += OnHoverTick;
        _toastTimer.Tick += OnToastTimerTick;

        _wndProcCallback = OnOverlayWndProc;
        Win32Properties.AddWndProcHookCallback(this, _wndProcCallback);
    }

    public event EventHandler? DpiChanged;

    /// <summary>Raised when a hover pill button is clicked; carries the hotkey action the button stands for.</summary>
    public event EventHandler<HotkeyAction>? HoverActionRequested;

    public string DisplayKey { get; }

    public LyricCanvasControl CanvasControl => _canvas;

    public OverlayBoundsConfig CurrentBoundsConfig => Volatile.Read(ref _currentBoundsConfig);

    public void ApplyCachedPlacement() => ApplyPlacement(_lastPlacement);

    public void ApplyPlacement(OverlayWindowPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        _lastPlacement = placement;
        Volatile.Write(ref _currentBoundsConfig, placement.BoundsConfig);
        WindowState = WindowState.Normal;
        Position = new PixelPoint(placement.PositionXPx, placement.PositionYPx);
        Width = placement.WidthDip;
        Height = placement.HeightDip;

        // Enforce exact physical pixel bounds directly via Win32 on mixed-DPI secondary Windows 11 monitors
        // so identical DIP property assignments after Show() are never short-circuited as no-ops.
        if (TryGetPlatformHandle() is { HandleDescriptor: "HWND", Handle: not 0 } platformHandle)
        {
            var physW = Math.Max(1, (int)Math.Round(placement.WidthDip * placement.DpiScale));
            var physH = Math.Max(1, (int)Math.Round(placement.HeightDip * placement.DpiScale));
            _ = Win32Native.SetWindowPos(
                platformHandle.Handle,
                Win32Native.HWND_TOPMOST,
                placement.PositionXPx,
                placement.PositionYPx,
                physW,
                physH,
                Win32Native.SWP_NOACTIVATE | Win32Native.SWP_FRAMECHANGED);
            _platform.ApplyClickThroughOverlayStyles(platformHandle.Handle);

            // Styles were re-applied with WS_EX_TRANSPARENT; the next hover tick lifts it again if needed.
            _hitTestOpen = false;
        }

        _canvas.RequestWake();
    }

    public void ApplyWin32ClickThrough()
    {
        if (TryGetPlatformHandle() is { HandleDescriptor: "HWND", Handle: not 0 } platformHandle)
        {
            _platform.ApplyClickThroughOverlayStyles(platformHandle.Handle);
            _hitTestOpen = false;
        }
    }

    public void SetOverlayPaused(bool paused)
    {
        _canvas.IsVisible = !paused;
        if (paused)
        {
            _toastTimer.Stop();
            _toast.Opacity = 0;
            _canvas.ReleaseGpuResources();
        }
        else
        {
            _canvas.RequestWake();
        }
    }

    /// <summary>
    /// Turns hover-to-unlock on or off and passes the current lock and motion settings.
    /// Off whenever lyrics are hidden, nothing is playing, or a full-screen app is in front.
    /// </summary>
    public void SetHoverContext(bool enabled, bool clickThroughLocked, bool reducedMotion)
    {
        _hoverLocked = clickThroughLocked;
        _reducedMotion = reducedMotion;
        _toastFade.Duration = reducedMotion ? TimeSpan.Zero : ToastFadeDuration;
        if (_disposed || _hoverEnabled == enabled)
        {
            return;
        }

        _hoverEnabled = enabled;
        if (enabled)
        {
            _hoverTimer.Start();
            return;
        }

        _hoverTimer.Stop();
        _hoverModel.Reset();
        ApplyHoverModel();
    }

    /// <summary>Shows a short confirmation above the lyrics, such as the result of a hotkey.</summary>
    public void ShowToast(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (_disposed || !IsVisible || !_canvas.IsVisible)
        {
            return;
        }

        _toastText.Text = text;
        PositionToast();
        _toast.Opacity = 1;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    public void InvalidateGpuResources()
    {
        _canvas.ReleaseGpuResources();
        _canvas.RequestWake();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _hoverTimer.Stop();
        _toastTimer.Stop();
        _hoverTimer.Tick -= OnHoverTick;
        _toastTimer.Tick -= OnToastTimerTick;
        _hoverBar.ActionInvoked -= OnHoverBarActionInvoked;
        if (_wndProcCallback is not null)
        {
            Win32Properties.RemoveWndProcHookCallback(this, _wndProcCallback);
            _wndProcCallback = null;
        }

        _canvas.Dispose();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (ActualTransparencyLevel != WindowTransparencyLevel.Transparent)
        {
            // Never cover a monitor with an opaque topmost click-through curtain if host compositor drops alpha.
            SetOverlayPaused(paused: true);
            Hide();
            return;
        }

        ApplyPlacement(_lastPlacement);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        Dispose();
    }

    private static Rect LyricBand(OverlayWindowPlacement placement)
    {
        var zone = placement.SafeZoneDip;
        return new Rect(zone.LeftDip, zone.TopDip, zone.WidthDip, zone.HeightDip);
    }

    /// <summary>The cursor in this window's DIPs, or null when it is on another monitor.</summary>
    private static Point? SampleCursor(OverlayWindowPlacement placement)
    {
        if (!Win32Native.GetCursorPos(out var point))
        {
            return null;
        }

        var scale = placement.DpiScale > 0 ? placement.DpiScale : 1.0;
        var local = new Point((point.X - placement.PositionXPx) / scale, (point.Y - placement.PositionYPx) / scale);
        return local.X >= 0 && local.Y >= 0 && local.X < placement.WidthDip && local.Y < placement.HeightDip
            ? local
            : null;
    }

    private void OnHoverTick(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        var placement = _lastPlacement;
        _hoverModel.Surface = new Size(placement.WidthDip, placement.HeightDip);
        _hoverModel.Update(
            Stopwatch.GetElapsedTime(_hoverEpoch),
            SampleCursor(placement),
            LyricBand(placement),
            _hoverLocked,
            _hoverEnabled);
        ApplyHoverModel();
    }

    private void ApplyHoverModel()
    {
        var phase = _hoverModel.Phase;
        if (phase != OverlayHoverPhase.Hidden)
        {
            var rect = _hoverModel.PillRect;
            Canvas.SetLeft(_hoverBar, rect.X);
            Canvas.SetTop(_hoverBar, rect.Y);
            _hoverBar.Width = rect.Width;
            _hoverBar.Height = rect.Height;
            _hoverBar.CornerRadius = new CornerRadius(rect.Height / 2);
        }

        if (_hoverBar.ShowPhase(phase, _reducedMotion) && _toast.Opacity > 0)
        {
            PositionToast();
        }

        SetHitTestOpen(_hoverModel.IsInteractive);
    }

    /// <summary>Centres the toast on the lyric band, below the pill when it shows, and clear of the corners.</summary>
    private void PositionToast()
    {
        var placement = _lastPlacement;
        var band = LyricBand(placement);
        _toast.Measure(Size.Infinity);
        var size = _toast.DesiredSize;

        var minX = Math.Max(band.Left, OverlayHoverModel.CornerClearance);
        var maxX = Math.Min(band.Right, placement.WidthDip - OverlayHoverModel.CornerClearance) - size.Width;
        var x = maxX < minX ? minX : Math.Clamp(band.Center.X - (size.Width / 2), minX, maxX);
        var y = _hoverModel.Phase == OverlayHoverPhase.Hidden
            ? band.Top + OverlayHoverModel.PillInset
            : _hoverModel.PillRect.Bottom + ToastGap;

        Canvas.SetLeft(_toast, x);
        Canvas.SetTop(_toast, y);
    }

    /// <summary>Lifts WS_EX_TRANSPARENT only while the cursor is over the pill; everywhere else clicks pass through.</summary>
    private void SetHitTestOpen(bool open)
    {
        if (open == _hitTestOpen ||
            TryGetPlatformHandle() is not { HandleDescriptor: "HWND", Handle: not 0 } platformHandle)
        {
            return;
        }

        var current = Win32Native.GetWindowLongPtr(platformHandle.Handle, Win32Native.GWL_EXSTYLE);
        var desired = open
            ? current & ~Win32Native.WS_EX_TRANSPARENT
            : current | Win32Native.WS_EX_TRANSPARENT;
        if (desired != current)
        {
            _ = Win32Native.SetWindowLongPtr(platformHandle.Handle, Win32Native.GWL_EXSTYLE, desired);
        }

        _hitTestOpen = open;
    }

    private void OnToastTimerTick(object? sender, EventArgs e)
    {
        _toastTimer.Stop();
        _toast.Opacity = 0;
    }

    private void OnHoverBarActionInvoked(object? sender, HotkeyAction action) =>
        HoverActionRequested?.Invoke(this, action);

    private nint OnOverlayWndProc(nint hWnd, uint msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == Win32Native.WM_DPICHANGED)
        {
            DpiChanged?.Invoke(this, EventArgs.Empty);
        }

        return 0;
    }
}
