using System.Globalization;
using System.Windows.Input;
using LyricPulse.Core.Lyrics;
using LyricPulse.Core.Models;
using LyricPulse.Core.Runtime;
using Microsoft.Extensions.Logging;

namespace LyricPulse.UI.ViewModels;

/// <summary>
/// Studio revamp state: auto-fading HUD, media transport + scrubber, style browser drawer, tabbed settings drawer,
/// quick popovers, stage status cards, first-run tip, festive mode and the desktop click-through lock.
/// </summary>
public sealed partial class StageViewModel
{
    private static readonly TimeSpan SeekHoldWindow = TimeSpan.FromMilliseconds(900);

    private HudIdleController _hud = null!;
    private bool _isHudVisible = true;
    private bool _isPointerOverHud;
    private bool _isHudFocusWithin;

    private double _transportPosition;
    private double _transportDuration;
    private bool _isScrubbing;
    private bool _applyingTransportSample;
    private double? _pendingSeekTarget;
    private DateTimeOffset _pendingSeekUntil;

    private StudioPopoverKind _activePopover;
    private bool _isStyleBrowserOpen;
    private string _styleSearchText = string.Empty;
    private StudioSettingsTab _selectedSettingsTab = StudioSettingsTab.StyleAndStage;
    private bool _welcomeDismissedLocally;
    private string _statusFeedbackText = string.Empty;

    // ---------- Commands ----------

    public ICommand TogglePopoverCommand { get; private set; } = null!;
    public ICommand ToggleStyleBrowserCommand { get; private set; } = null!;
    public ICommand CloseStyleBrowserCommand { get; private set; } = null!;
    public ICommand ClearStyleSearchCommand { get; private set; } = null!;
    public ICommand SelectSettingsTabCommand { get; private set; } = null!;
    public ICommand OpenSettingsTabCommand { get; private set; } = null!;
    public ICommand DismissWelcomeTipCommand { get; private set; } = null!;
    public ICommand SelectFestiveModeCommand { get; private set; } = null!;
    public ICommand ToggleClickThroughLockCommand { get; private set; } = null!;
    public ICommand LoadLocalLrcCommand { get; private set; } = null!;

    /// <summary>Set by the Studio window: opens a file picker and returns the chosen .lrc path, or null.</summary>
    public Func<Task<string?>>? LrcFilePicker { get; set; }

    private void InitializeStudio()
    {
        _hud = new HudIdleController(_clock);

        TogglePopoverCommand = new RelayCommand(p =>
        {
            if (TryParseEnum<StudioPopoverKind>(p, out var kind) && kind != StudioPopoverKind.None)
            {
                ActivePopover = ActivePopover == kind ? StudioPopoverKind.None : kind;
            }
        });
        ToggleStyleBrowserCommand = new RelayCommand(() => IsStyleBrowserOpen = !IsStyleBrowserOpen);
        CloseStyleBrowserCommand = new RelayCommand(() => IsStyleBrowserOpen = false);
        ClearStyleSearchCommand = new RelayCommand(() => StyleSearchText = string.Empty);
        SelectSettingsTabCommand = new RelayCommand(p =>
        {
            if (TryParseEnum<StudioSettingsTab>(p, out var tab))
            {
                SelectedSettingsTab = tab;
            }
        });
        OpenSettingsTabCommand = new RelayCommand(p =>
        {
            if (TryParseEnum<StudioSettingsTab>(p, out var tab))
            {
                SelectedSettingsTab = tab;
            }

            ActivePopover = StudioPopoverKind.None;
            IsSettingsDrawerOpen = true;
        });
        DismissWelcomeTipCommand = new RelayCommand(() =>
        {
            _welcomeDismissedLocally = true;
            RaiseWelcomeTipChanged();
            _ = SafeRunAsync(() => _runtime.UpdateSettingsAsync(s => s with { HasSeenWelcomeTip = true }));
        });
        SelectFestiveModeCommand = new RelayCommand(p =>
        {
            if (TryParseEnum<FestiveThemeMode>(p, out var mode))
            {
                FestiveThemeMode = mode;
            }
        });
        ToggleClickThroughLockCommand = new RelayCommand(() =>
            _ = SafeRunAsync(() => _runtime.UpdateSettingsAsync(s => s with { OverlayClickThroughLocked = !s.OverlayClickThroughLocked })));
        LoadLocalLrcCommand = new RelayCommand(() => _ = LoadLocalLrcAsync());
    }

