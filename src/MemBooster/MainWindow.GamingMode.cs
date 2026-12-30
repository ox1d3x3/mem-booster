using System.Diagnostics;
using MemBooster.Services;
using MemBooster.Views;
using Microsoft.UI.Xaml;

namespace MemBooster;

// Gaming Mode: quiet the Windows services that interrupt games, for this session only.
// Services are stopped, never disabled, and the power plan switches itself back, so one
// restart always returns the normal workstation. "Back to normal" does it without one.
public sealed partial class MainWindow
{
    private readonly HashSet<string> _selectedServiceKeys = new(StringComparer.OrdinalIgnoreCase);
    private bool _autoStopServices;
    private bool _playAfterServices; // This step is the last question before a game starts.
    private bool _highPerformancePower;
    private Task<IReadOnlyList<RunningServiceInfo>>? _serviceScan;

    // Checked in the background at launch and during each boost, so the step opens at once.
    private void StartServiceScan()
    {
        _serviceScan = Task.Run(() =>
        {
            var trace = new LogBuffer();
            var watch = Stopwatch.StartNew();
            var found = _serviceControlService.GetStoppableRunningServices(trace.Add);
            trace.Add($"Gaming Mode scan: {found.Count} stoppable service(s) running; elapsedMs={watch.ElapsedMilliseconds}");
            _loggerService.WriteServicesBatch(trace);
            return found;
        });
    }

    private async Task OpenGamingModeAsync(bool thenPlay = false)
    {
        if (_busyOperation)
        {
            return;
        }

        _playAfterServices = thenPlay;

        StartServiceScan();
        Results.ShowGamingModeOnly();
        ShowResultsPage();
        await ShowGamingModeStepAsync(allowAutomatic: false);
    }

    /// <summary>True while the step waits for the player to choose something.</summary>
    private async Task<bool> ShowGamingModeStepAsync(bool allowAutomatic)
    {
        try
        {
            var running = _serviceScan is null ? Array.Empty<RunningServiceInfo>() : await _serviceScan;
            if (_isClosing)
            {
                return false;
            }

            if (running.Count == 0)
            {
                Results.ShowServicesMessage("Nothing left to quiet", "None of the services that interrupt games are running.");
                return false;
            }

            if (!_elevated)
            {
                Results.ShowNeedsAdmin(running.Count);
                return true;
            }

            // Device Optimise has its own power plan and its own revert; don't fight it.
            var offerPower = !_deviceOptimizationService.ManagesPowerPlan() && !_powerPlanService.IsActive;
            if (allowAutomatic && _autoStopServices)
            {
                var saved = running.Where(r => _selectedServiceKeys.Contains(r.Candidate.ServiceName)).Select(r => r.ServiceName).ToList();
                if (saved.Count == 0 && !(offerPower && _highPerformancePower))
                {
                    Results.ShowServicesMessage("Gaming Mode is ready", "Your saved services are already stopped.");
                    return false;
                }

                return !await TurnOnGamingModeAsync(
                    new GamingModeChoice(saved, _selectedServiceKeys.ToArray(), offerPower && _highPerformancePower, AutoStop: true),
                    remember: false);
            }

            Results.ShowServiceChoices(running, _selectedServiceKeys, offerPower, _highPerformancePower, _autoStopServices);
            return true;
        }
        catch (Exception ex)
        {
            _loggerService.WriteServices($"Gaming Mode step failed: {ex}");
            Results.ShowServicesMessage("Gaming Mode couldn't check your services", ex.Message);
            return true; // Something to read, so don't start a game over it.
        }
    }

