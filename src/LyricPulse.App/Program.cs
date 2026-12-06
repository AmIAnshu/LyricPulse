using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Skia;
using Avalonia.Threading;
using Avalonia.Win32;
using LyricPulse.App.Platform;
using LyricPulse.App.Tray;
using LyricPulse.Core;
using LyricPulse.Core.Abstractions;
using LyricPulse.Core.Audio;
using LyricPulse.Core.Runtime;
using LyricPulse.Rendering;
using LyricPulse.Rendering.Fonts;
using Microsoft.Extensions.DependencyInjection;

namespace LyricPulse.App;

public static class Program
{
    // 256 MB Skia Ganesh GPU resource cache prevents HiDPI/4K Windows 11 offscreen surface & blur eviction.
    public const long MaxSkiaGpuResourceBytes = 256L * 1024L * 1024L;

    [STAThread]
    public static int Main(string[] args)
    {
#if DEBUG
        if (args.Length >= 2 && string.Equals(args[0], "--export-icon", StringComparison.OrdinalIgnoreCase))
        {
            var outPath = Path.GetFullPath(args[1]);
            if (!outPath.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
            {
                return 2;
            }

            var outDir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(outDir))
            {
                Directory.CreateDirectory(outDir);
            }

            File.WriteAllBytes(outPath, TrayIconFactory.RenderMultiSizeIcoBytes(TrayIconVisualState.Playing, isLightTaskbar: false));
            return 0;
        }
#endif

        var launchOptions = LaunchOptions.Parse(args);
        if (launchOptions.RunSmokeTest)
        {
            var smokeServices = BuildServiceProvider(forHeadlessSmokeTest: true);
            try
            {
                return SmokeTestRunner.RunAsync(smokeServices, launchOptions).GetAwaiter().GetResult();
            }
            finally
            {
                smokeServices.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }

        int exitCode;
        using (var singleInstance = SingleInstanceGuard.TryAcquirePrimaryOrSignalExisting(
                   mutexName: AppChannel.Current.SingleInstanceMutexName,
                   showWindowEventName: AppChannel.Current.ShowWindowEventName,
                   requestDemoMode: launchOptions.StartInDemoMode,
                   startDemoEventName: AppChannel.Current.StartDemoEventName))
        {
            if (singleInstance is null)
            {
                return 0;
            }

            App.ActiveSingleInstanceGuard = singleInstance;
            App.LaunchOptions = launchOptions;

            try
            {
                exitCode = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            }
            finally
            {
                App.ActiveSingleInstanceGuard = null;
            }
        }

        // Inno Setup checks the app's mutex. Release it before opening the installer.
        if (App.PendingUpdateInstaller is { } installer)
        {
            try
            {
                using var setup = Process.Start(new ProcessStartInfo(installer)
                {
                    UseShellExecute = true,
                    Arguments = "/SILENT /SP- /NORESTART /LYRICPULSEUPDATE=1"
                });
            }
            catch (Win32Exception)
            {
                Win32Native.MessageBox(0, "Windows couldn't start the LyricPulse installer. Reopen LyricPulse to try again.",
                    "LyricPulse updates", 0x30);
                return 1;
            }
        }

        return exitCode;
    }

    public static ServiceProvider BuildServiceProvider(bool forHeadlessSmokeTest = false)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IOverlayWindowPlatform, Win32OverlayInterop>();
        services.AddSingleton<IFullscreenDetector, FullscreenAutoHideMonitor>();
        services.AddSingleton<TrayIconFactory>();

        if (!forHeadlessSmokeTest)
        {
            services.AddSingleton<IGlobalHotkeyService>(_ =>
                new GlobalHotkeyManager(action => Dispatcher.UIThread.Post(action)));
            services.AddSingleton<IAudioSpectrumProvider, WasapiLoopbackAudioProvider>();
        }
        else
        {
            services.AddSingleton<IAudioSpectrumProvider, SyntheticAudioSpectrumProvider>();
        }

        services.AddLyricPulseCore();
        services.AddLyricPulseRendering();
        return services.BuildServiceProvider();
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .UseSkia()
            .WithInterFont()
            .ConfigureFonts(fontManager =>
            {
                fontManager.AddFontCollection(new LyricPulseFontCollection());
            })
            .With(CreateWin32PlatformOptions(App.LaunchOptions))
            .With(new SkiaOptions
            {
                MaxGpuResourceSizeBytes = MaxSkiaGpuResourceBytes
            });
#if DEBUG
        builder = builder.LogToTrace();
#endif
        return builder;
    }

    internal static Win32PlatformOptions CreateWin32PlatformOptions(LaunchOptions? launchOptions = null)
    {
        var options = launchOptions ?? new LaunchOptions(StartInDemoMode: false, RunSmokeTest: false);

        IReadOnlyList<Win32RenderingMode> renderingModes = options.ForceSoftwareRendering
            ? [Win32RenderingMode.Software]
            : options.PreferWgl
                ? [Win32RenderingMode.Wgl, Win32RenderingMode.AngleEgl, Win32RenderingMode.Software]
                : [Win32RenderingMode.AngleEgl, Win32RenderingMode.Wgl, Win32RenderingMode.Software];

        // Keep WinUIComposition/DirectComposition ahead of RedirectionSurface even under --software so
        // transparent click-through desktop overlays keep per-pixel alpha instead of becoming opaque curtains.
        IReadOnlyList<Win32CompositionMode> compositionModes = options.PreferDirectComposition
            ? [Win32CompositionMode.DirectComposition, Win32CompositionMode.WinUIComposition, Win32CompositionMode.RedirectionSurface]
            : [Win32CompositionMode.WinUIComposition, Win32CompositionMode.DirectComposition, Win32CompositionMode.RedirectionSurface];

        return new Win32PlatformOptions
        {
            RenderingMode = renderingModes,
            CompositionMode = compositionModes,
            DpiAwareness = Win32DpiAwareness.PerMonitorDpiAware,
            WinUICompositionBackdropCornerRadius = 0f,
            OverlayPopups = false
        };
    }
}
