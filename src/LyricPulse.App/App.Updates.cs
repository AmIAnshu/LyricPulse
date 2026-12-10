using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using LyricPulse.App.Platform;
using LyricPulse.UI.Views;

namespace LyricPulse.App;

public sealed partial class App
{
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
                    await ShowUpdateMessageAsync("You’re up to date", $"Installed version: {GitHubReleaseUpdater.CurrentVersion}");
                }
                return;
            }

            var versions = $"Installed version: {GitHubReleaseUpdater.CurrentVersion}\nAvailable version: {update.Version}";
            if (update.Installer is not { } installer || !GitHubReleaseUpdater.IsInstalledCopy())
            {
                if (await ShowUpdateMessageAsync("Update available", versions, "Open release page") &&
                    !cancellationToken.IsCancellationRequested)
                {
                    using var browser = Process.Start(new ProcessStartInfo(update.ReleasePage.AbsoluteUri) { UseShellExecute = true });
                }
                return;
            }

            if (!await ShowUpdateMessageAsync("Update available", versions + "\n\nLyricPulse will close during installation.", "Update now") ||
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
                await ShowUpdateMessageAsync("Update could not be completed", ex is InvalidDataException ? ex.Message :
                    "Try checking for updates again, or download the release from GitHub.");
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
        var dialog = new UpdateDialog("Downloading update", $"Downloading and verifying LyricPulse {version}.",
            "Cancel", downloading: true);
        dialog.Closed += (_, _) => download.Cancel();
        if (UpdateDialogOwner is { } owner)
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            dialog.Show(owner);
        }
        else
        {
            dialog.Show();
        }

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

    private Window? UpdateDialogOwner =>
        _stageWindow is { IsVisible: true, WindowState: not WindowState.Minimized } stage ? stage : null;

    private Task<bool> ShowUpdateMessageAsync(string heading, string detail, string? action = null) =>
        new UpdateDialog(heading, detail, action is null ? "Close" : "Later", action)
            .ShowAsync(UpdateDialogOwner);
}
