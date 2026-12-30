using MemBooster.Services;
using Microsoft.UI.Xaml;

namespace MemBooster;

// Steps 2 and 3: run the boost, show what it achieved, check again a few seconds later.
public sealed partial class MainWindow
{
    // Clicks this soon after a boost are treated as accidental double-clicks.
    private static readonly TimeSpan BoostCooldown = TimeSpan.FromSeconds(1.5);

    // Boosts this close together count as one clean-up in the freed-memory figure, so a
    // second click to catch a straggler doesn't replace "3.7 GB" with nothing.
    private static readonly TimeSpan BoostChainWindow = TimeSpan.FromSeconds(30);
    private const long SmallestGainShown = 16L * 1024 * 1024;

    private readonly HashSet<string> _approvedAppServices = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _lastBoostUtc = DateTime.MinValue;
    private ulong _chainBaseline;
    private int _boostVersion;

    private void SaveBoostOptions()
    {
        // Re-read first: the theme and update check save to the same file.
        _settings = _profileService.LoadSettings() with
        {
            ConfirmBoost = SettingsPage.ConfirmBoost,
            SmartClose = SettingsPage.SmartClose,
            FastBoost = SettingsPage.FastBoost,
            AlwaysAdmin = SettingsPage.AlwaysAdmin
        };
        _profileService.SaveSettings(_settings);
    }

    private enum BoostRun
    {
        /// <summary>Cancelled, failed, or another job is running.</summary>
        NotDone,
        NothingRunning,
        Done
    }

    private async void BoostButton_Click(object sender, RoutedEventArgs e)
    {
        // With a game picked, one press goes all the way: boost, services, game. Only a
        // question that needs an answer stops it on the way.
        _playAfterServices = _game is not null;
        var run = await BoostAsync();
        if (run == BoostRun.NotDone || _isClosing || (run == BoostRun.NothingRunning && !_playAfterServices))
        {
            return;
        }

        if (run == BoostRun.NothingRunning)
        {
            StartServiceScan();
            Results.ShowGamingModeOnly();
            ShowResultsPage();
        }

        if (!await ShowGamingModeStepAsync(allowAutomatic: true) && _playAfterServices)
        {
            await PlayAsync();
        }
        else
        {
            _ = RefreshGameReadyAsync(); // Fewer services may be running now.
        }
    }

    private async Task<BoostRun> BoostAsync()
    {
        if (_busyOperation || DateTime.UtcNow - _lastBoostUtc < BoostCooldown)
        {
            return BoostRun.NotDone;
        }

        if (!_allGroups.Any(g => g.IsSelected))
        {
            StatusTextBlock.Text = _selectedNames.Count == 0
                ? "Nothing to boost yet: tick some apps first, or press Safe, Extreme or Aggressive."
                : "Nothing to boost: none of your selected apps are running.";
            return BoostRun.NothingRunning;
        }

        // Frozen here: background work must never read the live selection.
        _busyOperation = true;
        try
        {
            var selected = _selectedNames.ToArray();

            // Selected apps that run as Windows services are stopped, not killed: Windows
            // restarts a killed service within seconds. Needs admin.
            var appServices = _elevated
                ? await Task.Run(() => _serviceControlService.FindServicesForApps(selected))
                : Array.Empty<AppServiceTarget>();
            var plan = BoostEngine.CreatePlan(selected, appServices, _allGroups.Where(g => g.Respawns).Select(g => g.ExeName));

            if (!await ConfirmBoostAsync(plan))
            {
                StatusTextBlock.Text = "Boost cancelled.";
                return BoostRun.NotDone;
            }

            await RunBoostAsync(plan, selected);
            return BoostRun.Done;
        }
        catch (Exception ex)
        {
            ShowSelectPage();
            StatusTextBlock.Text = $"Boost failed: {ex.Message}";
            _loggerService.Write($"Boost failed: {ex}");
            await ShowMessageAsync("Boost failed", ex.Message);
            return BoostRun.NotDone;
        }
        finally
        {
            _busyOperation = false;
            _lastBoostUtc = DateTime.UtcNow;
        }
    }

    // First ever boost: the full warning. After that a short question, which can be turned
    // off in Settings. App services not approved this session always get mentioned.
    private async Task<bool> ConfirmBoostAsync(BoostPlan plan)
    {
        var newServices = plan.AppServices.Where(t => !_approvedAppServices.Contains(t.ServiceName)).ToList();
        if (_settings.BoostWarningAccepted && !_settings.ConfirmBoost && newServices.Count == 0)
        {
            return true;
        }

        var running = _allGroups.Where(g => g.IsSelected).ToList();
        var trimSet = new HashSet<string>(plan.TrimExeNames, StringComparer.OrdinalIgnoreCase);
        var closing = running.Count(g => !trimSet.Contains(g.ExeName));
        var text = $"{closing} app(s) will be closed. Save your work first: unsaved changes in them can be lost.";
        if (running.Count > closing)
        {
            text += $"\n\n{running.Count - closing} app(s) that Windows restarts straight away will have their memory trimmed instead.";
        }

        if (plan.AppServices.Count > 0)
        {
            text += $"\n\nThese run as Windows services and will be stopped: {string.Join(", ", plan.AppServices.Select(t => t.DisplayName))}. " +
                    "Back to normal or a restart brings them back.";
        }

        bool accepted;
        if (_settings.BoostWarningAccepted)
        {
            accepted = await ShowConfirmAsync("Boost now?", text, "Boost", "Cancel");
        }
        else
        {
            accepted = await ShowTimedWarningAsync(
                "Before your first boost",
                text + "\n\nClosing apps also stops things like cloud sync, chat and web views until you open them again. You won't see this longer message next time.",
                5);
        }

        if (!accepted)
        {
            return false;
        }

        _approvedAppServices.UnionWith(plan.AppServices.Select(t => t.ServiceName));
        if (!_settings.BoostWarningAccepted)
        {
            _settings = _profileService.LoadSettings() with { BoostWarningAccepted = true };
            _profileService.SaveSettings(_settings);
        }

        return true;
    }

