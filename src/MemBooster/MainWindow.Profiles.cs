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
        try
        {
            var profile = (resume ? _profileService.TakeHandover() : null) ?? _profileService.LoadLocalProfile();
            _selectedNames.UnionWith(profile.ExecutableNames);
            ApplyProfileGamingMode(profile);
        }
        catch (Exception ex)
        {
            // A damaged file must not stop the app from opening.
            _loggerService.Write($"Saved profile couldn't be read: {ex.Message}");
            StatusTextBlock.Text = "Your saved profile couldn't be read, so nothing is selected.";
        }

        UpdateSelectionSummary();
    }

    private void ApplyProfileGamingMode(ProfileData profile)
    {
        _selectedServiceKeys.Clear();
        _selectedServiceKeys.UnionWith(profile.ServiceNames);
        _autoStopServices = profile.AutoStopServices;
        _highPerformancePower = profile.HighPerformancePower;
    }

    private bool SaveProfile()
    {
        if (_selectedNames.Count == 0)
        {
            StatusTextBlock.Text = "Nothing to save: tick at least one app first.";
            return false;
        }

        _profileService.SaveLocalProfile(_selectedNames, _selectedServiceKeys, _autoStopServices, _highPerformancePower);
        StatusTextBlock.Text = $"Profile saved: {DescribeSelection()}. It loads by itself next time.";
        return true;
    }

    private async void SaveLocalButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SaveProfile();
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Couldn't save the profile", ex.Message);
        }
    }

    private async void CreateShortcutButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedNames.Count == 0)
        {
            StatusTextBlock.Text = "Tick the apps you want closed first, then create the shortcut.";
            return;
        }

        var services = _autoStopServices && _selectedServiceKeys.Count > 0
            ? $" It also stops your {_selectedServiceKeys.Count} saved Gaming Mode service(s)."
            : " To have it stop services too, tick \"Do this after every boost without asking\" on the Gaming Mode step first.";
        if (!await ShowConfirmAsync(
                "One-click boost",
                "This saves your current selection and puts a \"Mem-Booster Boost\" shortcut on your desktop. Opening it closes " +
                $"your {_selectedNames.Count} selected app(s) straight away, without a window and without asking, so save your work before using it.{services}" +
                (GameLauncher.IsUsable(_settings.GamePath) ? $" Then it starts {_settings.GameTitle ?? GameLauncher.DisplayName(_settings.GamePath!)}." : string.Empty),
                "Create shortcut",
                "Cancel"))
        {
            return;
        }

        try
        {
            SaveProfile();
            await QuickBoost.CreateDesktopShortcutAsync();
            StatusTextBlock.Text = "Shortcut \"Mem-Booster Boost\" is on your desktop. It always uses your saved profile.";
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Shortcut failed: {ex}");
            await ShowMessageAsync("Couldn't create the shortcut", ex.Message);
        }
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