    /// <summary>False when it hit a problem that should be read before anything else happens.</summary>
    private async Task<bool> TurnOnGamingModeAsync(GamingModeChoice choice, bool remember)
    {
        Results.SetServicesBusy("Turning on Gaming Mode...");

        // The re-check after a boost may be running for a moment; wait rather than drop the click.
        for (var waited = 0; _busyOperation && waited < 100 && !_isClosing; waited++)
        {
            await Task.Delay(100);
        }

        if (_isClosing)
        {
            return false;
        }

        if (_busyOperation)
        {
            Results.ShowServicesMessage("Mem-Booster is busy", "Nothing was changed. Try again from Settings > Gaming Mode services.");
            return false;
        }

        if (remember)
        {
            RememberGamingMode(choice);
        }

        _busyOperation = true;
        try
        {
            var notes = new List<string>();
            var stopped = 0;
            if (choice.ServiceNames.Count > 0)
            {
                var trace = new LogBuffer();
                var result = await Task.Run(() => _serviceControlService.StopServices(choice.ServiceNames, trace.Add));
                stopped = result.Stopped;
                notes.AddRange(result.Messages);
                _ = Task.Run(() =>
                {
                    _loggerService.WriteServicesBatch(trace);
                    _loggerService.WriteServicesBatch(result.Messages.Select(m => "  " + m).Prepend("Gaming Mode: " + result.Summary));
                });
            }

            if (choice.HighPerformancePower && await Task.Run(() => _powerPlanService.Activate(_loggerService.WriteServices)) is { } problem)
            {
                notes.Add(problem);
            }

            RefreshMemory();
            UpdateGamingModeIndicator();
            Results.SetServicesStopped(stopped);
            var summary = stopped > 0 ? $"{stopped} service(s) stopped." : "No services needed stopping.";
            if (_powerPlanService.IsActive)
            {
                summary += " High performance power plan on.";
            }

            summary += " Nothing was disabled: restart Windows, or press Back to normal, to get your usual workstation back.";
            if (notes.Count > 0)
            {
                summary += "\n\n" + string.Join("\n", notes.Take(10));
            }

            var on = stopped > 0 || _powerPlanService.IsActive;
            Results.ShowServicesMessage(on ? "Gaming Mode is on. Game on!" : "Nothing changed", summary);
            return true;
        }
        catch (Exception ex)
        {
            _loggerService.WriteServices("Gaming Mode failed: " + ex);
            Results.ShowServicesMessage("Gaming Mode hit a problem", ex.Message);
            return false;
        }
        finally
        {
            _busyOperation = false;
        }
    }

    private void RememberGamingMode(GamingModeChoice choice)
    {
        // Only services that are running are listed, so keep saved ones that weren't.
        var listed = _serviceScan is { IsCompletedSuccessfully: true }
            ? _serviceScan.Result.Select(r => r.Candidate.ServiceName)
            : Array.Empty<string>();
        _selectedServiceKeys.ExceptWith(listed);
        _selectedServiceKeys.UnionWith(choice.CatalogKeys);
        _highPerformancePower = choice.HighPerformancePower;
        _autoStopServices = choice.AutoStop;
        SaveGamingModeChoice();
        UpdateSelectionSummary();
    }

    private void UpdateGamingModeIndicator()
    {
        GamingModePanel.Visibility = _serviceControlService.HasStoppedServices() || _powerPlanService.IsActive
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async void BackToNormalButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busyOperation)
        {
            return;
        }

        if (_serviceControlService.HasStoppedServices() && !_elevated)
        {
            if (await ShowConfirmAsync(
                    "Administrator rights needed",
                    "Starting Windows services needs administrator rights. Restarting Windows does the same job.",
                    "Restart as admin",
                    "Cancel"))
            {
                await RelaunchElevatedAsync();
            }

            return;
        }

        _busyOperation = true;
        BackToNormalButton.IsEnabled = false;
        try
        {
            ShowProgress("Going back to normal...", 30);
            var trace = new LogBuffer();
            var result = await Task.Run(() => _serviceControlService.RestoreServices(trace.Add));
            var powerProblem = await Task.Run(() => _powerPlanService.Restore(trace.Add));
            _ = Task.Run(() =>
            {
                _loggerService.WriteServicesBatch(trace);
                _loggerService.WriteServicesBatch(result.Messages.Select(m => "  " + m).Prepend(result.Summary));
            });

            var problems = result.Messages.ToList();
            if (powerProblem is not null)
            {
                problems.Add(powerProblem);
            }

            StatusTextBlock.Text = $"Back to normal: {result.Started} service(s) started." +
                                   (_deviceOptimizationService.HasActiveState() ? " Windows setting fixes stay on; undo them on the Game Ready page." : string.Empty);
            if (problems.Count > 0)
            {
                await ShowMessageAsync("Back to normal", string.Join("\n", problems.Take(12)));
            }
            else if (ShowingResults)
            {
                ShowSelectPage();
            }
        }
        catch (Exception ex)
        {
            _loggerService.WriteServices("Back to normal failed: " + ex);
            await ShowMessageAsync("Couldn't go back to normal", ex.Message);
        }
        finally
        {
            HideProgress();
            BackToNormalButton.IsEnabled = true;
            _busyOperation = false;
            UpdateGamingModeIndicator();
            StartServiceScan();
            _ = RefreshGameReadyAsync();
        }
    }
}
