using MemBooster.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;

namespace MemBooster;

// Message boxes, the status line and the Explorer file pickers.
public sealed partial class MainWindow
{
    // Every dialog goes through here: it gets the app's theme, and auto-close knows one is
    // waiting for an answer.
    private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        dialog.RequestedTheme = RootGrid.RequestedTheme;
        _openDialog = dialog;
        NoteInteraction();
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            if (ReferenceEquals(_openDialog, dialog))
            {
                _openDialog = null;
            }

            if (!_dismissedByAutoClose)
            {
                NoteInteraction();
            }
        }
    }

    private async Task<bool> ShowTimedWarningAsync(string title, string message, int seconds)
    {
        var text = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap
        };

        var dialog = new ContentDialog
        {
            Title = title,
            Content = text,
            PrimaryButtonText = $"Wait {seconds}s",
            CloseButtonText = "Cancel",
            IsPrimaryButtonEnabled = false,
            XamlRoot = RootGrid.XamlRoot
        };

        var remaining = seconds;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += (_, _) =>
        {
            remaining--;
            if (remaining <= 0)
            {
                timer.Stop();
                dialog.PrimaryButtonText = "Continue";
                dialog.IsPrimaryButtonEnabled = true;
            }
            else
            {
                dialog.PrimaryButtonText = $"Wait {remaining}s";
            }
        };

        _loggerService.Write($"WinUI timed warning shown: title={title}; delaySeconds={seconds}");
        timer.Start();
        var result = await ShowDialogAsync(dialog);
        timer.Stop();
        _loggerService.Write($"WinUI timed warning result: title={title}; accepted={result == ContentDialogResult.Primary}");
        return result == ContentDialogResult.Primary;
    }

    private async Task<bool> ShowConfirmAsync(string title, string message, string primary, string close)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = primary,
            CloseButtonText = close,
            XamlRoot = RootGrid.XamlRoot
        };

        return await ShowDialogAsync(dialog) == ContentDialogResult.Primary;
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "OK",
            XamlRoot = RootGrid.XamlRoot
        };

        await ShowDialogAsync(dialog);
    }

    private void ShowProgress(string message, double value)
    {
        StatusTextBlock.Text = message;
        OperationProgress.Value = Math.Clamp(value, 0, 100);
        OperationProgress.Visibility = Visibility.Visible;
    }

    private void HideProgress() => OperationProgress.Visibility = Visibility.Collapsed;

    // The pickers are plain Win32 dialogs that run their own modal loop.
    private string? PickPath(Func<IntPtr, string?> dialog)
    {
        try
        {
            _nativeDialogOpen = true;
            return dialog(WindowNative.GetWindowHandle(this));
        }
        finally
        {
            _nativeDialogOpen = false;
            NoteInteraction();
        }
    }

    private static string FormatBytes(long bytes)
    {
        var mb = bytes / 1024d / 1024d;
        return mb >= 1024 ? $"{mb / 1024d:0.0} GB" : $"{mb:0} MB";
    }
}
