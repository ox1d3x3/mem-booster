using MemBooster.Services;
using MemBooster.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MemBooster;

// The side bar: Boost (the app list or its results), Games, Game Ready and Settings. Every page
// but the first is created the first time it's opened, and all share one host.
public sealed partial class MainWindow
{
    private SettingsView? _settingsView;
    private bool _resultsOpen;
    private string _updateText = "Check now";

    private SettingsView SettingsPage
    {
        get
        {
            if (_settingsView is null)
            {
                _settingsView = new SettingsView();
                _settingsView.OptionsChanged += SaveBoostOptions;
                _settingsView.CommandRequested += async command => await RunSettingsCommandAsync(command);
            }

            return _settingsView;
        }
    }

    private void UpdateSettingsPage() =>
        _settingsView?.Show(_settings, _isDarkTheme, _deviceOptimizationService.HasActiveState(), _updateText);

    private async Task RunSettingsCommandAsync(SettingsCommand command)
    {
        try
        {
            switch (command)
            {
                case SettingsCommand.Services: await OpenGamingModeAsync(); break;
                case SettingsCommand.StartupApps: await OpenStartupAppsAsync(); break;
                case SettingsCommand.DeviceOptimise: await OpenDeviceOptimiseAsync(); break;
                case SettingsCommand.Revert: await RevertDeviceOptimiseAsync(); break;
                case SettingsCommand.Theme: ToggleTheme(); break;
                case SettingsCommand.Updates: await CheckUpdatesAsync(silent: false); break;
                case SettingsCommand.Diagnostics: await CollectDiagnosticsAsync(); break;
                case SettingsCommand.Logs: await OpenLogsAsync(); break;
                case SettingsCommand.GitHub: await OpenGithubAsync(); break;
            }
        }
        catch (Exception ex)
        {
            _loggerService.Write($"{command} failed: {ex}");
            await ShowMessageAsync("That didn't work", ex.Message);
        }

        UpdateSettingsPage();
    }

    private bool ShowingResults =>
        _resultsOpen && ResultsHost.Visibility == Visibility.Visible && ReferenceEquals(ResultsHost.Child, _results);

    private void TickNav(RadioButton open)
    {
        foreach (var item in new[] { NavBoost, NavGames, NavGameReady, NavSettings })
        {
            item.IsChecked = ReferenceEquals(item, open);
        }
    }

    private void ShowResultsPage()
    {
        _resultsOpen = true;
        Results.SetGame(GameName);
        TickNav(NavBoost);
        ShowInHost(Results);
    }

    private void ShowSelectPage()
    {
        _resultsOpen = false;
        TickNav(NavBoost);
        ResultsHost.Visibility = Visibility.Collapsed;
        SelectPage.Visibility = Visibility.Visible;
    }

    private void ShowInHost(UIElement page)
    {
        if (ResultsHost.Visibility == Visibility.Visible && ReferenceEquals(ResultsHost.Child, page))
        {
            return;
        }

        ResultsHost.Child = page;
        SelectPage.Visibility = Visibility.Collapsed;
        ResultsHost.Visibility = Visibility.Visible;
        StoryboardResource("PageStoryboard").Begin();
    }

    // Leaving a boost's results for another page and coming back shows them again; pressing
    // Boost while they're already on screen goes back to the app list.
    private void NavBoost_Click(object sender, RoutedEventArgs e)
    {
        TickNav(NavBoost);
        if (_resultsOpen && (_busyOperation || !ShowingResults))
        {
            ShowInHost(Results);
        }
        else
        {
            ShowSelectPage();
        }
    }

    private void NavGameReady_Click(object sender, RoutedEventArgs e) => OpenGameReady();

    private void ReadyCard_Click(object sender, RoutedEventArgs e) => OpenGameReady();

    private void OpenGameReady()
    {
        TickNav(NavGameReady);
        var first = _gameReady is null;
        if (_checks.Count > 0 && first)
        {
            GameReady.ShowChecks(_checks, _deviceOptimizationService.HasActiveState());
        }

        ShowInHost(GameReady);
        _ = RefreshGameReadyAsync(); // Something may have changed in Windows Settings since.
    }

    private void NavSettings_Click(object sender, RoutedEventArgs e)
    {
        TickNav(NavSettings);
        ShowInHost(SettingsPage);
        UpdateSettingsPage();
    }
}
