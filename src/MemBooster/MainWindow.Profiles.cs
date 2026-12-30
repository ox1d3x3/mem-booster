using MemBooster.Services;
using Microsoft.UI.Xaml;

namespace MemBooster;

// Saving, loading and sharing a selection: apps, Gaming Mode services and session options.
public sealed partial class MainWindow
{
    private ProfileData CurrentSelection(string name) => new(name, _selectedNames.ToArray())
    {
        ServiceNames = _selectedServiceKeys.ToArray(),
        AutoStopServices = _autoStopServices,
        HighPerformancePower = _highPerformancePower
    };

    private string DescribeSelection() =>
        $"{_selectedNames.Count} app(s)" +
        (_selectedServiceKeys.Count > 0 ? $" and {_selectedServiceKeys.Count} service(s)" : string.Empty);

    private void LoadStartupSelection(bool resume)
    {
        OpenGame(_game);

        // Ticks that weren't saved yet when the app restarted as administrator.
        if (resume && _profileService.TakeHandover() is { } unsaved)
        {
            ApplyProfileGamingMode(unsaved);
            SetSelection(unsaved.ExecutableNames, "Your selection");
        }
    }

    private void ApplyProfileGamingMode(ProfileData profile)
    {
        _selectedServiceKeys.Clear();
        _selectedServiceKeys.UnionWith(profile.ServiceNames);
        _autoStopServices = profile.AutoStopServices;
        _highPerformancePower = profile.HighPerformancePower;
    }

    private async void ExportXmlButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedNames.Count == 0)
        {
            StatusTextBlock.Text = "Nothing to export: tick at least one app first.";
            return;
        }

        try
        {
            if (PickPath(NativeFileDialogService.ShowSaveXmlProfileDialog) is { Length: > 0 } path)
            {
                _profileService.SaveProfile(path, CurrentSelection("Gaming Boost"));
                StatusTextBlock.Text = $"Exported {DescribeSelection()} to {Path.GetFileName(path)}.";
            }
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Export failed: {ex}");
            await ShowMessageAsync("Export failed", ex.Message);
        }
    }

    private async void LoadXmlButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PickPath(NativeFileDialogService.ShowOpenXmlProfileDialog) is { Length: > 0 } path)
            {
                var profile = _profileService.LoadProfile(path);

                // A shared file may choose services, but never that they're stopped unasked.
                ApplyProfileGamingMode(profile with { AutoStopServices = false });
                SetSelection(profile.ExecutableNames, $"Loaded {Path.GetFileName(path)}");
            }
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Load failed: {ex}");
            await ShowMessageAsync("Couldn't load that profile", ex.Message);
        }
    }
}
