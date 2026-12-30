using MemBooster.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using WinRT.Interop;

namespace MemBooster;

// Settings commands: admin, theme, Device Optimise, updates, diagnostics.
public sealed partial class MainWindow
{
    private void ApplyAdminState()
    {
        RunAsAdminButton.Visibility = _elevated ? Visibility.Collapsed : Visibility.Visible;
        VersionTextBlock.Text = $"v{AppInfo.Version}  \u00B7  {(_elevated ? "Administrator" : "Standard mode")}";
    }

    private async void RunAsAdminButton_Click(object sender, RoutedEventArgs e) => await RelaunchElevatedAsync();

    /// <summary>Restarts as administrator with the current selection, leaving the saved profile alone.</summary>
    private async Task RelaunchElevatedAsync(params string[] extraArguments)
    {
        try
        {
            _profileService.SaveHandover(CurrentSelection("Current selection"));
            var arguments = extraArguments.Prepend(ResumeArgument).ToList();
            if (_game is { } game)
            {
                _gameLibrary.Remember(game);
                arguments.AddRange([QuickBoost.GameArgument, game.Id]);
            }

            if (AdminService.RelaunchAsAdministrator(arguments.ToArray()))
            {
                Close();
            }
        }
        catch (OperationCanceledException)
        {
            StatusTextBlock.Text = "Still in standard mode: the administrator prompt was cancelled.";
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Couldn't restart as administrator", ex.Message);
        }
    }

    private void ApplyTheme(string theme)
    {
        _isDarkTheme = !string.Equals(theme, "Light", StringComparison.OrdinalIgnoreCase);
        var requested = _isDarkTheme ? ElementTheme.Dark : ElementTheme.Light;
        RootBorder.RequestedTheme = requested;
        RootGrid.RequestedTheme = requested;
        ApplyTitleBarTheme();
    }

    private void ToggleTheme()
    {
        var theme = _isDarkTheme ? "Light" : "Dark";
        _profileService.SaveThemePreference(theme);
        _settings = _settings with { Theme = theme };
        ApplyTheme(theme);
    }

    // The accent brushes in App.xaml are repainted in place, so everything using them follows
    // at once: no restart and no reloaded pages.
    private static void ApplyAccent(string id)
    {
        var accent = AccentColor.Find(id);
        foreach (var dark in new[] { true, false })
        {
            if (!Application.Current.Resources.ThemeDictionaries.TryGetValue(dark ? "Dark" : "Light", out var found)
                || found is not ResourceDictionary theme)
            {
                continue;
            }

            foreach (var (key, color) in accent.Brushes(dark))
            {
                if (theme.TryGetValue(key, out var value) && value is SolidColorBrush brush)
                {
                    brush.Color = ToColor(color);
                }
            }
        }
    }

    private static Windows.UI.Color ToColor(uint rgb) =>
        Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private void SetAccent(string id)
    {
        _settings = _profileService.LoadSettings() with { Accent = AccentColor.Find(id).Id };
        _profileService.SaveSettings(_settings);
        ApplyAccent(_settings.Accent);
        RefreshMemory(); // Its bar uses the accent while memory is comfortable.
    }

    // Must match MbWindowBrush in App.xaml: Windows draws the caption buttons itself.
    private void ApplyTitleBarTheme()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        static Windows.UI.Color Rgb(byte r, byte g, byte b) => Windows.UI.Color.FromArgb(255, r, g, b);
        var background = _isDarkTheme ? Rgb(0x14, 0x14, 0x16) : Rgb(0xF4, 0xF4, 0xF6);
        var foreground = _isDarkTheme ? Rgb(0xFF, 0xFF, 0xFF) : Rgb(0x1A, 0x1A, 0x1A);
        var muted = Rgb(0x8A, 0x8A, 0x8A);
        var hover = _isDarkTheme ? Rgb(0x26, 0x26, 0x2B) : Rgb(0xE2, 0xE2, 0xE7);

