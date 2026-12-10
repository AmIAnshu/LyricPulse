using Avalonia.Controls;
using Avalonia.Input;

namespace LyricPulse.UI.Views;

public partial class UpdateDialog : Window
{
    public UpdateDialog()
    {
        InitializeComponent();
        DismissButton.Click += (_, _) => Close();
        ActionButton.Click += (_, _) =>
        {
            Accepted = true;
            Close();
        };
        Opened += (_, _) => DismissButton.Focus();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        };
    }

    public UpdateDialog(string heading, string detail, string dismiss, string? action = null, bool downloading = false) : this()
    {
        HeadingText.Text = heading;
        DetailText.Text = detail;
        DismissButton.Content = dismiss;
        ActionButton.Content = action;
        ActionButton.IsVisible = action is not null;
        DownloadProgress.IsVisible = downloading;
    }

    public bool Accepted { get; private set; }

    public async Task<bool> ShowAsync(Window? owner)
    {
        if (owner is not null)
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            await ShowDialog(owner);
        }
        else
        {
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Closed += (_, _) => closed.TrySetResult();
            Show();
            await closed.Task;
        }

        return Accepted;
    }
}
