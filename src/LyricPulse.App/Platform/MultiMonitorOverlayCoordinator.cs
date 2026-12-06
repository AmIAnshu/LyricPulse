using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using LyricPulse.Core.Abstractions;
using LyricPulse.Core.Models;
using LyricPulse.Rendering.Host;

namespace LyricPulse.App.Platform;

/// <summary>
/// Manages per-monitor transparent click-through <see cref="OverlayWindow"/> instances across
/// mixed-DPI displays with 250ms debounced hotplug, DPI-change, sleep/wake, and WM_SETTINGCHANGE hooks.
/// </summary>
public sealed class MultiMonitorOverlayCoordinator : IDisposable
{
    public static readonly TimeSpan HotplugDebounceDelay = TimeSpan.FromMilliseconds(250);

    private readonly IOverlayWindowPlatform _platform;
    private readonly Func<OverlayWindow, LyricCanvasControl> _canvasFactory;
    private readonly Dictionary<string, OverlayWindow> _overlays = new(StringComparer.OrdinalIgnoreCase);

    private Window? _anchorWindow;
    private Win32Properties.CustomWndProcHookCallback? _wndProcCallback;
    private DispatcherTimer? _reconcileTimer;
    private AppSettings _currentSettings = AppSettings.Default;
    private bool _isFullscreenPaused;
    private bool _hoverHasContent;
    private bool _hoverLocked = true;
    private bool _hoverReducedMotion;
    private bool _pendingGpuReset;
    private bool _disposed;

    public MultiMonitorOverlayCoordinator(
        IOverlayWindowPlatform platform,
        Func<OverlayWindow, LyricCanvasControl> canvasFactory)
    {
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(canvasFactory);

        _platform = platform;
        _canvasFactory = canvasFactory;
    }

    public int ActiveOverlayCount => _overlays.Count;

    public IReadOnlyList<MonitorDescriptor> EnumerateCurrentMonitors() =>
        _anchorWindow is null ? [] : EnumerateMonitors(_anchorWindow.Screens.All);

    /// <summary>Raised when Windows broadcasts WM_SETTINGCHANGE (e.g. Light/Dark taskbar change).</summary>
    public event EventHandler? SystemSettingsChanged;

    /// <summary>Raised after monitors reconcile on hotplug, DPI change, or power resume.</summary>
    public event EventHandler? DisplaysChanged;

    /// <summary>Raised when a button on an overlay's hover pill is clicked; carries the matching hotkey action.</summary>
    public event EventHandler<HotkeyAction>? HoverActionRequested;

    public void AttachAnchorWindow(Window anchorWindow)
    {
        ArgumentNullException.ThrowIfNull(anchorWindow);
        ObjectDisposedException.ThrowIf(_disposed, this);

        DetachAnchorWindow();
        _anchorWindow = anchorWindow;
        _anchorWindow.Screens.Changed += OnScreensChanged;

        _wndProcCallback = OnAnchorWndProc;
        Win32Properties.AddWndProcHookCallback(_anchorWindow, _wndProcCallback);

        _reconcileTimer = new DispatcherTimer { Interval = HotplugDebounceDelay };
        _reconcileTimer.Tick += OnDebounceTimerTick;

        ReconcileNow();
    }

