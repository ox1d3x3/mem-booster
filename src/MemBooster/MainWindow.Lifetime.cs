using MemBooster.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace MemBooster;

// Animations, auto-close when forgotten, and giving idle memory back in the background.
public sealed partial class MainWindow
{
    private Storyboard? _logoPulse;
    private bool _windowActive = true;

    private Storyboard StoryboardResource(string key) => (Storyboard)RootGrid.Resources[key];

    private void PlayEntrance()
    {
        var entrance = StoryboardResource("EntranceStoryboard");
        entrance.Completed += (_, _) =>
        {
            entrance.Stop(); // The elements' own values are already the final ones.
            if (_isClosing)
            {
                return;
            }

            _logoPulse = StoryboardResource("LogoPulseStoryboard");
            _logoPulse.Begin();
            if (!_windowActive)
            {
                _logoPulse.Pause();
            }
        };
        entrance.Begin();
    }

    private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        _windowActive = args.WindowActivationState != WindowActivationState.Deactivated;
        if (_windowActive)
        {
            _logoPulse?.Resume();
            _backgroundTrimTimer?.Stop();
            NoteInteraction(); // Switching back to the app counts as using it.
        }
        else
        {
            _logoPulse?.Pause();
            ScheduleBackgroundTrim();
        }
    }

    // ── Auto-close ──────────────────────────────────────────────────────────────
    // Mem-Booster is a run-once tool: open it, boost, close it. Left open and unused for
    // 15 minutes, it closes itself quietly: no dialog, no sound, no focus change, never
    // in the middle of an operation. Stopped services and Device Optimise changes stay
    // exactly as they are.

    private static readonly TimeSpan AutoCloseAfter = TimeSpan.FromMinutes(15);
    private DateTime _lastInteractionUtc = DateTime.UtcNow;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _autoCloseTimer;
    private ContentDialog? _openDialog;

    // The Explorer open/save picker runs its own modal loop on the UI thread, so the
    // timer can still tick while it's up. Never close the window out from under it.
    private bool _nativeDialogOpen;

    private void StartAutoClose()
    {
        if (_autoCloseTimer is not null)
        {
            return;
        }

        NoteInteraction();
        _autoCloseTimer = DispatcherQueue.CreateTimer();
        _autoCloseTimer.IsRepeating = false;
        _autoCloseTimer.Tick += (_, _) => CheckAutoClose();
        ScheduleAutoCloseCheck(AutoCloseAfter);

        // Clicks, scrolling and typing anywhere in the window count as use, even when a
        // control already handled them. Mouse movement deliberately doesn't (too chatty).
        RootGrid.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => NoteInteraction()), true);
        RootGrid.AddHandler(UIElement.PointerWheelChangedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => NoteInteraction()), true);
        RootGrid.AddHandler(UIElement.KeyDownEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler((_, _) => NoteInteraction()), true);
    }

    // True while auto-close is dismissing a forgotten dialog, so that isn't counted as use.
    private bool _dismissedByAutoClose;

    private void NoteInteraction()
    {
        _dismissedByAutoClose = false;
        _lastInteractionUtc = DateTime.UtcNow;
    }

    // One timer, re-armed for exactly the time left: it wakes about once per 15 minutes
    // while idle instead of polling.
    private void ScheduleAutoCloseCheck(TimeSpan delay)
    {
        if (_autoCloseTimer is null || _isClosing)
        {
            return;
        }

        _autoCloseTimer.Stop();
        _autoCloseTimer.Interval = delay < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : delay;
        _autoCloseTimer.Start();
    }

    private void CheckAutoClose()
    {
        if (_isClosing)
        {
            return;
        }

        var idle = DateTime.UtcNow - _lastInteractionUtc;
        if (idle < AutoCloseAfter)
        {
            ScheduleAutoCloseCheck(AutoCloseAfter - idle);
            return;
        }

        if (_openDialog is not null)
        {
            // A dialog nobody answered: dismiss it (same as Cancel), let the code behind
            // it finish, then close on the next check.
            _loggerService.Write("Auto-close: dismissing an unanswered dialog first.");
            _dismissedByAutoClose = true;
            _openDialog.Hide();
            ScheduleAutoCloseCheck(TimeSpan.FromSeconds(2));
            return;
        }

        if (_busyOperation || _nativeDialogOpen)
        {
            ScheduleAutoCloseCheck(TimeSpan.FromMinutes(1)); // Never mid-operation.
            return;
        }

        _loggerService.Write($"Auto-close: not used for {AutoCloseAfter.TotalMinutes:0} minutes, closing quietly.");
        Close();
    }

    // ── Self-trim ───────────────────────────────────────────────────────────────
    // A few seconds after the window loses focus (you switched to a game, or minimised),
    // Mem-Booster hands its own idle memory back to Windows. Pages come back on demand.

    private static readonly TimeSpan BackgroundTrimDelay = TimeSpan.FromSeconds(4);
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _backgroundTrimTimer;

    private void ScheduleBackgroundTrim()
    {
        if (_backgroundTrimTimer is null)
        {
            _backgroundTrimTimer = DispatcherQueue.CreateTimer();
            _backgroundTrimTimer.IsRepeating = false;
            _backgroundTrimTimer.Interval = BackgroundTrimDelay;
            _backgroundTrimTimer.Tick += async (_, _) =>
            {
                if (_windowActive || _isClosing || _busyOperation)
                {
                    return;
                }

                try
                {
                    var trimmed = await Task.Run(() => SelfTrimService.TrimCurrentProcess());
                    if (trimmed.FreedBytes > 0)
                    {
                        _loggerService.WritePerformance($"Background self-trim: workingSet {FormatBytes(trimmed.BeforeBytes)} -> {FormatBytes(trimmed.AfterBytes)}; before: {trimmed.BeforeDetail}");
                    }
                }
                catch (Exception ex)
                {
                    _loggerService.WritePerformance($"Background self-trim failed: {ex.Message}");
                }
            };
        }

        _backgroundTrimTimer.Stop();
        _backgroundTrimTimer.Start();
    }
}
