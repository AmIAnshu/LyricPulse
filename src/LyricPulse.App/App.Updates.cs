using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using LyricPulse.App.Platform;

namespace LyricPulse.App;

public sealed partial class App
{
    private const int Yes = 6;
    private const uint Information = 0x40;
    private const uint Confirm = 0x124; // Yes/No, question icon, default to No.
    private readonly CancellationTokenSource _updateCancellation = new();
    private bool _updateInProgress;

    internal static string? PendingUpdateInstaller { get; private set; }

    private async Task CheckForUpdatesAsync(bool userRequested)
    {
        if (_disposed || _updateInProgress)
        {
            return;
        }

        _updateInProgress = true;
        var cancellationToken = _updateCancellation.Token;
        try
        {
            var update = await GitHubReleaseUpdater.CheckAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (update is null)
            {
                if (userRequested)
                {
                    ShowUpdateMessage($"LyricPulse {GitHubReleaseUpdater.CurrentVersion} is up to date.", Information);
                }
                return;
            }

            if (update.Installer is not { } installer || !GitHubReleaseUpdater.IsInstalledCopy())
            {
                if (ShowUpdateMessage($"LyricPulse {update.Version} is available. Open its GitHub release to choose a download?", Confirm) == Yes)
                {
                    using var browser = Process.Start(new ProcessStartInfo(update.ReleasePage.AbsoluteUri) { UseShellExecute = true });
                }
                return;
            }

            if (ShowUpdateMessage($"LyricPulse {update.Version} is available. Download and install it now? LyricPulse will close during the update.", Confirm) != Yes ||
                cancellationToken.IsCancellationRequested)
            {
                return;
            }

            var path = await DownloadUpdateAsync(installer, update.Version, cancellationToken);
            if (path is not null && !_disposed && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                PendingUpdateInstaller = path;
                desktop.Shutdown();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The app is closing.
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or
            OperationCanceledException or UnauthorizedAccessException or Win32Exception)
        {
            _logger.LogHostActionError(ex, "Check for or download an update");
            if (!_disposed && (userRequested || ex is InvalidDataException))
            {
                ShowUpdateMessage(ex is InvalidDataException ? ex.Message :
                    "LyricPulse couldn't complete the update. Try Check for updates again, or download the release from GitHub.", Information);
            }
        }
        finally
        {
            _updateInProgress = false;
        }
    }

    private async Task<string?> DownloadUpdateAsync(UpdateInstaller installer, Version version, CancellationToken cancellationToken)
    {
        using var download = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var status = new TextBlock { Text = $"Downloading and verifying LyricPulse {version}…" };
        var progress = new ProgressBar { IsIndeterminate = true };
        AutomationProperties.SetName(progress, "Update download progress");
        var cancel = new Button { Content = "Cancel", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        var dialog = new Window
        {
            Title = "LyricPulse update",
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new StackPanel { Margin = new Thickness(24), Spacing = 16, Children = { status, progress, cancel } }
        };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Closed += (_, _) => download.Cancel();
        if (_stageWindow is { IsVisible: true } owner)
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            dialog.Show(owner);
        }
        else
        {
            dialog.Show();
        }
        cancel.Focus();

        try
        {
            var path = await GitHubReleaseUpdater.DownloadAsync(installer, download.Token);
            if (!download.IsCancellationRequested)
            {
                return path;
            }

            File.Delete(path);
            Directory.Delete(Path.GetDirectoryName(path)!);
            return null;
        }
        catch (OperationCanceledException) when (download.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            // A download only starts after explicit consent, so report failures for startup offers too.
            throw new InvalidDataException("The update could not be downloaded and verified. LyricPulse is still running. Try again from the tray menu.", ex);
        }
        finally
        {
            if (dialog.IsVisible)
            {
                dialog.Close();
            }
        }
    }

    private int ShowUpdateMessage(string text, uint type)
    {
        var owner = _stageWindow is { IsVisible: true } stage ? stage.TryGetPlatformHandle()?.Handle : null;
        return Win32Native.MessageBox(owner ?? 0, text, "LyricPulse updates", type);
    }
}
