using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using LyricPulse.Core.Abstractions;
using LyricPulse.Core.Models;
using LyricPulse.Rendering.Host;

namespace LyricPulse.App.Platform;

/// <summary>
/// Borderless, transparent, always-on-top click-through desktop overlay window sized strictly
/// within <c>screen.WorkingArea</c> using <see cref="WindowState.Normal"/> (never Maximized overshoot).
/// Stores mutable <see cref="CurrentBoundsConfig"/> updated atomically in <see cref="ApplyPlacement"/>
/// so runtime AnchorZone / SafeMarginPx / PerDisplayBounds changes take effect immediately.
/// </summary>
public sealed class OverlayWindow : Window, IDisposable
{
    private readonly IOverlayWindowPlatform _platform;
    private readonly LyricCanvasControl _canvas;
    private OverlayWindowPlacement _lastPlacement;
    private OverlayBoundsConfig _currentBoundsConfig;
    private Win32Properties.CustomWndProcHookCallback? _wndProcCallback;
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
        IsHitTestVisible = false;

        _canvas = canvasFactory(this);
        Content = _canvas;

        _wndProcCallback = OnOverlayWndProc;
        Win32Properties.AddWndProcHookCallback(this, _wndProcCallback);
    }

    public event EventHandler? DpiChanged;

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
        }

        _canvas.RequestWake();
    }

    public void ApplyWin32ClickThrough()
    {
        if (TryGetPlatformHandle() is { HandleDescriptor: "HWND", Handle: not 0 } platformHandle)
        {
            _platform.ApplyClickThroughOverlayStyles(platformHandle.Handle);
        }
    }

    public void SetOverlayPaused(bool paused)
    {
        _canvas.IsVisible = !paused;
        if (paused)
        {
            _canvas.ReleaseGpuResources();
        }
        else
        {
            _canvas.RequestWake();
        }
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

    private nint OnOverlayWndProc(nint hWnd, uint msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == Win32Native.WM_DPICHANGED)
        {
            DpiChanged?.Invoke(this, EventArgs.Empty);
        }

        return 0;
    }
}
