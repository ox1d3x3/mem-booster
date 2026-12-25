using MemBooster.Services;
using MemBooster.Views;
using Windows.System;

namespace MemBooster;

// Game Ready: what on this PC holds games back, and one-click fixes for it.
public sealed partial class MainWindow
{
    private GameReadyView? _gameReady;
    private IReadOnlyList<GameReadyCheck> _checks = [];
    private int _checkVersion;

    private GameReadyView GameReady
    {
        get
        {
            if (_gameReady is null)
            {
                _gameReady = new GameReadyView();
                _gameReady.ActionRequested += async check => await RunCheckActionAsync(check);
                _gameReady.FixAllRequested += async () => await ApplyFixesAsync(_checks
                    .Where(c => c is { Level: GameReadyLevel.Improve, Action: GameReadyAction.ApplyOption })
                    .Select(c => c.Target!)
                    .ToList());
                _gameReady.UndoRequested += async () => await RevertDeviceOptimiseAsync();
                _gameReady.RefreshRequested += async () =>
                {
                    StartServiceScan();
                    await RefreshGameReadyAsync();
                };
            }

            return _gameReady;
        }
    }

    // Read-only and off the UI thread, so it can run at launch without slowing the list.
    private async Task RefreshGameReadyAsync()
    {
        var version = ++_checkVersion;
        try
        {
            var gamePath = _settings.GamePath;
            var facts = await Task.Run(() => GameReadyProbe.Read(gamePath, _loggerService.Write));
            var services = _serviceScan is null ? [] : await _serviceScan;
            if (_isClosing || version != _checkVersion)
            {
                return;
            }

            _checks = GameReadyRules.Evaluate(facts, services.Count(s => s.Candidate.Tier == ServiceTier.Recommended));
            var improve = _checks.Count(c => c.Level == GameReadyLevel.Improve);
            var good = _checks.Count(c => c.Level == GameReadyLevel.Good);
            ReadyTextBlock.Text = $"{good} of {good + improve}";
            ReadyHintTextBlock.Text = improve == 0 ? "Ready for a match" : improve == 1 ? "1 fix can help" : $"{improve} fixes can help";
            _gameReady?.ShowChecks(_checks, _deviceOptimizationService.HasActiveState());
            _loggerService.Write("Game Ready: " + string.Join("; ", _checks.Select(c => $"[{c.Level}] {c.Title}: {c.Found}")));
        }
        catch (Exception ex)
        {
            ReadyTextBlock.Text = "-";
            ReadyHintTextBlock.Text = "Couldn't check";
            _loggerService.Write($"Game Ready check failed: {ex}");
        }
    }

    private async Task RunCheckActionAsync(GameReadyCheck check)
    {
        try
        {
            switch (check.Action)
            {
                case GameReadyAction.OpenServices:
                    await OpenGamingModeAsync();
                    break;
                case GameReadyAction.OpenUri:
                    await Launcher.LaunchUriAsync(new Uri(check.Target!));
                    StatusTextBlock.Text = "Change it in Windows Settings, then press Check again.";
                    break;
                case GameReadyAction.ApplyOption:
                    await ApplyFixesAsync([check.Target!]);
                    break;
                case GameReadyAction.ApplyAdminOption when !_elevated:
                    if (await ShowConfirmAsync(
                            "Administrator rights needed",
                            "This setting applies to the whole PC, so Mem-Booster has to run as administrator.",
                            "Restart as admin",
                            "Cancel"))
                    {
                        await RelaunchElevatedAsync();
                    }

                    break;
                case GameReadyAction.ApplyAdminOption:
                    await ApplyFixesAsync([check.Target!]);
                    break;
            }
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Game Ready action failed: {ex}");
            await ShowMessageAsync("That didn't work", ex.Message);
        }
    }

    // The same code as Device Optimise: old values are saved first, so one undo covers both.
    private async Task ApplyFixesAsync(IReadOnlyCollection<string> optionIds)
    {
        if (_busyOperation || optionIds.Count == 0)
        {
            return;
        }

        _busyOperation = true;
        GameReady.SetBusy(true);
        try
        {
            var result = await Task.Run(() => _deviceOptimizationService.Apply(optionIds, _loggerService.WriteDeviceOptimise));
            StatusTextBlock.Text = result.Summary;
            if (!result.Success)
            {
                await ShowMessageAsync("Not everything was changed", result.Summary);
            }
        }
        catch (Exception ex)
        {
            _loggerService.WriteDeviceOptimise("Game Ready fix failed: " + ex);
            await ShowMessageAsync("That didn't work", ex.Message);
        }
        finally
        {
            _busyOperation = false;
            GameReady.SetBusy(false);
        }

        await RefreshGameReadyAsync();
    }
}