    public void UpdateSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _currentSettings = settings.ValidateAndNormalize();
        ReconcileNow();
    }

    public void SetFullscreenPaused(bool paused)
    {
        if (_isFullscreenPaused == paused)
        {
            return;
        }

        _isFullscreenPaused = paused;
        ApplyVisibilityState();
    }

    /// <summary>
    /// Passes what hover-to-unlock needs from the latest playback snapshot. Hover stays off while nothing is
    /// on screen to hover (no demo and no lyrics), so a pill never pops up over an empty desktop.
    /// </summary>
    public void SetHoverContext(bool hasLyricContent, bool clickThroughLocked, bool reducedMotion)
    {
        if (_hoverHasContent == hasLyricContent &&
            _hoverLocked == clickThroughLocked &&
            _hoverReducedMotion == reducedMotion)
        {
            return;
        }

        _hoverHasContent = hasLyricContent;
        _hoverLocked = clickThroughLocked;
        _hoverReducedMotion = reducedMotion;
        ApplyHoverState();
    }

    /// <summary>Shows a short confirmation on every visible overlay.</summary>
    public void ShowToast(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        foreach (var overlay in _overlays.Values)
        {
            overlay.ShowToast(text);
        }
    }

    public void WakeAllCanvases()
    {
        foreach (var overlay in _overlays.Values)
        {
            overlay.CanvasControl.RequestWake();
        }
    }

    public void ScheduleReconcile(bool invalidateGpu = false)
    {
        if (_disposed)
        {
            return;
        }

        if (invalidateGpu)
        {
            _pendingGpuReset = true;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || _reconcileTimer is null)
            {
                return;
            }

            _reconcileTimer.Stop();
            _reconcileTimer.Start();
        });
    }

    public void ReconcileNow()
    {
        if (_disposed || _anchorWindow is null)
        {
            return;
        }

        var descriptors = EnumerateMonitors(_anchorWindow.Screens.All);
        var placements = OverlayBoundsCalculator.ComputePlacements(descriptors, _currentSettings);
        var activeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var placement in placements)
        {
            if (!activeKeys.Add(placement.DisplayKey))
            {
                // Guard against duplicate display keys overwriting an active window
                continue;
            }

            if (_overlays.TryGetValue(placement.DisplayKey, out var existing))
            {
                existing.ApplyPlacement(placement);
                if (_pendingGpuReset)
                {
                    existing.InvalidateGpuResources();
                }
            }
            else
            {
                var overlay = new OverlayWindow(placement.DisplayKey, _platform, placement, _canvasFactory);
                overlay.DpiChanged += OnOverlayDpiChanged;
                overlay.HoverActionRequested += OnOverlayHoverActionRequested;
                overlay.ApplyPlacement(placement);
                _overlays[placement.DisplayKey] = overlay;

                if (ShouldOverlaysBeVisible())
                {
                    overlay.Show();
                    // Re-apply placement AFTER Show() so mixed-DPI secondary monitors settle to target monitor DPI
                    overlay.ApplyPlacement(placement);
                }
            }
        }

        var staleKeys = _overlays.Keys.Where(k => !activeKeys.Contains(k)).ToList();
        foreach (var staleKey in staleKeys)
        {
            if (_overlays.Remove(staleKey, out var staleOverlay))
            {
                staleOverlay.DpiChanged -= OnOverlayDpiChanged;
                staleOverlay.HoverActionRequested -= OnOverlayHoverActionRequested;
                staleOverlay.Close();
                staleOverlay.Dispose();
            }
        }

        _pendingGpuReset = false;
        ApplyVisibilityState();
        DisplaysChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DetachAnchorWindow();

        foreach (var overlay in _overlays.Values)
        {
            overlay.DpiChanged -= OnOverlayDpiChanged;
            overlay.HoverActionRequested -= OnOverlayHoverActionRequested;
            overlay.Close();
            overlay.Dispose();
        }

        _overlays.Clear();
    }

    private bool ShouldOverlaysBeVisible()
    {
        var lyricsActive = _currentSettings.DesktopOverlayEnabled && _currentSettings.LyricsVisible;
        var lumnEdgeActive = _currentSettings.EdgeGlowDesktopEnabled && _currentSettings.EdgeGlowMode != EdgeGlowMode.Off;
        return (lyricsActive || lumnEdgeActive) &&
               !(_isFullscreenPaused && _currentSettings.HideDuringFullscreen);
    }

    private void ApplyVisibilityState()
    {
        var shouldShow = ShouldOverlaysBeVisible();
        foreach (var overlay in _overlays.Values)
        {
            if (shouldShow)
            {
                if (!overlay.IsVisible)
                {
                    overlay.Show();
                    overlay.ApplyCachedPlacement();
                }

                overlay.SetOverlayPaused(paused: false);
            }
            else
            {
                overlay.SetOverlayPaused(paused: true);
                if (overlay.IsVisible)
                {
                    overlay.Hide();
                }
            }
        }

        ApplyHoverState();
    }

    /// <summary>Hover-to-unlock runs only over visible lyrics and never while a full-screen app is in front.</summary>
    private void ApplyHoverState()
    {
        var enabled = ShouldOverlaysBeVisible() &&
                      _currentSettings.DesktopOverlayEnabled &&
                      _currentSettings.LyricsVisible &&
                      !_isFullscreenPaused &&
                      _hoverHasContent;
        foreach (var overlay in _overlays.Values)
        {
            overlay.SetHoverContext(enabled && overlay.IsVisible, _hoverLocked, _hoverReducedMotion);
        }
    }

    private void OnOverlayHoverActionRequested(object? sender, HotkeyAction action) =>
        HoverActionRequested?.Invoke(this, action);

    private static List<MonitorDescriptor> EnumerateMonitors(IReadOnlyList<Screen> screens)
    {
        var result = new List<MonitorDescriptor>(screens.Count);
        for (var i = 0; i < screens.Count; i++)
        {
            var screen = screens[i];
            var work = screen.WorkingArea;
            var bounds = screen.Bounds;
            var centerX = work.X + (work.Width / 2);
            var centerY = work.Y + (work.Height / 2);

            var deviceName = Win32OverlayInterop.TryGetMonitorDeviceName(centerX, centerY);
            var displayKey = !string.IsNullOrWhiteSpace(deviceName)
                ? deviceName
                : !string.IsNullOrWhiteSpace(screen.DisplayName)
                    ? screen.DisplayName
                    : $"DISPLAY_{work.X}_{work.Y}_{work.Width}x{work.Height}";

            var friendly = !string.IsNullOrWhiteSpace(screen.DisplayName)
                ? screen.DisplayName
                : $"Display {i + 1} ({displayKey})";

            var dpiScale = Win32OverlayInterop.GetEffectiveMonitorScale(centerX, centerY, screen.Scaling);

            result.Add(new MonitorDescriptor(
                DisplayKey: displayKey,
                FriendlyName: friendly,
                WorkingLeftPx: work.X,
                WorkingTopPx: work.Y,
                WorkingWidthPx: work.Width,
                WorkingHeightPx: work.Height,
                EffectiveDpiScale: dpiScale,
                IsPrimary: screen.IsPrimary,
                MonitorLeftPx: bounds.X,
                MonitorTopPx: bounds.Y,
                MonitorWidthPx: bounds.Width,
                MonitorHeightPx: bounds.Height));
        }

        return result;
    }

    private void OnScreensChanged(object? sender, EventArgs e) => ScheduleReconcile();

    private void OnOverlayDpiChanged(object? sender, EventArgs e) => ScheduleReconcile(invalidateGpu: true);

    private void OnDebounceTimerTick(object? sender, EventArgs e)
    {
        _reconcileTimer?.Stop();
        ReconcileNow();
    }

    private nint OnAnchorWndProc(nint hWnd, uint msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg is Win32Native.WM_DISPLAYCHANGE or Win32Native.WM_DPICHANGED)
        {
            ScheduleReconcile(invalidateGpu: true);
        }
        else if (msg == Win32Native.WM_POWERBROADCAST &&
                 wParam is Win32Native.PBT_APMRESUMEAUTOMATIC
                     or Win32Native.PBT_APMRESUMESUSPEND
                     or Win32Native.PBT_POWERSETTINGCHANGE)
        {
            ScheduleReconcile(invalidateGpu: true);
        }
        else if (msg == Win32Native.WM_SETTINGCHANGE)
        {
            Dispatcher.UIThread.Post(() => SystemSettingsChanged?.Invoke(this, EventArgs.Empty));
        }

        return 0;
    }

    private void DetachAnchorWindow()
    {
        if (_reconcileTimer is not null)
        {
            _reconcileTimer.Stop();
            _reconcileTimer.Tick -= OnDebounceTimerTick;
            _reconcileTimer = null;
        }

        if (_anchorWindow is not null)
        {
            _anchorWindow.Screens.Changed -= OnScreensChanged;
            if (_wndProcCallback is not null)
            {
                Win32Properties.RemoveWndProcHookCallback(_anchorWindow, _wndProcCallback);
                _wndProcCallback = null;
            }

            _anchorWindow = null;
        }
    }
}