    // ---------- HUD ----------

    public bool IsHudVisible
    {
        get => _isHudVisible;
        private set
        {
            if (SetProperty(ref _isHudVisible, value))
            {
                OnPropertyChanged(nameof(HudOpacity));
            }
        }
    }

    public double HudOpacity => IsHudVisible ? 1.0 : 0.0;

    public bool IsPointerOverHud
    {
        get => _isPointerOverHud;
        set
        {
            if (SetProperty(ref _isPointerOverHud, value))
            {
                OnHudPinChanged();
            }
        }
    }

    public bool IsHudFocusWithin
    {
        get => _isHudFocusWithin;
        set
        {
            if (SetProperty(ref _isHudFocusWithin, value))
            {
                OnHudPinChanged();
            }
        }
    }

    public bool IsHudPinned =>
        IsSettingsDrawerOpen || IsStyleBrowserOpen || IsAnyPopoverOpen || IsPointerOverHud || IsHudFocusWithin ||
        ShowWelcomeTip || ShowStatusCard || IsScrubbing;

    /// <summary>App setting or Windows "Show animations" off.</summary>
    public bool IsMotionReduced => _snapshot.IsEffectiveReducedMotion;

    /// <summary>Pointer moved or a key was pressed in the Studio window.</summary>
    public void NotifyHudActivity()
    {
        _hud.RegisterActivity();
        EvaluateHud();
    }

    /// <summary>Periodic re-evaluation (the Studio window ticks this a few times per second).</summary>
    public void TickHud() => EvaluateHud();

    private void OnHudPinChanged()
    {
        // Releasing a pin counts as activity so the HUD never vanishes the instant a drawer closes.
        _hud.RegisterActivity();
        EvaluateHud();
    }

    private void EvaluateHud() => IsHudVisible = _hud.ShouldShow(_snapshot.IsPlaying, IsHudPinned, IsFullscreen);

    // ---------- Transport ----------

    public double TransportPositionSeconds
    {
        get => _transportPosition;
        set
        {
            var max = _transportDuration > 0 ? _transportDuration : Math.Max(0, value);
            var clamped = double.IsFinite(value) ? Math.Clamp(value, 0, max) : 0;
            if (!SetProperty(ref _transportPosition, clamped))
            {
                return;
            }

            OnPropertyChanged(nameof(TransportElapsedText));
            if (_applyingTransportSample || IsScrubbing)
            {
                return;
            }

            // Keyboard steps on the focused scrubber: seek straight away.
            _ = SeekToSecondsAsync(clamped);
        }
    }

    public double TransportDurationSeconds => _transportDuration;

    /// <summary>Slider maximum; never zero so an unknown duration still renders an empty track.</summary>
    public double TransportSliderMaximum => Math.Max(1, _transportDuration);

    public string TransportElapsedText => TransportFormatter.Format(TimeSpan.FromSeconds(_transportPosition));

    public string TransportDurationText => _transportDuration > 0
        ? TransportFormatter.Format(TimeSpan.FromSeconds(_transportDuration))
        : "–:––";

    public bool CanSeek => _transportDuration > 0 && (_snapshot.IsDemoMode || _snapshot.Track is { IsValid: true });

    public bool IsScrubbing
    {
        get => _isScrubbing;
        private set
        {
            if (SetProperty(ref _isScrubbing, value))
            {
                OnHudPinChanged();
            }
        }
    }

    /// <summary>Samples the runtime clock (the Studio window calls this ~5 times per second while visible).</summary>
    public void RefreshTransport() => ApplyTransportSample(_runtime.SampleFrame());

    public void BeginScrub()
    {
        if (CanSeek)
        {
            IsScrubbing = true;
        }
    }

    public Task CommitScrubAsync()
    {
        if (!IsScrubbing)
        {
            return Task.CompletedTask;
        }

        IsScrubbing = false;
        return SeekToSecondsAsync(_transportPosition);
    }

    /// <summary>Ends a press on the scrubber that never moved the thumb: no seek, so playback does not skip back.</summary>
    public void CancelScrub()
    {
        if (!IsScrubbing)
        {
            return;
        }

        IsScrubbing = false;
        RefreshTransport();
    }

