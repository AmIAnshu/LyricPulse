using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LyricPulse.Core.Models;
using LyricPulse.Core.Runtime;
using LyricPulse.Rendering.Fonts;
using LyricPulse.Rendering.Host;
using LyricPulse.Rendering.Shaders;
using LyricPulse.UI.Controls;
using LyricPulse.UI.Theme;
using LyricPulse.UI.Themes;
using LyricPulse.UI.ViewModels;

namespace LyricPulse.UI.Views;

/// <summary>
/// The Studio: a full-bleed lyric stage with a floating header and transport dock that fade out while music plays,
/// a style browser drawer on the left and the settings drawer on the right (docked beside the stage on wide windows).
/// </summary>
public partial class StageWindow : Window, IDisposable
{
    private static readonly Easing EnterEasing = new SplineEasing(0.16, 1, 0.3, 1);
    private static readonly Easing ExitEasing = new SplineEasing(0.7, 0, 0.84, 0);
    private static readonly TimeSpan DrawerEnterDuration = TimeSpan.FromMilliseconds(240);
    private static readonly TimeSpan DrawerEnterReducedDuration = TimeSpan.FromMilliseconds(120);
    private const double DrawerEnterOffset = 16;

    private readonly FontAssetRegistry? _fonts;
    private readonly ShaderLibrary? _shaders;
    private readonly FrameBudgetTelemetry? _telemetry;
    private readonly ILyricSceneRendererFactory? _rendererFactory;
    private readonly StageCardCanvasHost? _heroHost;
    private readonly Dictionary<OverlayStyleId, StageCardCanvasHost> _cardHosts = new();
    private readonly Dictionary<Control, HudPartMotion> _hudMotion = new();
    private readonly DispatcherTimer _postFullscreenSettleTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly DispatcherTimer _transportTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Cursor _hiddenCursor = new(StandardCursorType.None);

    private readonly SolidColorBrush _dynamicAccentPrimaryBrush = new(Color.FromRgb(0x63, 0x66, 0xF1));
    private readonly SolidColorBrush _dynamicAccentPrimaryHoverBrush = new(Color.FromRgb(0x74, 0x77, 0xF4));
    private readonly SolidColorBrush _dynamicAccentPrimaryPressedBrush = new(Color.FromRgb(0x4F, 0x46, 0xE5));
    private readonly SolidColorBrush _dynamicAccentTextBrush = new(Color.FromRgb(0xC7, 0xD2, 0xFE));
    private readonly SolidColorBrush _dynamicAccentBorderBrush = new(Color.FromRgb(0x81, 0x8C, 0xF8));
    private readonly SolidColorBrush _dynamicAccentSoftBgBrush = new(Color.FromRgb(0x1E, 0x22, 0x42));
    private readonly SolidColorBrush _dynamicFocusRingBrush = new(Color.FromRgb(0xC7, 0xD2, 0xFE));

    private Color _lastAppliedAccent1;
    private Color _lastAppliedAccent2;
    private Color _lastAppliedAccent3;
    private bool _lastAppliedIsLight;
    private bool _hasAppliedAlbumChrome;

    private WindowState _stateBeforeFullscreen = WindowState.Normal;
    private Point? _lastPointerPosition;
    private bool _pointerOverHeader;
    private bool _pointerOverDock;
    private bool _syncingScrubber;
    private bool _scrubMoved;
    private bool _allowShutdownClose;
    private bool _disposed;

    public StageWindow()
    {
        InitializeComponent();
    }

    public StageWindow(
        StageViewModel viewModel,
        FontAssetRegistry fonts,
        ShaderLibrary shaders,
        FrameBudgetTelemetry telemetry,
        ILyricSceneRendererFactory rendererFactory)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _fonts = fonts ?? throw new ArgumentNullException(nameof(fonts));
        _shaders = shaders ?? throw new ArgumentNullException(nameof(shaders));
        _telemetry = telemetry ?? throw new ArgumentNullException(nameof(telemetry));
        _rendererFactory = rendererFactory ?? throw new ArgumentNullException(nameof(rendererFactory));

        InitializeComponent();
        Title = AppChannel.Current.WindowTitle;
        DataContext = viewModel;

        // The stage is full-bleed: the header and dock float over it, so no bottom fade.
        _heroHost = new StageCardCanvasHost(viewModel.Runtime, fonts, shaders, telemetry, rendererFactory)
        {
            SurfaceMode = StageRenderSurfaceMode.StageCanvas,
            BottomFadeToBlack = false,
            TargetMaxFps = 0 // Native vsync on the hero stage
        };
        HeroStageSlot.Content = _heroHost;

        _postFullscreenSettleTimer.Tick += OnPostFullscreenSettle;
        _transportTimer.Tick += OnTransportTick;

        RegisterAlbumChromeBrushes();
        SyncAlbumEnvironmentTheme(viewModel, force: true);
        ActualThemeVariantChanged += OnActualThemeVariantChanged;

        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.FilteredStyleCards.CollectionChanged += OnFilteredStyleCardsChanged;
        viewModel.LrcFilePicker = PickLrcFileAsync;