    private async Task RunBoostAsync(BoostPlan plan, string[] selected)
    {
        Results.ShowBoosting("Getting ready...");
        ShowResultsPage();
        StartServiceScan(); // Fresh Gaming Mode scan runs alongside the boost.

        var available = _memoryService.GetMemoryInfo().AvailableBytes;
        if (_chainBaseline == 0 || DateTime.UtcNow - _lastBoostUtc >= BoostChainWindow)
        {
            _chainBaseline = available;
        }

        var baseline = _chainBaseline;
        var options = _settings.FastBoost
            ? new TerminationOptions(false, 0, 900)
            : new TerminationOptions(_settings.SmartClose, 750, 1200);

        SaveSnapshot("before-boost", selected);
        var outcome = await _boostEngine.RunAsync(plan, options, (message, value) =>
            DispatcherQueue.TryEnqueue(() => Results.SetProgress(message, value)));

        Results.SetProgress("Checking the result...", 85);
        var memory = RefreshMemory();
        _activity = NoActivity; // Measured before the boost, so no longer true.
        await ReloadGroupsAsync();
        SaveSnapshot("after-boost", selected);

        var closed = outcome.ClosedExeNames.Count;
        var servicesStopped = outcome.AppServices?.Stopped ?? 0;
        var detail = $"Finished in {outcome.Elapsed.TotalSeconds:0.0} s." +
                     (outcome.Apps.Failed > 0 ? $" {outcome.Apps.Failed} process(es) refused to close{(_elevated ? "." : "; running as admin usually helps.")}" : string.Empty);
        Results.ShowOutcome(GainTitle(baseline, memory), detail, closed, outcome.Trim.Trimmed > 0 ? plan.TrimExeNames.Count : 0, servicesStopped);
        StatusTextBlock.Text = $"Boost complete: {outcome.Apps.Summary}.";
        LogGain("immediate", baseline, memory);
        UpdateGamingModeIndicator();

        _ = RecheckAsync(outcome.ClosedExeNames, detail, ++_boostVersion, baseline);
    }

    // Free physical memory before and after. Other apps keep allocating meanwhile, so it's
    // an honest estimate, not an exact figure.
    private static string GainTitle(ulong before, MemoryInfo after)
    {
        var freed = (long)after.AvailableBytes - (long)before;
        return freed >= SmallestGainShown ? $"\u2248 {FormatBytes(freed)} freed" : "Boost complete";
    }

    private void LogGain(string stage, ulong before, MemoryInfo after) =>
        _loggerService.WritePerformance(
            $"Boost RAM gain ({stage}): availableBefore={FormatBytes((long)before)}; availableAfter={FormatBytes((long)after.AvailableBytes)}; " +
            $"freed={FormatBytes(Math.Max(0, (long)after.AvailableBytes - (long)before))}");

    // A few seconds later: refresh the figure once Windows settles, and tag anything that
    // came straight back so the next boost trims it instead.
    private async Task RecheckAsync(IReadOnlyCollection<string> closedExeNames, string detail, int version, ulong baseline)
    {
        try
        {
            await Task.Delay(4000);
            for (var attempt = 0; attempt < 4 && _busyOperation; attempt++)
            {
                await Task.Delay(1500);
            }

            if (_isClosing || _busyOperation || version != _boostVersion)
            {
                return;
            }

            _busyOperation = true;
            try
            {
                var memory = RefreshMemory();
                await ReloadGroupsAsync();
                LogGain("settled", baseline, memory);

                var runningNow = new HashSet<string>(_allGroups.Select(g => g.ExeName), StringComparer.OrdinalIgnoreCase);
                var cameBack = closedExeNames.Where(runningNow.Contains).ToList();
                var tagged = _respawnTracker.Update(closedExeNames, runningNow);
                foreach (var group in _allGroups.Where(g => _respawnTracker.IsRespawner(g.ExeName)))
                {
                    group.ApplyRespawnTag(true);
                }

                UpdateSelectionSummary();
                var note = cameBack.Count == 0
                    ? "Everything stayed closed."
                    : $"{cameBack.Count} app(s) came straight back; next time they'll be trimmed instead: " +
                      string.Join(", ", cameBack.Take(4)) + (cameBack.Count > 4 ? $" and {cameBack.Count - 4} more." : ".");
                Results.UpdateHeadline(GainTitle(baseline, memory), $"{detail} {note}");
                _loggerService.Write($"Re-check: closed={closedExeNames.Count}; cameBack=[{string.Join(", ", cameBack)}]; newlyTagged=[{string.Join(", ", tagged)}]");
            }
            finally
            {
                _busyOperation = false;
            }
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Re-check failed: {ex.Message}");
        }
    }

    // Diagnostics only, so it never makes the boost wait for the disk.
    private void SaveSnapshot(string label, string[] selected)
    {
        var groups = _allGroups.ToArray();
        _ = Task.Run(() =>
        {
            try
            {
                _loggerService.WriteProcessSnapshot(label, groups, selected);
            }
            catch (Exception ex)
            {
                _loggerService.Write($"Snapshot {label} failed: {ex.Message}");
            }
        });
    }
}