        var bar = AppWindow.TitleBar;
        bar.BackgroundColor = background;
        bar.InactiveBackgroundColor = background;
        bar.ButtonBackgroundColor = background;
        bar.ButtonInactiveBackgroundColor = background;
        bar.ForegroundColor = foreground;
        bar.ButtonForegroundColor = foreground;
        bar.InactiveForegroundColor = muted;
        bar.ButtonInactiveForegroundColor = muted;
        bar.ButtonHoverBackgroundColor = hover;
        bar.ButtonHoverForegroundColor = foreground;
        bar.ButtonPressedBackgroundColor = hover;
        bar.ButtonPressedForegroundColor = foreground;
    }

    private void PrepareWindow()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarArea);
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "mem-booster.ico");
            if (File.Exists(iconPath))
            {
                AppWindow.SetIcon(iconPath);
            }

            // Sized for the list, never larger than the screen's work area.
            var scale = Math.Max(1d, GetDpiForWindow(WindowNative.GetWindowHandle(this)) / 96d);
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            var width = Math.Min((int)(1200 * scale), area.Width);
            var height = Math.Min((int)(800 * scale), area.Height);
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
                area.X + ((area.Width - width) / 2),
                area.Y + ((area.Height - height) / 2),
                width,
                height));
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Window setup failed: {ex.Message}");
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForWindow(IntPtr window);

    // ── Device Optimise ─────────────────────────────────────────────────────────

    private async Task OpenDeviceOptimiseAsync()
    {
        if (_busyOperation)
        {
            return;
        }

        if (!AdminService.IsCurrentProcessElevated())
        {
            if (await ShowConfirmAsync(
                    "Administrator rights needed",
                    "Device Optimise changes Windows settings, so Mem-Booster has to run as administrator.",
                    "Restart as admin",
                    "Cancel"))
            {
                await RelaunchElevatedAsync();
            }

            return;
        }

        if (!_deviceOptimizationService.IsWindows11OrLater(out var osDescription))
        {
            await ShowMessageAsync("Windows 11 required", $"Device Optimise is focused on Windows 11. Detected: {osDescription}");
            return;
        }

        var options = _deviceOptimizationService.GetAvailableOptions();
        var selectedIds = await ShowDeviceOptionsDialogAsync(options);
        if (selectedIds is null || selectedIds.Count == 0)
        {
            StatusTextBlock.Text = "Device Optimise cancelled.";
            return;
        }

        var accepted = await ShowTimedWarningAsync(
            "Device Optimise Warning",
            "Selected Windows 11 gaming-session settings will be applied. Save work first. Undo on the Game Ready page puts them back.",
            5);

        if (!accepted)
        {
            return;
        }

        _busyOperation = true;
        try
        {
            ShowProgress("Applying Device Optimise...", 20);
            var result = await Task.Run(() => _deviceOptimizationService.Apply(
                selectedIds,
                line => _loggerService.WriteDeviceOptimise(line),
                (message, value) => DispatcherQueue.TryEnqueue(() => ShowProgress(message, value))));

            StatusTextBlock.Text = result.Summary;
            await ShowMessageAsync("Device Optimise", result.Summary);
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Device Optimise failed", ex.Message);
            _loggerService.WriteDeviceOptimise("Apply failed: " + ex);
        }
        finally
        {
            HideProgress();
            _busyOperation = false;
            UpdateSettingsPage();
        }

        await RefreshGameReadyAsync();
    }

    private async Task RevertDeviceOptimiseAsync()
    {
        if (_busyOperation)
        {
            return;
        }

        if (!_deviceOptimizationService.HasActiveState())
        {
            await ShowMessageAsync("Nothing to undo", "Mem-Booster hasn't changed any Windows settings.");
            return;
        }

        if (!_elevated && _deviceOptimizationService.RevertNeedsAdmin())
        {
            if (await ShowConfirmAsync(
                    "Administrator rights needed",
                    "Some of the settings to put back apply to the whole PC, so Mem-Booster has to run as administrator.",
                    "Restart as admin",
                    "Cancel"))
            {
                await RelaunchElevatedAsync();
            }

            return;
        }

        if (!await ShowConfirmAsync(
                "Undo Windows settings?",
                "Every Windows setting Mem-Booster changed goes back to the value it had before. Some need a restart to take effect.",
                "Undo",
                "Cancel"))
        {
            return;
        }

        _busyOperation = true;
        try
        {
            ShowProgress("Reverting Device Optimise...", 30);
            var result = await Task.Run(() => _deviceOptimizationService.Revert(
                line => _loggerService.WriteDeviceOptimise(line),
                (message, value) => DispatcherQueue.TryEnqueue(() => ShowProgress(message, value))));

            StatusTextBlock.Text = result.Summary;
            await ShowMessageAsync("Revert Device Optimise", result.Summary);
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Revert failed", ex.Message);
            _loggerService.WriteDeviceOptimise("Revert failed: " + ex);
        }
        finally
        {
            HideProgress();
            _busyOperation = false;
            UpdateSettingsPage();
        }

        await RefreshGameReadyAsync();
    }

    private async Task<List<string>?> ShowDeviceOptionsDialogAsync(IReadOnlyList<DeviceOptimizationOption> options)
    {
        var checks = new List<CheckBox>();
        var panel = new StackPanel { Spacing = 10, MaxHeight = 560 };

        foreach (var option in options)
        {
            var suffix = option.RequiresRestart ? "  • restart required" : option.Advanced ? "  • advanced" : string.Empty;
            var check = new CheckBox
            {
                Content = $"{option.Name}{suffix}",
                IsChecked = option.DefaultSelected,
                Tag = option.Id
            };

            checks.Add(check);
            panel.Children.Add(check);

            var desc = option.WarningText is not null
                ? $"{option.Description} Warning: {option.WarningText}"
                : option.Description;
            panel.Children.Add(new TextBlock
            {
                Text = desc,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Margin = new Thickness(28, -8, 0, 2)
            });
        }

        var scroller = new ScrollViewer { Content = panel, MaxHeight = 560 };

        var dialog = new ContentDialog
        {
            Title = "Device Optimise",
            Content = scroller,
            PrimaryButtonText = "Continue",
            CloseButtonText = "Cancel",
            XamlRoot = RootGrid.XamlRoot
        };

        var result = await ShowDialogAsync(dialog);
        if (result != ContentDialogResult.Primary)
        {
            return null;
        }

        return checks
            .Where(c => c.IsChecked == true && c.Tag is string)
            .Select(c => (string)c.Tag)
            .ToList();
    }

    // Windows' own page: it shows each app's startup impact and remembers the choice.
    private async Task OpenStartupAppsAsync()
    {
        try
        {
            await Launcher.LaunchUriAsync(new Uri("ms-settings:startupapps"));
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Couldn't open Windows Settings", ex.Message);
        }
    }

    // ── Updates, diagnostics, links ─────────────────────────────────────────────

    // Mem-Booster is opened for a minute at a time, often several times a day. Ask GitHub
    // at most once a day and reuse the answer in between, so most launches never load the
    // network and TLS stack at all.
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(24);

    private async Task CheckUpdatesOnStartupAsync()
    {
        try
        {
            var settings = _profileService.LoadSettings();
            var now = DateTime.UtcNow;
            if (settings.LastUpdateCheckUtc is { } last && last <= now && now - last < UpdateCheckInterval)
            {
                ShowUpdateState(settings.LatestReleaseVersion);
                return;
            }

            await Task.Delay(1500);
            if (!_isClosing)
            {
                await CheckUpdatesAsync(silent: true);
            }
        }
        catch (Exception ex)
        {
            _loggerService.Write($"WinUI startup update check failed: {ex.Message}");
        }
    }

    private void ShowUpdateState(string? latestVersion)
    {
        _updateText = UpdateService.IsNewer(latestVersion, AppInfo.Version)
            ? $"Update to v{latestVersion}..."
            : "Check now";
        UpdateSettingsPage();
    }

    private async Task CheckUpdatesAsync(bool silent)
    {
        try
        {
            var result = await _updateService.CheckLatestAsync(AppInfo.Version);
            if (_isClosing)
            {
                return;
            }

            _profileService.SaveSettings(_profileService.LoadSettings() with
            {
                LastUpdateCheckUtc = DateTime.UtcNow,
                LatestReleaseVersion = result.LatestVersion,
                LatestReleaseUrl = result.ReleaseUrl
            });

            ShowUpdateState(result.LatestVersion);
            _loggerService.Write($"Update check: running v{AppInfo.Version}; latest GitHub release={(string.IsNullOrWhiteSpace(result.LatestVersion) ? "none" : "v" + result.LatestVersion)}");

            if (silent)
            {
                return;
            }

            if (result.IsUpdateAvailable)
            {
                var open = await ShowConfirmAsync(
                    "Update available",
                    $"v{result.LatestVersion} is available. You're running v{AppInfo.Version}.",
                    "Open GitHub",
                    "Close");
                if (open)
                {
                    await Launcher.LaunchUriAsync(new Uri(result.ReleaseUrl));
                }
            }
            else
            {
                var message = string.IsNullOrWhiteSpace(result.LatestVersion)
                    ? $"No GitHub release was found yet. You're running v{AppInfo.Version}."
                    : UpdateService.Compare(result.LatestVersion, AppInfo.Version) < 0
                        ? $"You're running v{AppInfo.Version}, which is newer than the latest GitHub release (v{result.LatestVersion})."
                        : $"You're on the latest version (v{AppInfo.Version}).";
                await ShowMessageAsync("Updates", message);
            }
        }
        catch (Exception ex)
        {
            _loggerService.Write($"WinUI update check failed: {ex.Message}");
            if (_isClosing)
            {
                return;
            }

            if (!silent)
            {
                await ShowMessageAsync("Update check failed", ex.Message);
            }
        }
    }

    private async Task CollectDiagnosticsAsync()
    {
        try
        {
            StatusTextBlock.Text = "Collecting diagnostics...";
            var package = await Task.Run(() => _diagnosticsService.Collect(_appDataDirectory, AppInfo.Version));
            StatusTextBlock.Text = $"Diagnostics created: {package}";
            await ShowMessageAsync("Diagnostics created", package);
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Diagnostics failed", ex.Message);
        }
    }

    private async Task OpenLogsAsync()
    {
        var logsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Mem-Booster",
            "logs");
        Directory.CreateDirectory(logsPath);
        await Launcher.LaunchFolderPathAsync(logsPath);
    }

    private async Task OpenGithubAsync()
    {
        await Launcher.LaunchUriAsync(new Uri(AppInfo.RepositoryUrl));
    }
}