        WireInput();
        SizeChanged += OnWindowSizeChanged;
        TransportDock.SizeChanged += OnTransportDockSizeChanged;
        StyleBrowserScroller.ScrollChanged += (_, _) => UpdateVisibleStripCards();
        Deactivated += OnWindowDeactivated;

        // Windows 11 rounds window corners; the winter rim follows them.
        WinterRim.RimCornerRadius = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? 8 : 0;
        ApplyWinterSkin(viewModel);
        SyncScrubberFromViewModel(viewModel);
        ApplyHudVisibility(animate: false);
    }

    public void PrepareForShutdown() => _allowShutdownClose = true;

    public void SurfaceAndFocus(bool openSettingsDrawer = false)
    {
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        if (DataContext is StageViewModel vm)
        {
            vm.IsCompactDrawerMode = !StudioLayout.ShouldDockSettings(Bounds.Width);
            if (openSettingsDrawer)
            {
                vm.IsSettingsDrawerOpen = true;
            }

            vm.Runtime.SetStageWindowOpen(true);
            vm.RefreshTransport();
            vm.NotifyHudActivity();
        }

        Activate();
        WakeStageCanvas();
        UpdateTransportTimer();
        UpdateVisibleStripCards();
    }

    public void WakeStageCanvas()
    {
        if (_disposed || !IsVisible || WindowState == WindowState.Minimized)
        {
            return;
        }

        if (_heroHost is not null)
        {
            _heroHost.IsCardPaused = false;
            _heroHost.RequestWake();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (DataContext is StageViewModel vm)
        {
            vm.PropertyChanged -= OnViewModelPropertyChanged;
            vm.FilteredStyleCards.CollectionChanged -= OnFilteredStyleCardsChanged;
            vm.LrcFilePicker = null;
        }

        _transportTimer.Stop();
        _postFullscreenSettleTimer.Stop();
        _heroHost?.Dispose();
        foreach (var host in _cardHosts.Values)
        {
            host.Dispose();
        }

        _cardHosts.Clear();
        StageArea?.ClearValue(CursorProperty);
        _hiddenCursor.Dispose();
        GC.SuppressFinalize(this);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (_disposed)
        {
            return;
        }

        if (change.Property == WindowStateProperty || change.Property == WindowDecorationMarginProperty)
        {
            UpdateChromeInsets();
        }

        if (change.Property == WindowStateProperty || change.Property == IsVisibleProperty)
        {
            UpdateTransportTimer();
            if (IsVisible && WindowState != WindowState.Minimized)
            {
                WakeStageCanvas();
                UpdateVisibleStripCards();
            }
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        UpdateChromeInsets();
        if (DataContext is StageViewModel vm)
        {
            vm.IsCompactDrawerMode = !StudioLayout.ShouldDockSettings(Bounds.Width);
            vm.Runtime.SetStageWindowOpen(true);
            vm.RefreshTransport();
            vm.NotifyHudActivity();
        }

        WakeStageCanvas();
        UpdateTransportTimer();
        UpdateVisibleStripCards();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_allowShutdownClose)
        {
            // The close button hides to the tray and pauses every canvas so the Studio costs no GPU while hidden.
            e.Cancel = true;
            Hide();
            if (DataContext is StageViewModel vm)
            {
                FinishScrub(vm);
                vm.IsFullscreen = false;
                vm.Runtime.SetStageWindowOpen(false);
            }

            _transportTimer.Stop();
            if (_heroHost is not null)
            {
                _heroHost.IsCardPaused = true;
                _heroHost.ReleaseGpuResources();
            }

            PauseAllPreviewCards(true);
            foreach (var host in _cardHosts.Values)
            {
                host.ReleaseGpuResources();
            }

            return;
        }

        base.OnClosing(e);
        Dispose();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (DataContext is not StageViewModel vm)
        {
            base.OnKeyDown(e);
            return;
        }

        if (vm.IsRecordingHotkey)
        {
            if (e.Key == Key.Escape)
            {
                vm.CancelHotkeyCapture();
                e.Handled = true;
                return;
            }

            if (e.Key is Key.Back or Key.Delete)
            {
                vm.ClearCurrentRecordingHotkey();
                e.Handled = true;
                return;
            }

            if (e.Key is not (Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin))
            {
                var gesture = FormatKeyGesture(e.Key, e.KeyModifiers);
                var hasMod = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) != 0;
                vm.CommitCapturedHotkey(gesture, hasMod);
                e.Handled = true;
                return;
            }
        }

        var focused = FocusManager?.GetFocusedElement();
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            vm.IsStyleBrowserOpen = true;
            Dispatcher.UIThread.Post(() => StyleSearchBox.Focus(NavigationMethod.Tab), DispatcherPriority.Loaded);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Control)
        {
            switch (e.Key)
            {
                case Key.Left:
                    vm.NudgeOffsetCommand.Execute(-0.5);
                    e.Handled = true;
                    return;
                case Key.Right:
                    vm.NudgeOffsetCommand.Execute(0.5);
                    e.Handled = true;
                    return;
                case Key.D0:
                case Key.NumPad0:
                    vm.ResetOffsetCommand.Execute(null);
                    e.Handled = true;
                    return;
            }
        }

        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None && focused is null or Window or Slider)
        {
            if (vm.TogglePlayPauseCommand.CanExecute(null))
            {
                vm.TogglePlayPauseCommand.Execute(null);
            }

            e.Handled = true;
            return;
        }

        if (e.Key is Key.Left or Key.Right &&
            e.KeyModifiers == KeyModifiers.None &&
            focused is not (Slider or TextBox or Button or ToggleButton))
        {
            if (e.Key == Key.Left)
            {
                vm.PreviousStyleCommand.Execute(null);
            }
            else
            {
                vm.NextStyleCommand.Execute(null);
            }

            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    // ---------- Input wiring ----------

    private void WireInput()
    {
        // Window-wide previews: they see every press, move, release and key, even ones a control handles.
        AddHandler(PointerPressedEvent, OnWindowPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnWindowPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnWindowPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnWindowKeyDownPreview, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(GotFocusEvent, OnAnyGotFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(LostFocusEvent, OnAnyLostFocus, RoutingStrategies.Bubble, handledEventsToo: true);

        TransportScrubber.AddHandler(PointerPressedEvent, OnScrubberPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        TransportScrubber.AddHandler(KeyDownEvent, OnScrubberKeyDown, RoutingStrategies.Tunnel);
        TransportScrubber.PropertyChanged += OnScrubberPropertyChanged;

        StudioHeader.PointerEntered += OnHudPartPointerEntered;
        StudioHeader.PointerExited += OnHudPartPointerExited;
        TransportDock.PointerEntered += OnHudPartPointerEntered;
        TransportDock.PointerExited += OnHudPartPointerExited;
    }

    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not StageViewModel vm)
        {
            return;
        }

        vm.NotifyHudActivity();
        var source = e.Source as Visual;

        // Light dismiss for the timing popover; its own pill toggles it.
        if (vm.IsSyncPopoverOpen && !IsWithin(source, SyncPopover) && !IsWithin(source, SyncPill))
        {
            vm.ActivePopover = StudioPopoverKind.None;
        }

        // A mouse press anywhere else releases the keyboard pin, so the HUD can fade again.
        if (vm.IsHudFocusWithin && !IsInsideHud(source))
        {
            vm.IsHudFocusWithin = false;
        }
    }

    private void OnWindowPointerMoved(object? sender, PointerEventArgs e)
    {
        // Windows can send a move with no motion when the cursor is hidden or shown; ignore those so the
        // full-screen HUD does not flicker back in by itself.
        var position = e.GetPosition(this);
        if (_lastPointerPosition is { } last && Math.Abs(last.X - position.X) < 1.5 && Math.Abs(last.Y - position.Y) < 1.5)
        {
            return;
        }

        _lastPointerPosition = position;
        (DataContext as StageViewModel)?.NotifyHudActivity();
    }

    private void OnWindowPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (DataContext is StageViewModel vm)
        {
            FinishScrub(vm);
        }
    }

    private void OnWindowKeyDownPreview(object? sender, KeyEventArgs e) =>
        (DataContext as StageViewModel)?.NotifyHudActivity();

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        // Safety net: a drag that ends outside the window still commits.
        if (DataContext is StageViewModel vm)
        {
            FinishScrub(vm);
        }
    }

    private void OnAnyGotFocus(object? sender, GotFocusEventArgs e)
    {
        if (DataContext is not StageViewModel vm)
        {
            return;
        }

        // Only keyboard focus pins the HUD; a mouse click on a dock button must not keep it up forever.
        var keyboard = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
        vm.IsHudFocusWithin = keyboard && IsInsideHud(e.Source as Visual);
    }

    private void OnAnyLostFocus(object? sender, RoutedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || DataContext is not StageViewModel vm || !vm.IsHudFocusWithin)
            {
                return;
            }

            if (FocusManager?.GetFocusedElement() is not Visual focused || !IsInsideHud(focused))
            {
                vm.IsHudFocusWithin = false;
            }
        }, DispatcherPriority.Input);
    }

    private void OnHudPartPointerEntered(object? sender, PointerEventArgs e) => UpdatePointerOverHud(sender, over: true);

    private void OnHudPartPointerExited(object? sender, PointerEventArgs e) => UpdatePointerOverHud(sender, over: false);

    private void UpdatePointerOverHud(object? sender, bool over)
    {
        if (ReferenceEquals(sender, StudioHeader))
        {
            _pointerOverHeader = over;
        }
        else if (ReferenceEquals(sender, TransportDock))
        {
            _pointerOverDock = over;
        }

        if (DataContext is StageViewModel vm)
        {
            vm.IsPointerOverHud = _pointerOverHeader || _pointerOverDock;
        }
    }

    private bool IsInsideHud(Visual? visual) =>
        IsWithin(visual, StudioHeader) || IsWithin(visual, TransportDock) || IsWithin(visual, WelcomeTip);

    private static bool IsWithin(Visual? visual, Visual? container) =>
        visual is not null && container is not null &&
        (ReferenceEquals(visual, container) || container.IsVisualAncestorOf(visual));

    private bool IsFocusWithin(Visual container) =>
        FocusManager?.GetFocusedElement() is Visual focused && IsWithin(focused, container);

    // ---------- Transport scrubber ----------

    private void OnScrubberPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is StageViewModel vm && e.GetCurrentPoint(TransportScrubber).Properties.IsLeftButtonPressed)
        {
            _scrubMoved = false;
            vm.BeginScrub();
        }
    }

    private void OnScrubberPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != RangeBase.ValueProperty || _syncingScrubber || DataContext is not StageViewModel vm || !vm.IsScrubbing)
        {
            return;
        }

        // While scrubbing the VM only previews the position; the seek happens once, on release.
        _scrubMoved = true;
        vm.TransportPositionSeconds = TransportScrubber.Value;
    }

    private void OnScrubberKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not StageViewModel vm || e.KeyModifiers != KeyModifiers.None || !vm.CanSeek)
        {
            return;
        }

        var current = vm.TransportPositionSeconds;
        double? target = e.Key switch
        {
            Key.Left or Key.Down => current - 5,
            Key.Right or Key.Up => current + 5,
            Key.PageDown => current - 15,
            Key.PageUp => current + 15,
            Key.Home => 0,
            Key.End => vm.TransportDurationSeconds,
            _ => null
        };

        if (target is { } seconds)
        {
            // The VM clamps and seeks straight away for keyboard steps.
            vm.TransportPositionSeconds = seconds;
            e.Handled = true;
        }
    }

    private void FinishScrub(StageViewModel vm)
    {
        if (!vm.IsScrubbing)
        {
            return;
        }

        if (_scrubMoved)
        {
            vm.TransportPositionSeconds = TransportScrubber.Value;
            _ = vm.CommitScrubAsync();
        }
        else
        {
            vm.CancelScrub();
        }

        _scrubMoved = false;
    }

    private void SyncScrubberFromViewModel(StageViewModel vm)
    {
        if (vm.IsScrubbing || TransportScrubber is null)
        {
            return;
        }

        _syncingScrubber = true;
        try
        {
            TransportScrubber.Value = vm.TransportPositionSeconds;
        }
        finally
        {
            _syncingScrubber = false;
        }
    }

    private void UpdateTransportTimer()
    {
        var run = !_disposed && IsVisible && WindowState != WindowState.Minimized && DataContext is StageViewModel;
        if (run && !_transportTimer.IsEnabled)
        {
            _transportTimer.Start();
        }
        else if (!run && _transportTimer.IsEnabled)
        {
            _transportTimer.Stop();
        }
    }

    private void OnTransportTick(object? sender, EventArgs e)
    {
        if (_disposed || DataContext is not StageViewModel vm)
        {
            return;
        }

        vm.RefreshTransport();
        vm.TickHud();

        // Snow sways with the music: bass or beat energy, smoothed inside the layer.
        if (SnowLayer.IsVisible && SnowLayer.IsAnimated)
        {
            var audio = vm.Runtime.SampleFrame().EffectiveAudioMetrics;
            var energy = Math.Max(audio.BassEnergy, audio.BeatPulse);
            SnowLayer.BeatEnergy = float.IsFinite(energy) ? Math.Clamp(energy, 0f, 1f) : 0f;
        }
    }

    // ---------- HUD ----------

    private void ApplyHudVisibility(bool animate)
    {
        if (DataContext is not StageViewModel vm || StudioHeader is null)
        {
            return;
        }

        var visible = vm.IsHudVisible;
        var reduced = vm.IsMotionReduced;
        var slide = HudMotion.SlideOffset(reduced);
        SetHudPart(StudioHeader, visible, -slide, reduced, animate);
        SetHudPart(TransportDock, visible, slide, reduced, animate);
        SetHudPart(WelcomeTip, visible, -slide, reduced, animate);
        UpdateStageCursor(vm);
    }

    private void SetHudPart(Control part, bool visible, double hiddenOffsetY, bool reducedMotion, bool animate)
    {
        if (animate)
        {
            // One transition set per part, so a reversal mid-fade starts from the current value.
            if (!_hudMotion.TryGetValue(part, out var motion))
            {
                motion = new HudPartMotion(
                    new DoubleTransition { Property = OpacityProperty },
                    new TransformOperationsTransition { Property = RenderTransformProperty });
                part.Transitions = new Transitions { motion.Fade, motion.Slide };
                _hudMotion[part] = motion;
            }

            var duration = visible ? HudMotion.FadeIn(reducedMotion) : HudMotion.FadeOut(reducedMotion);
            var easing = visible ? EnterEasing : ExitEasing;
            motion.Fade.Duration = duration;
            motion.Fade.Easing = easing;
            motion.Slide.Duration = duration;
            motion.Slide.Easing = easing;
        }
        else
        {
            part.Transitions = null;
            _hudMotion.Remove(part);
        }

        part.Opacity = visible ? 1 : 0;
        part.RenderTransform = Translate(0, visible ? 0 : hiddenOffsetY);
        part.IsHitTestVisible = visible;
    }

    private void UpdateStageCursor(StageViewModel vm)
    {
        if (vm.IsFullscreen && !vm.IsHudVisible)
        {
            StageArea.Cursor = _hiddenCursor;
        }
        else
        {
            StageArea.ClearValue(CursorProperty);
        }
    }

    private static void PlayDrawerEntrance(Control panel, double fromX, bool reducedMotion)
    {
        var duration = reducedMotion ? DrawerEnterReducedDuration : DrawerEnterDuration;
        panel.Transitions = null;
        panel.Opacity = 0;
        panel.RenderTransform = Translate(reducedMotion ? 0 : fromX, 0);
        panel.Transitions = new Transitions
        {
            new DoubleTransition { Property = OpacityProperty, Duration = duration, Easing = EnterEasing },
            new TransformOperationsTransition { Property = RenderTransformProperty, Duration = duration, Easing = EnterEasing }
        };
        panel.Opacity = 1;
        panel.RenderTransform = Translate(0, 0);
    }

    private static TransformOperations Translate(double x, double y)
    {
        var builder = TransformOperations.CreateBuilder(1);
        builder.AppendTranslate(x, y);
        return builder.Build();
    }

    // ---------- Layout ----------

    private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        if (DataContext is StageViewModel vm)
        {
            vm.IsCompactDrawerMode = !StudioLayout.ShouldDockSettings(width);
        }

        StyleBrowserPanel.Width = StudioLayout.StyleBrowserWidth(width);
        OverlaySettingsDrawer.Width = StudioLayout.OverlayDrawerWidth(width);
        UpdateVisibleStripCards();
    }

    private void OnTransportDockSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var dockHeight = e.NewSize.Height;
        SyncPopoverHost.Margin = new Thickness(StudioLayout.EdgeMargin, 0, StudioLayout.EdgeMargin, dockHeight + StudioLayout.EdgeMargin + 10);
        var status = StatusLayer.Margin;
        StatusLayer.Margin = new Thickness(status.Left, status.Top, status.Right, dockHeight + (StudioLayout.EdgeMargin * 2));
    }

    /// <summary>Keeps the header, drawers and frost rim clear of the window caption (none in full screen).</summary>
    private void UpdateChromeInsets()
    {
        if (StudioHeader is null)
        {
            return; // Still inside InitializeComponent.
        }

        var fullscreen = WindowState == WindowState.FullScreen;
        var caption = fullscreen ? 0 : Math.Max(ExtendClientAreaTitleBarHeightHint, WindowDecorationMargin.Top);
        var headerTop = fullscreen ? StudioLayout.EdgeMargin : caption + 4;
        var belowHeader = headerTop + StudioLayout.HeaderHeight;

        StudioHeader.Margin = new Thickness(StudioLayout.EdgeMargin, headerTop, StudioLayout.EdgeMargin, 0);
        WelcomeTip.Margin = new Thickness(StudioLayout.EdgeMargin, belowHeader + 12, StudioLayout.EdgeMargin, 0);
        LoadingBar.Margin = new Thickness(0, belowHeader + 6, 0, 0);
        var status = StatusLayer.Margin;
        StatusLayer.Margin = new Thickness(status.Left, belowHeader + 16, status.Right, status.Bottom);

        // Drawers and their scrims start under the caption so the title bar stays draggable.
        var underCaption = new Thickness(0, caption, 0, 0);
        DockedSettingsDrawer.Margin = underCaption;
        OverlaySettingsLayer.Margin = underCaption;
        StyleBrowserLayer.Margin = underCaption;
        WinterRim.CaptionClearance = caption;
    }

    // ---------- Fullscreen ----------

    private void ApplyFullscreenWindowState(bool fullscreen)
    {
        if (fullscreen)
        {
            PauseAllPreviewCards(true);
            _postFullscreenSettleTimer.Stop();
            _stateBeforeFullscreen = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState;
            WindowState = WindowState.FullScreen;
            ExtendClientAreaToDecorationsHint = false;
        }
        else
        {
            WindowState = _stateBeforeFullscreen;
            ExtendClientAreaToDecorationsHint = true;
            _heroHost?.ReleaseGpuResources();
            _postFullscreenSettleTimer.Stop();
            _postFullscreenSettleTimer.Start();
        }

        UpdateChromeInsets();
    }

    private void OnPostFullscreenSettle(object? sender, EventArgs e)
    {
        _postFullscreenSettleTimer.Stop();
        if (!_disposed)
        {
            _heroHost?.RequestWake();
            UpdateVisibleStripCards();
        }
    }

    // ---------- Drawers ----------

    private void OnStyleBrowserScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is StageViewModel vm)
        {
            vm.IsStyleBrowserOpen = false;
            e.Handled = true;
        }
    }

    private void OnDrawerScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is StageViewModel vm)
        {
            vm.IsSettingsDrawerOpen = false;
            e.Handled = true;
        }
    }

    private void OnStyleBrowserOpenChanged(StageViewModel vm)
    {
        if (vm.IsStyleBrowserOpen)
        {
            PlayDrawerEntrance(StyleBrowserPanel, -DrawerEnterOffset, vm.IsMotionReduced);
            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || !vm.IsStyleBrowserOpen)
                {
                    return;
                }

                StyleSearchBox.Focus();
                RefreshPausedCardThumbnails();
                UpdateVisibleStripCards();
            }, DispatcherPriority.Loaded);
            return;
        }

        PauseAllPreviewCards(true);
        if (FocusManager?.GetFocusedElement() is null || IsFocusWithin(StyleBrowserLayer))
        {
            StylesButton.Focus();
        }
    }

    private void OnSettingsDrawerOpenChanged(StageViewModel vm)
    {
        if (vm.IsSettingsDrawerOpen)
        {
            if (vm.IsCompactDrawerMode)
            {
                PlayDrawerEntrance(OverlaySettingsDrawer, DrawerEnterOffset, vm.IsMotionReduced);
            }

            return;
        }

        if (FocusManager?.GetFocusedElement() is null || IsFocusWithin(OverlaySettingsLayer) || IsFocusWithin(DockedSettingsDrawer))
        {
            SettingsToggleBtn.Focus();
        }
    }

    private async Task<string?> PickLrcFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Load synced lyrics (.lrc)",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Synced lyrics (.lrc)") { Patterns = ["*.lrc"] }]
        }).ConfigureAwait(true);

        string? path = null;
        foreach (var file in files)
        {
            path ??= file.TryGetLocalPath();
            file.Dispose();
        }

        return path;
    }

    // ---------- Style browser thumbnails ----------

    private void OnThumbHostLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not ContentControl slot || slot.Tag is not OverlayStyleId styleId)
        {
            return;
        }

        var host = GetOrCreateCardHost(styleId);
        if (host is null)
        {
            return;
        }

        if (host.Parent is ContentControl prevParent && !ReferenceEquals(prevParent, slot))
        {
            prevParent.Content = null;
        }

        slot.Content = host;
        Dispatcher.UIThread.Post(UpdateVisibleStripCards, DispatcherPriority.Background);
    }

    private void OnThumbHostUnloaded(object? sender, RoutedEventArgs e)
    {
        if (sender is ContentControl slot && slot.Content is StageCardCanvasHost host)
        {
            host.IsCardPaused = true;
            slot.Content = null;
        }
    }

    private void OnCardPinClicked(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Control ctrl && ctrl.Tag is OverlayStyleId styleId && DataContext is StageViewModel vm)
        {
            vm.TogglePinStyleCommand.Execute(styleId);
        }
    }

    private void OnCardPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is Control { DataContext: StyleCardViewModel card })
        {
            card.IsHovered = true;
            if (_cardHosts.TryGetValue(card.StyleId, out var host) &&
                DataContext is StageViewModel vm &&
                !vm.EffectivePreviewsPaused &&
                !vm.IsFullscreen &&
                IsVisible)
            {
                host.IsCardPaused = false;
                host.TargetMaxFps = 45;
            }
        }
    }

    private void OnCardPointerExited(object? sender, PointerEventArgs e)
    {
        if (sender is Control { DataContext: StyleCardViewModel card })
        {
            card.IsHovered = false;
            if (_cardHosts.TryGetValue(card.StyleId, out var host))
            {
                var keepLive = card.IsActive &&
                               DataContext is StageViewModel vm &&
                               vm.IsStyleBrowserOpen &&
                               !vm.EffectivePreviewsPaused &&
                               !vm.IsFullscreen &&
                               IsVisible;
                host.TargetMaxFps = keepLive ? 24 : 0;
                host.IsCardPaused = !keepLive;
                if (!keepLive)
                {
                    host.RenderOnceWhenPaused();
                }
            }
        }
    }

    private void OnFilteredStyleCardsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        Dispatcher.UIThread.Post(UpdateVisibleStripCards, DispatcherPriority.Background);

    private StageCardCanvasHost? GetOrCreateCardHost(OverlayStyleId styleId)
    {
        if (DataContext is not StageViewModel vm || _fonts is null || _shaders is null || _telemetry is null || _rendererFactory is null)
        {
            return null;
        }

        if (!_cardHosts.TryGetValue(styleId, out var host))
        {
            var meta = StyleCatalog.GetMetadata(styleId);
            var isFocused = vm.ActiveStyle == styleId;
            host = new StageCardCanvasHost(vm.Runtime, _fonts, _shaders, _telemetry, _rendererFactory)
            {
                SurfaceMode = StageRenderSurfaceMode.GalleryCard,
                StyleOverride = styleId,
                PreviewPhaseSeconds = meta.PreviewPhaseSeconds,
                IsCardPaused = !isFocused,
                TargetMaxFps = isFocused ? 24 : 0
            };
            _cardHosts[styleId] = host;
            if (!isFocused)
            {
                host.RenderOnceWhenPaused();
            }
        }

        return host;
    }

    private void UpdateVisibleStripCards()
    {
        if (_disposed || DataContext is not StageViewModel vm || StyleBrowserScroller is null)
        {
            return;
        }

        var pauseAll = !vm.IsStyleBrowserOpen || vm.EffectivePreviewsPaused || vm.IsFullscreen || !IsVisible ||
                       WindowState == WindowState.Minimized;
        if (pauseAll)
        {
            PauseAllPreviewCards(true);
            return;
        }

        var viewportHeight = StyleBrowserScroller.Viewport.Height > 1 ? StyleBrowserScroller.Viewport.Height : StyleBrowserScroller.Bounds.Height;
        foreach (var card in vm.FilteredStyleCards)
        {
            if (!_cardHosts.TryGetValue(card.StyleId, out var host))
            {
                continue;
            }

            var inViewport = true;
            if (host.Bounds.Height > 1.0 && host.TranslatePoint(new Point(0, 0), StyleBrowserScroller) is { } topLeft)
            {
                var bottom = topLeft.Y + host.Bounds.Height;
                inViewport = bottom >= -120.0 && topLeft.Y <= viewportHeight + 120.0;
            }

            // Animate only the active or hovered card in view; the rest hold one crisp frame.
            var animateLive = inViewport && (card.IsHovered || card.IsActive);
            var wasLive = !host.IsCardPaused;
            host.IsCardPaused = !animateLive;
            host.TargetMaxFps = animateLive ? (card.IsHovered ? 45 : 24) : 0;

            if (inViewport && !animateLive && wasLive)
            {
                host.RenderOnceWhenPaused();
            }
        }
    }

    private void RefreshPausedCardThumbnails()
    {
        if (DataContext is not StageViewModel vm || !vm.IsStyleBrowserOpen || vm.IsFullscreen || !IsVisible)
        {
            return;
        }

        foreach (var host in _cardHosts.Values)
        {
            if (host.IsCardPaused)
            {
                host.RenderOnceWhenPaused();
            }
        }
    }

    private void PauseAllPreviewCards(bool paused)
    {
        foreach (var host in _cardHosts.Values)
        {
            host.IsCardPaused = paused;
        }
    }

    // ---------- View model ----------

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed || sender is not StageViewModel vm)
        {
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(StageViewModel.IsFullscreen):
                ApplyFullscreenWindowState(vm.IsFullscreen);
                ApplyHudVisibility(animate: false);
                break;
            case nameof(StageViewModel.IsHudVisible):
                ApplyHudVisibility(animate: true);
                break;
            case nameof(StageViewModel.IsMotionReduced):
                ApplyHudVisibility(animate: false);
                break;
            case nameof(StageViewModel.TransportPositionSeconds):
            case nameof(StageViewModel.IsScrubbing):
                SyncScrubberFromViewModel(vm);
                break;
            case nameof(StageViewModel.IsStyleBrowserOpen):
                OnStyleBrowserOpenChanged(vm);
                break;
            case nameof(StageViewModel.IsSettingsDrawerOpen):
                OnSettingsDrawerOpenChanged(vm);
                break;
            case nameof(StageViewModel.IsHolidayTheme):
                ApplyWinterSkin(vm);
                break;
            case nameof(StageViewModel.EffectivePreviewsPaused):
            case nameof(StageViewModel.ActiveStyle):
                _heroHost?.RequestWake();
                UpdateVisibleStripCards();
                break;
            case nameof(StageViewModel.IsLoadingLyrics):
            case nameof(StageViewModel.LyricsVisible):
            case nameof(StageViewModel.MediaHealth):
                WakeStageCanvas();
                break;
            case nameof(StageViewModel.AudioVisualizerMode):
            case nameof(StageViewModel.EdgeGlowMode):
            case nameof(StageViewModel.IsDemoMode):
            case nameof(StageViewModel.AlbumArtBitmap):
            case nameof(StageViewModel.MediaTrackTitle):
                WakeStageCanvas();
                RefreshPausedCardThumbnails();
                break;
            case nameof(StageViewModel.ActivePaletteColor1):
            case nameof(StageViewModel.ActivePaletteColor2):
            case nameof(StageViewModel.ActivePaletteColor3):
                SyncAlbumEnvironmentTheme(vm, force: false);
                break;
            case nameof(StageViewModel.AutoSyncColors):
            case nameof(StageViewModel.ThemeVariantMode):
                SyncAlbumEnvironmentTheme(vm, force: true);
                break;
        }
    }

    // ---------- Theme: album accents and the winter skin ----------

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        if (DataContext is StageViewModel vm)
        {
            SyncAlbumEnvironmentTheme(vm, force: true);
        }
    }

    private void RegisterAlbumChromeBrushes()
    {
        Resources["LpAccentPrimaryBrush"] = _dynamicAccentPrimaryBrush;
        Resources["LpAccentPrimaryHoverBrush"] = _dynamicAccentPrimaryHoverBrush;
        Resources["LpAccentPrimaryPressedBrush"] = _dynamicAccentPrimaryPressedBrush;
        Resources["LpAccentTextBrush"] = _dynamicAccentTextBrush;
        Resources["LpAccentBorderBrush"] = _dynamicAccentBorderBrush;
        Resources["LpAccentSoftBgBrush"] = _dynamicAccentSoftBgBrush;
        Resources["LpFocusRingBrush"] = _dynamicFocusRingBrush;

        // Fluent sliders, toggle switches and the keyboard focus ring follow the album accent
        // instead of the Windows accent colour.
        Resources["SliderTrackValueFill"] = _dynamicAccentBorderBrush;
        Resources["SliderTrackValueFillPointerOver"] = _dynamicAccentTextBrush;
        Resources["SliderTrackValueFillPressed"] = _dynamicAccentBorderBrush;
        Resources["SliderThumbBackground"] = _dynamicAccentBorderBrush;
        Resources["SliderThumbBackgroundPointerOver"] = _dynamicAccentTextBrush;
        Resources["SliderThumbBackgroundPressed"] = _dynamicAccentBorderBrush;
        Resources["ToggleSwitchFillOn"] = _dynamicAccentPrimaryBrush;
        Resources["ToggleSwitchFillOnPointerOver"] = _dynamicAccentPrimaryHoverBrush;
        Resources["ToggleSwitchFillOnPressed"] = _dynamicAccentPrimaryPressedBrush;
        Resources["ToggleSwitchStrokeOn"] = _dynamicAccentPrimaryBrush;
        Resources["SystemControlFocusVisualPrimaryBrush"] = _dynamicFocusRingBrush;
    }

    private void ApplyWinterSkin(StageViewModel vm)
    {
        if (vm.IsHolidayTheme)
        {
            WinterSkin.Apply(StudioRoot.Resources, this);

            // The focus adorner draws in the window's adorner layer, outside StudioRoot, so it needs the gold here.
            Resources["SystemControlFocusVisualPrimaryBrush"] =
                this.TryFindResource("LpWinterGoldBrush", out var gold) && gold is not null ? gold : _dynamicFocusRingBrush;
        }
        else
        {
            WinterSkin.Remove(StudioRoot.Resources);
            Resources["SystemControlFocusVisualPrimaryBrush"] = _dynamicFocusRingBrush;
        }
    }

    private void SyncAlbumEnvironmentTheme(StageViewModel vm, bool force)
    {
        var isLight = ActualThemeVariant == ThemeVariant.Light;
        var c1 = vm.ActivePaletteColor1;
        var c2 = vm.ActivePaletteColor2;
        var c3 = vm.ActivePaletteColor3;

        if (!force &&
            _hasAppliedAlbumChrome &&
            _lastAppliedIsLight == isLight &&
            (ColorDelta(c1, _lastAppliedAccent1) +
             ColorDelta(c2, _lastAppliedAccent2) +
             ColorDelta(c3, _lastAppliedAccent3)) < 6)
        {
            return;
        }

        _hasAppliedAlbumChrome = true;
        _lastAppliedIsLight = isLight;
        _lastAppliedAccent1 = c1;
        _lastAppliedAccent2 = c2;
        _lastAppliedAccent3 = c3;

        var dynamicColors = AlbumEnvironmentPalette.ComputeDynamicAccentColors(c1, c2, c3, isLight);
        _dynamicAccentPrimaryBrush.Color = dynamicColors.Primary;
        _dynamicAccentPrimaryHoverBrush.Color = dynamicColors.PrimaryHover;
        _dynamicAccentPrimaryPressedBrush.Color = dynamicColors.PrimaryPressed;
        _dynamicAccentTextBrush.Color = dynamicColors.Text;
        _dynamicAccentBorderBrush.Color = dynamicColors.Border;
        _dynamicAccentSoftBgBrush.Color = dynamicColors.SoftBg;
        _dynamicFocusRingBrush.Color = dynamicColors.FocusRing;
    }

    private static int ColorDelta(Color a, Color b) =>
        Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    private static string FormatKeyGesture(Key key, KeyModifiers mods)
    {
        var parts = new List<string>(4);
        if ((mods & KeyModifiers.Control) != 0) parts.Add("Ctrl");
        if ((mods & KeyModifiers.Shift) != 0) parts.Add("Shift");
        if ((mods & KeyModifiers.Alt) != 0) parts.Add("Alt");

        var keyName = key switch
        {
            >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
            Key.OemOpenBrackets => "[",
            Key.OemCloseBrackets => "]",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.OemMinus => "-",
            Key.OemPlus => "+",
            Key.OemSemicolon => ";",
            Key.OemQuestion => "/",
            Key.OemPipe => "\\",
            _ => key.ToString()
        };
        parts.Add(keyName);
        return string.Join('+', parts);
    }

    /// <summary>The fade and slide transitions of one HUD part; durations and easing change per direction.</summary>
    private readonly record struct HudPartMotion(DoubleTransition Fade, TransformOperationsTransition Slide);
}
