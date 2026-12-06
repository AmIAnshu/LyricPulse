using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using LyricPulse.Core.Models;

namespace LyricPulse.App.Platform;

/// <summary>
/// The desktop overlay's hover pill, built in code because the overlay window has no XAML: one
/// "Unlock controls" button while click-through is locked, or the quick-action toolbar once unlocked.
/// Fixed ink colours (not the Studio theme) keep it legible over any wallpaper or app beneath the lyrics.
/// </summary>
internal sealed class OverlayHoverBar : Border
{
    /// <summary>Near-opaque ink fill: the white text on it stays above 15:1 whatever is underneath.</summary>
    internal static readonly ImmutableSolidColorBrush InkBrush = new(Color.FromArgb(0xEB, 0x0E, 0x12, 0x18));

    /// <summary>Hairline rim that separates the pill from dark wallpapers.</summary>
    internal static readonly ImmutableSolidColorBrush RimBrush = new(Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF));

    /// <summary>Label and icon colour.</summary>
    internal static readonly ImmutableSolidColorBrush TextBrush = new(Color.FromRgb(0xF5, 0xF7, 0xFA));

    private static readonly ImmutableSolidColorBrush HoverBrush = new(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
    private static readonly ImmutableSolidColorBrush PressedBrush = new(Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF));
    private static readonly TimeSpan FadeInDuration = TimeSpan.FromMilliseconds(160);
    private static readonly TimeSpan FadeOutDuration = TimeSpan.FromMilliseconds(120);

    private readonly DoubleTransition _fade = new() { Property = OpacityProperty, Duration = FadeInDuration };
    private OverlayHoverPhase _phase;

    public OverlayHoverBar()
    {
        Background = InkBrush;
        BorderBrush = RimBrush;
        BorderThickness = new Thickness(1);
        Padding = new Thickness(4, 2);
        BoxShadow = BoxShadows.Parse("0 8 24 0 #59000000");
        Opacity = 0;
        IsHitTestVisible = false;
        Transitions = new Transitions { _fade };

        // Fluent's button states read these keys; scoping them to the pill leaves every other button untouched.
        Resources["ButtonBackground"] = Brushes.Transparent;
        Resources["ButtonBackgroundPointerOver"] = HoverBrush;
        Resources["ButtonBackgroundPressed"] = PressedBrush;
        Resources["ButtonForeground"] = TextBrush;
        Resources["ButtonForegroundPointerOver"] = TextBrush;
        Resources["ButtonForegroundPressed"] = TextBrush;
        Resources["ButtonBorderBrush"] = Brushes.Transparent;
        Resources["ButtonBorderBrushPointerOver"] = Brushes.Transparent;
        Resources["ButtonBorderBrushPressed"] = Brushes.Transparent;
    }

    /// <summary>Raised with the hotkey action a button stands for, so clicks and shortcuts share one code path.</summary>
    public event EventHandler<HotkeyAction>? ActionInvoked;

    /// <summary>Swaps the content for a new phase and fades in or out. Returns true when the phase changed.</summary>
    public bool ShowPhase(OverlayHoverPhase phase, bool reducedMotion)
    {
        if (phase == _phase)
        {
            return false;
        }

        var wasHidden = _phase == OverlayHoverPhase.Hidden;
        _phase = phase;

        if (phase == OverlayHoverPhase.Hidden)
        {
            SetFade(FadeOutDuration, new CubicEaseIn(), reducedMotion);
            Opacity = 0;
            IsHitTestVisible = false;
            return true;
        }

        Child = phase == OverlayHoverPhase.UnlockPeek ? BuildPeek() : BuildToolbar();
        IsHitTestVisible = true;
        if (wasHidden)
        {
            SetFade(FadeInDuration, new CubicEaseOut(), reducedMotion);
            Opacity = 1;
        }

        return true;
    }

    private void SetFade(TimeSpan duration, Easing easing, bool reducedMotion)
    {
        _fade.Duration = reducedMotion ? TimeSpan.Zero : duration;
        _fade.Easing = easing;
    }

    private StackPanel BuildPeek() => Row(
        MakeButton("Unlock controls", "LpIconLockOpen", HotkeyAction.ToggleClickThroughLock, "Unlock overlay controls"));

    private StackPanel BuildToolbar() => Row(
        MakeButton("Lock", "LpIconLockClosed", HotkeyAction.ToggleClickThroughLock, "Lock click-through"),
        MakeButton("−0.5 s", iconKey: null, HotkeyAction.OffsetEarlier, "Show lyrics 0.5 seconds earlier"),
        MakeButton("+0.5 s", iconKey: null, HotkeyAction.OffsetLater, "Show lyrics 0.5 seconds later"),
        MakeButton("Style", "LpIconStyles", HotkeyAction.CyclePinnedStyles, "Next pinned style"),
        MakeButton("Studio", "LpIconDesktopRegular", HotkeyAction.OpenGallery, "Open the Studio"),
        MakeButton("Hide", "LpIconEyeOffFilled", HotkeyAction.ToggleLyrics, "Hide lyrics"));

    private static StackPanel Row(params Control[] buttons)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        row.Children.AddRange(buttons);
        return row;
    }

    private Button MakeButton(string label, string? iconKey, HotkeyAction action, string accessibleName)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (iconKey is not null &&
            Application.Current is { } app &&
            app.TryGetResource(iconKey, null, out var resource) &&
            resource is Geometry geometry)
        {
            content.Children.Add(new PathIcon { Data = geometry, Width = 16, Height = 16, Foreground = TextBrush });
        }

        content.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = TextBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var button = new Button
        {
            Content = content,
            Padding = new Thickness(9, 5),
            MinHeight = 32,
            CornerRadius = new CornerRadius(16),
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false,
        };
        AutomationProperties.SetName(button, accessibleName);
        button.Click += (_, _) => ActionInvoked?.Invoke(this, action);
        return button;
    }
}