    public async Task SeekToSecondsAsync(double seconds)
    {
        if (!CanSeek || !double.IsFinite(seconds))
        {
            return;
        }

        var target = Math.Clamp(seconds, 0, _transportDuration);
        _pendingSeekTarget = target;
        _pendingSeekUntil = _clock.GetUtcNow() + SeekHoldWindow;
        try
        {
            await _runtime.SeekAsync(TimeSpan.FromSeconds(target)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // Shutdown race.
        }
        catch (Exception ex)
        {
            LogStudioOperationError(_logger, ex);
        }
    }

    private void ApplyTransportSample(OverlayPlaybackSnapshot sample)
    {
        var duration = sample.Track is { } t && t.Duration > TimeSpan.Zero
            ? t.Duration.TotalSeconds
            : sample.IsDemoMode ? DemoSongProvider.LoopDuration.TotalSeconds : 0;
        var raw = Math.Max(0, sample.RawPosition.TotalSeconds);

        _applyingTransportSample = true;
        try
        {
            if (Math.Abs(duration - _transportDuration) > 0.01)
            {
                _transportDuration = duration;
                OnPropertyChanged(nameof(TransportDurationSeconds));
                OnPropertyChanged(nameof(TransportSliderMaximum));
                OnPropertyChanged(nameof(TransportDurationText));
                OnPropertyChanged(nameof(CanSeek));
            }

            if (IsScrubbing)
            {
                return;
            }

            // Hold the thumb on a fresh seek target until the player reports a nearby position.
            if (_pendingSeekTarget is { } target)
            {
                if (Math.Abs(raw - target) <= 1.5 || _clock.GetUtcNow() >= _pendingSeekUntil)
                {
                    _pendingSeekTarget = null;
                }
                else
                {
                    return;
                }
            }

            TransportPositionSeconds = duration > 0 ? Math.Min(raw, duration) : raw;
        }
        finally
        {
            _applyingTransportSample = false;
        }
    }

    /// <summary>
    /// Whether the dock shows Pause (true) or Play. Unlike <see cref="IsPlaying"/>, an idle Studio with no player
    /// reads as paused, so the button always offers the action that will happen.
    /// </summary>
    public bool IsTransportPlaying => _snapshot.IsPlaying;

    public string PlayPauseLabel => IsTransportPlaying ? "Pause" : "Play";

    public string MediaArtistText => _snapshot.IsDemoMode
        ? "LyricPulse Studio"
        : _snapshot.Track is { IsValid: true } t ? t.RawArtist : "Play music in any app";

    /// <summary>Active player source for the header status chip.</summary>
    public string PlayerSourceText
    {
        get
        {
            if (_snapshot.IsDemoMode)
            {
                return "Demo song";
            }

            if (_snapshot.Track is not { IsValid: true })
            {
                return "No player";
            }

            return PlayerDisplayName(_snapshot.PlayerKind);
        }
    }

    private static string PlayerDisplayName(MediaPlayerKind kind) => kind switch
    {
        MediaPlayerKind.Spotify => "Spotify",
        MediaPlayerKind.AppleMusic => "Apple Music",
        MediaPlayerKind.DedicatedAudioPlayer => "Audio player",
        MediaPlayerKind.BrowserOrGeneric => "Browser",
        _ => "Windows media"
    };

    // ---------- Quick popovers ----------

    public StudioPopoverKind ActivePopover
    {
        get => _activePopover;
        set
        {
            if (SetProperty(ref _activePopover, value))
            {
                OnPropertyChanged(nameof(IsAnyPopoverOpen));
                OnPropertyChanged(nameof(IsSyncPopoverOpen));
                OnHudPinChanged();
            }
        }
    }

    public bool IsAnyPopoverOpen => ActivePopover != StudioPopoverKind.None;
    public bool IsSyncPopoverOpen => ActivePopover == StudioPopoverKind.SyncOffset;

    // ---------- Style browser ----------

    public bool IsStyleBrowserOpen
    {
        get => _isStyleBrowserOpen;
        set
        {
            if (!SetProperty(ref _isStyleBrowserOpen, value))
            {
                return;
            }

            if (value)
            {
                IsSettingsDrawerOpen = false;
                ActivePopover = StudioPopoverKind.None;
            }

            OnHudPinChanged();
        }
    }

    public string StyleSearchText
    {
        get => _styleSearchText;
        set
        {
            if (SetProperty(ref _styleSearchText, value ?? string.Empty))
            {
                RebuildFilteredStyleCards();
                OnPropertyChanged(nameof(HasStyleSearch));
                RaiseStyleBrowserListChanged();
            }
        }
    }

    public bool HasStyleSearch => !string.IsNullOrWhiteSpace(StyleSearchText);

    public bool IsFilter3D => StyleFilter == "3D Stage";

    public string StyleBrowserEmptyMessage => HasStyleSearch
        ? $"No styles match “{StyleSearchText.Trim()}”."
        : StyleFilter == "Pinned"
            ? EmptyPinnedMessage
            : "No styles in this filter.";

    public string StyleBrowserCountText => FilteredStyleCards.Count == StyleCatalog.All.Length
        ? string.Create(CultureInfo.InvariantCulture, $"{StyleCatalog.All.Length} styles")
        : string.Create(CultureInfo.InvariantCulture, $"{FilteredStyleCards.Count} of {StyleCatalog.All.Length} styles");

    private void RaiseStyleBrowserListChanged()
    {
        OnPropertyChanged(nameof(IsFilterEmpty));
        OnPropertyChanged(nameof(StyleBrowserEmptyMessage));
        OnPropertyChanged(nameof(StyleBrowserCountText));
    }

    // ---------- Settings tabs ----------

    public StudioSettingsTab SelectedSettingsTab
    {
        get => _selectedSettingsTab;
        set
        {
            if (SetProperty(ref _selectedSettingsTab, value))
            {
                OnPropertyChanged(nameof(IsStageTabSelected));
                OnPropertyChanged(nameof(IsOverlayTabSelected));
                OnPropertyChanged(nameof(IsAudioTabSelected));
                OnPropertyChanged(nameof(IsAppearanceTabSelected));
                OnPropertyChanged(nameof(SettingsTabTitle));
            }
        }
    }

    public bool IsStageTabSelected => SelectedSettingsTab == StudioSettingsTab.StyleAndStage;
    public bool IsOverlayTabSelected => SelectedSettingsTab == StudioSettingsTab.OverlayAndDisplay;
    public bool IsAudioTabSelected => SelectedSettingsTab == StudioSettingsTab.AudioAndSync;
    public bool IsAppearanceTabSelected => SelectedSettingsTab == StudioSettingsTab.AppearanceAndHotkeys;

    public string SettingsTabTitle => SelectedSettingsTab switch
    {
        StudioSettingsTab.OverlayAndDisplay => "Overlay & Display",
        StudioSettingsTab.AudioAndSync => "Audio & Sync",
        StudioSettingsTab.AppearanceAndHotkeys => "Appearance & Hotkeys",
        _ => "Style & Stage"
    };

    // ---------- Stage status ----------

    public StageStatusKind StageStatus =>
        StageStatusResolver.Resolve(_snapshot.IsDemoMode, _snapshot.Track is { IsValid: true }, _snapshot.LyricsStatus);

    public bool ShowStatusCard => StageStatus is StageStatusKind.WaitingForPlayer or StageStatusKind.NoSyncedLyrics or StageStatusKind.LyricsError;

    public bool IsInstrumentalBreak => StageStatus == StageStatusKind.Instrumental;

    public string StatusTitle => StageStatus switch
    {
        StageStatusKind.WaitingForPlayer => "Waiting for music",
        StageStatusKind.NoSyncedLyrics => "No synced lyrics for this song",
        StageStatusKind.LyricsError => "Lyrics services didn’t respond",
        StageStatusKind.Instrumental => "Instrumental",
        _ => string.Empty
    };

    public string StatusMessage => StageStatus switch
    {
        StageStatusKind.WaitingForPlayer =>
            "Play a song in Spotify, Apple Music, or any app that shows Windows media controls. LyricPulse picks it up automatically.",
        StageStatusKind.NoSyncedLyrics => _snapshot.Track is { IsValid: true } t
            ? $"“{t.RawTitle}” has no time-synced lyrics online yet. Retry later, or load your own .lrc file."
            : "This song has no time-synced lyrics online yet. Retry later, or load your own .lrc file.",
        StageStatusKind.LyricsError => "Check your internet connection, then retry.",
        StageStatusKind.Instrumental => "No words here. The visuals keep moving with the beat.",
        _ => string.Empty
    };

    public bool ShowStatusDemoAction => StageStatus == StageStatusKind.WaitingForPlayer;
    public bool ShowStatusRetryAction => StageStatus is StageStatusKind.NoSyncedLyrics or StageStatusKind.LyricsError;
    public bool ShowStatusLoadLrcAction => StageStatus == StageStatusKind.NoSyncedLyrics;

    /// <summary>Outcome of the last "Load .lrc file" attempt, shown under the status card buttons.</summary>
    public string StatusFeedbackText
    {
        get => _statusFeedbackText;
        private set
        {
            if (SetProperty(ref _statusFeedbackText, value))
            {
                OnPropertyChanged(nameof(HasStatusFeedback));
            }
        }
    }

    public bool HasStatusFeedback => StatusFeedbackText.Length > 0;

    private async Task LoadLocalLrcAsync()
    {
        var picker = LrcFilePicker;
        if (picker is null)
        {
            return;
        }

        try
        {
            // Stay on the UI thread: the feedback text below is bound to the Studio window.
            var path = await picker().ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            var result = await _runtime.ImportLocalLyricsAsync(path).ConfigureAwait(true);
            StatusFeedbackText = result switch
            {
                LocalLyricsImportResult.Imported => "Loaded your .lrc file.",
                LocalLyricsImportResult.TooLarge => "That file is over 1 MB. Pick a smaller .lrc file.",
                LocalLyricsImportResult.NoSyncedLines => "That file has no timestamps like [01:23.45]. Pick a synced .lrc file.",
                LocalLyricsImportResult.NoTrack => "Play the song first, then load its .lrc file.",
                LocalLyricsImportResult.InvalidFile => "Pick a .lrc lyrics file.",
                _ => "Couldn’t save the file. Check the folder permissions, then retry."
            };
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // Window closing.
        }
        catch (Exception ex)
        {
            LogStudioOperationError(_logger, ex);
        }
    }

    // ---------- First-run tip ----------

    public bool ShowWelcomeTip => !_welcomeDismissedLocally && !_snapshot.Settings.HasSeenWelcomeTip && !IsFullscreen;

    public string WelcomeTipText
    {
        get
        {
            var toggle = GestureFor(HotkeyAction.ToggleLyrics);
            var togglePart = toggle.Length > 0
                ? $"{toggle} shows or hides them"
                : "The tray menu shows or hides them";
            return $"Desktop lyrics let clicks pass through to your apps. {togglePart}; hover them for controls.";
        }
    }

    private void RaiseWelcomeTipChanged()
    {
        OnPropertyChanged(nameof(ShowWelcomeTip));
        OnHudPinChanged();
    }

    // ---------- Festive mode ----------

    public FestiveThemeMode FestiveThemeMode
    {
        get => _snapshot.Settings.FestiveThemeMode;
        set
        {
            if (_snapshot.Settings.FestiveThemeMode != value && Enum.IsDefined(value))
            {
                _ = SafeRunAsync(() => _runtime.UpdateSettingsAsync(s => s with { FestiveThemeMode = value }));
            }
        }
    }

    public bool IsFestiveAuto => FestiveThemeMode == FestiveThemeMode.Auto;
    public bool IsFestiveOn => FestiveThemeMode == FestiveThemeMode.On;
    public bool IsFestiveOff => FestiveThemeMode == FestiveThemeMode.Off;

    public string FestiveModeCaption => FestiveThemeMode switch
    {
        FestiveThemeMode.On => "Always on. Switch back to Auto to follow the season.",
        FestiveThemeMode.Off => "Always off.",
        _ => IsHolidaySeason
            ? "Follows the season, 1 Dec to 6 Jan. On now."
            : "Follows the season, 1 Dec to 6 Jan. Off until then."
    };

    // ---------- Click-through lock ----------

    public bool IsClickThroughLocked => _snapshot.Settings.OverlayClickThroughLocked;

    public string ClickThroughStatusText => IsClickThroughLocked
        ? "Click-through locked"
        : "Unlocked · hover the lyrics for controls";

    public string ClickThroughToolTip
    {
        get
        {
            var gesture = GestureFor(HotkeyAction.ToggleClickThroughLock);
            var action = IsClickThroughLocked
                ? "Desktop lyrics pass every click through. Click to unlock hover controls."
                : "Desktop lyrics show controls on hover. Click to lock click-through.";
            return gesture.Length > 0 ? $"{action} ({gesture})" : action;
        }
    }

    // ---------- Snapshot plumbing ----------

    private void ApplyStudioSnapshot(OverlayPlaybackSnapshot prev, OverlayPlaybackSnapshot snapshot, bool statusChanged)
    {
        var prevSettings = prev.Settings;
        var settings = snapshot.Settings;

        if (statusChanged)
        {
            if (!Equals(prev.Track, snapshot.Track) || prev.IsDemoMode != snapshot.IsDemoMode)
            {
                StatusFeedbackText = string.Empty;
            }

            OnPropertyChanged(nameof(StageStatus));
            OnPropertyChanged(nameof(ShowStatusCard));
            OnPropertyChanged(nameof(IsInstrumentalBreak));
            OnPropertyChanged(nameof(StatusTitle));
            OnPropertyChanged(nameof(StatusMessage));
            OnPropertyChanged(nameof(ShowStatusDemoAction));
            OnPropertyChanged(nameof(ShowStatusRetryAction));
            OnPropertyChanged(nameof(ShowStatusLoadLrcAction));
            OnPropertyChanged(nameof(MediaArtistText));
            OnPropertyChanged(nameof(PlayerSourceText));
            OnPropertyChanged(nameof(CanSeek));
        }

        if (prevSettings.FestiveThemeMode != settings.FestiveThemeMode)
        {
            OnPropertyChanged(nameof(FestiveThemeMode));
            OnPropertyChanged(nameof(IsFestiveAuto));
            OnPropertyChanged(nameof(IsFestiveOn));
            OnPropertyChanged(nameof(IsFestiveOff));
            OnPropertyChanged(nameof(FestiveModeCaption));
        }

        if (prevSettings.OverlayClickThroughLocked != settings.OverlayClickThroughLocked)
        {
            OnPropertyChanged(nameof(IsClickThroughLocked));
            OnPropertyChanged(nameof(ClickThroughStatusText));
            OnPropertyChanged(nameof(ClickThroughToolTip));
        }

        if (prevSettings.HasSeenWelcomeTip != settings.HasSeenWelcomeTip)
        {
            RaiseWelcomeTipChanged();
        }

        if (!ReferenceEquals(prevSettings.GlobalHotkeys, settings.GlobalHotkeys))
        {
            OnPropertyChanged(nameof(WelcomeTipText));
            OnPropertyChanged(nameof(ClickThroughToolTip));
        }

        if (prev.IsEffectiveReducedMotion != snapshot.IsEffectiveReducedMotion)
        {
            OnPropertyChanged(nameof(IsMotionReduced));
        }

        if (prev.IsPlaying != snapshot.IsPlaying)
        {
            OnPropertyChanged(nameof(IsTransportPlaying));
            OnPropertyChanged(nameof(PlayPauseLabel));
        }

        ApplyTransportSample(snapshot);
        EvaluateHud();
    }

    private string GestureFor(HotkeyAction action) =>
        _snapshot.Settings.GlobalHotkeys.TryGetValue(action, out var gesture) ? gesture : string.Empty;

    private static bool TryParseEnum<TEnum>(object? parameter, out TEnum value)
        where TEnum : struct, Enum
    {
        switch (parameter)
        {
            case TEnum typed when Enum.IsDefined(typed):
                value = typed;
                return true;
            case string name when Enum.TryParse(name, ignoreCase: true, out TEnum parsed) && Enum.IsDefined(parsed):
                value = parsed;
                return true;
            default:
                value = default;
                return false;
        }
    }

    private static readonly Action<ILogger, Exception?> LogStudioOperationError =
        LoggerMessage.Define(
            LogLevel.Warning,
            new EventId(3, nameof(SeekToSecondsAsync)),
            "Studio transport or lyrics import operation failed.");
}
