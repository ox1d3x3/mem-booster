using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using MemBooster.Models;
using MemBooster.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Windowing;
using Windows.System;
using WinRT.Interop;

namespace MemBooster;

public sealed partial class MainWindow : Window
{
    private const string CurrentVersion = AppInfo.Version;
    private const string RepositoryUrl = AppInfo.RepositoryUrl;

    private readonly MemoryService _memoryService = new();
    private readonly ProcessService _processService = new();
    private readonly ProfileService _profileService;
    private readonly LoggerService _loggerService;
    private readonly UpdateService _updateService = new();
    private readonly DiagnosticsService _diagnosticsService;
    private readonly DeviceOptimizationService _deviceOptimizationService;
    private readonly ServiceControlService _serviceControlService;
    private readonly RespawnTracker _respawnTracker;

    // Boost session state: the long warning is shown once per session, then repeats are
    // instant. A new app service that would be stopped always re-shows the warning.
    private bool _boostWarningAcknowledged;
    private bool _continueWithoutAdmin;
    private readonly HashSet<string> _acknowledgedAppServices = new(StringComparer.OrdinalIgnoreCase);
    private int _boostVersion;

    // Clicks this soon after a boost finishes are treated as accidental double-clicks.
    private static readonly TimeSpan BoostCooldown = TimeSpan.FromSeconds(1.5);
    private DateTime _lastBoostFinishedUtc = DateTime.MinValue;

    // Boosts this close together count as one clean-up for the freed-RAM readout, so a
    // quick second click to catch a straggler doesn't replace "3.7 GB" with "no change".
    private static readonly TimeSpan BoostChainWindow = TimeSpan.FromSeconds(30);
    private ulong _boostChainBaseline;
    private int _boostChainCount;

    private readonly HashSet<string> _selectedProcessNames = new(StringComparer.OrdinalIgnoreCase);

    // Gaming Mode: service catalog keys chosen for the profile, and whether to stop them
    // after every boost without asking.
    private readonly HashSet<string> _selectedServiceKeys = new(StringComparer.OrdinalIgnoreCase);
    private bool _autoStopServices;
    private readonly List<ProcessGroup> _allProcessGroups = new();
    private readonly Stopwatch _operationWatch = new();
    private readonly string _appDataDirectory;

    private bool _syncingSelection;
    private bool _busyOperation;
    private bool _isClosing;
    private bool _isDarkTheme = true;
    private string _searchText = string.Empty;
    private DispatcherTimer? _searchDebounceTimer;

    public ObservableCollection<ProcessGroup> ProcessGroups { get; } = new();
    public ObservableCollection<SelectedAppItem> SelectedApps { get; } = new();

    public MainWindow()
    {
        InitializeComponent();
        Title = $"Mem-Booster by {AppInfo.Author} v{AppInfo.Version}";
        VersionTextBlock.Text = $"v{AppInfo.Version}";

        _profileService = new ProfileService();
        _appDataDirectory = _profileService.AppDataDirectory;
        Directory.CreateDirectory(_appDataDirectory);

        _loggerService = new LoggerService(_appDataDirectory);
        _diagnosticsService = new DiagnosticsService();
        _deviceOptimizationService = new DeviceOptimizationService(_appDataDirectory);
        _serviceControlService = new ServiceControlService(_appDataDirectory);
        _respawnTracker = new RespawnTracker(_appDataDirectory);

        ProcessesList.ItemsSource = ProcessGroups;
        SelectedList.ItemsSource = SelectedApps;

        ApplyTheme(_profileService.LoadThemePreference(), animate: false);
        ApplyWindowIcon();
        ApplyAdminState();

        var localProfile = _profileService.LoadLocalProfile();
        foreach (var name in localProfile.ExecutableNames)
        {
            _selectedProcessNames.Add(SafetyRules.NormaliseProcessName(name));
        }

        ApplyProfileServices(localProfile);
        ProfileStatusTextBlock.Text = _selectedProcessNames.Count > 0
            ? $"Loaded local profile with {DescribeProfileContents()}."
            : "No saved profile loaded.";

        _profileService.ClearRestoreSession();
        RevertDeviceOptimiseButton.IsEnabled = _deviceOptimizationService.HasActiveState();
        RestoreServicesButton.IsEnabled = _serviceControlService.HasStoppedServices();

        RootGrid.Loaded += async (_, _) =>
        {
            PlayEntranceAnimation();
            StartAutoClose();
            StartServiceScan(); // Ready before the first boost, so the services step opens instantly.

            // Forget services Windows already restarted (e.g. after a reboot), off the UI thread.
            var pruneTask = Task.Run(() => _serviceControlService.PruneRestartedServices(line => _loggerService.WriteServices(line)));

            await RefreshProcessesAsync("Initial load", true);

            try
            {
                await pruneTask;
                RestoreServicesButton.IsEnabled = _serviceControlService.HasStoppedServices();
            }
            catch (Exception ex)
            {
                _loggerService.WriteServices($"Startup service prune failed: {ex.Message}");
            }
            // On the UI thread: the result updates a button. (Running it inside Task.Run,
            // as before, threw on that button update and failed silently every launch.)
            _ = CheckUpdatesOnStartupAsync();
        };

        Activated += MainWindow_Activated;
        Closed += (_, _) =>
        {
            _isClosing = true;
            _backgroundTrimTimer?.Stop();
            _autoCloseTimer?.Stop();
        };
    }

    // ═══════════════════════════════════════════
    // ENTRANCE + MICRO-INTERACTION ANIMATIONS
    // ═══════════════════════════════════════════
    // The storyboards live in MainWindow.xaml (RootGrid.Resources). They only animate
    // Opacity and RenderTransforms, which the compositor runs on its own thread: no
    // Task.Delay frame loops waking the UI thread, and the logo pulse pauses while the
    // window is in the background (e.g. while you're in a game).

    private Storyboard? _logoPulseStoryboard;
    private bool _windowActive = true;

    private Storyboard StoryboardResource(string key) => (Storyboard)RootGrid.Resources[key];

    private void PlayEntranceAnimation()
    {
        var entrance = StoryboardResource("EntranceStoryboard");
        entrance.Completed += (_, _) =>
        {
            // Hand the final values back to the elements, then release the animation.
            foreach (var element in new UIElement[] { HeaderCard, MemoryCard, ProcessCard, SelectedCard, ProfileCard, ToolbarCard, ContentGrid, StatusBar })
            {
                element.Opacity = 1;
            }

            foreach (var transform in new TranslateTransform[] { HeaderCardTranslate, MemoryCardTranslate, ProcessCardTranslate, SelectedCardTranslate, ProfileCardTranslate, ToolbarCardTranslate, ContentGridTranslate, StatusBarTranslate })
            {
                transform.Y = 0;
            }

            entrance.Stop();
            StartLogoPulse();
        };

        entrance.Begin();
    }

    private void StartLogoPulse()
    {
        if (_isClosing)
        {
            return;
        }

        _logoPulseStoryboard = StoryboardResource("LogoPulseStoryboard");
        _logoPulseStoryboard.Begin();
        if (!_windowActive)
        {
            _logoPulseStoryboard.Pause();
        }
    }

    private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        _windowActive = args.WindowActivationState != WindowActivationState.Deactivated;

        if (_logoPulseStoryboard is not null)
        {
            if (_windowActive)
            {
                _logoPulseStoryboard.Resume();
            }
            else
            {
                _logoPulseStoryboard.Pause();
            }
        }

        if (_windowActive)
        {
            _backgroundTrimTimer?.Stop();
            NoteInteraction(); // Switching back to the app counts as using it.
        }
        else
        {
            ScheduleBackgroundTrim();
        }
    }

    private void AnimateBoostButtonPress() => StoryboardResource("BoostPressStoryboard").Begin();

    private void AnimateBoostGlow() => StoryboardResource("BoostGlowStoryboard").Begin();

    // ═══════════════════════════════════════════
    // AUTO-CLOSE WHEN FORGOTTEN
    // ═══════════════════════════════════════════
    // Mem-Booster is a run-once tool: open it, boost, close it. If it's left open and
    // nobody uses it for 15 minutes, it closes itself quietly: no dialog, no sound, no
    // focus change, so it can't interrupt a game or anything else in your session. It
    // never closes in the middle of a boost or any other operation. Stopped services and
    // Device Optimise changes are left exactly as they are; reopen to restore them.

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

    private void NoteInteraction() => _lastInteractionUtc = DateTime.UtcNow;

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

        if (_busyOperation || _nativeDialogOpen)
        {
            ScheduleAutoCloseCheck(TimeSpan.FromMinutes(1)); // Never mid-operation.
            return;
        }

        if (_openDialog is not null)
        {
            // A dialog nobody answered: dismiss it (same as Cancel), let the code behind
            // it finish, then close on the next check.
            _loggerService.Write("Auto-close: dismissing an unanswered dialog first.");
            _openDialog.Hide();
            ScheduleAutoCloseCheck(TimeSpan.FromSeconds(2));
            return;
        }

        _loggerService.Write($"Auto-close: not used for {AutoCloseAfter.TotalMinutes:0} minutes, closing quietly.");
        Close();
    }

    // Every dialog goes through here so auto-close knows when one is waiting for an answer.
    private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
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

            NoteInteraction();
        }
    }

    // ═══════════════════════════════════════════
    // SELF-TRIM WHILE IN THE BACKGROUND
    // ═══════════════════════════════════════════
    // A few seconds after the window loses focus (you switched to a game, or minimised),
    // Mem-Booster hands its own idle memory back to Windows. Pages come back on demand
    // when you return, so nothing is lost — it just stops holding RAM it isn't using.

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

    private void ApplyAdminState()
    {
        var elevated = AdminService.IsCurrentProcessElevated();
        AdminModeTextBlock.Text = elevated ? "Administrator mode" : "Standard mode";
        RunAsAdminButton.IsEnabled = !elevated;
    }

    private void ApplyTheme(string theme, bool animate = false)
    {
        _isDarkTheme = !string.Equals(theme, "Light", StringComparison.OrdinalIgnoreCase);
        var requestedTheme = _isDarkTheme ? ElementTheme.Dark : ElementTheme.Light;
        RootBorder.RequestedTheme = requestedTheme;
        RootGrid.RequestedTheme = requestedTheme;
        ToolTipService.SetToolTip(ThemeToggleButton, _isDarkTheme ? "Switch to light theme" : "Switch to dark theme");

        if (animate)
        {
            AnimateThemeToggle(_isDarkTheme);
        }
        else
        {
            SetThemeToggleVisual(_isDarkTheme);
        }
    }

    private void SetThemeToggleVisual(bool dark)
    {
        ThemeThumbTranslate.X = dark ? 0 : 20;
        ThemeIconText.Text = dark ? "☾" : "☀";
        ThemeLabelText.Text = dark ? "Dark" : "Light";
        ThemeIconText.Opacity = 1;
        ThemeThumb.Opacity = 1;
    }

    private void AnimateThemeToggle(bool dark)
    {
        ThemeIconText.Text = dark ? "☾" : "☀";
        ThemeLabelText.Text = dark ? "Dark" : "Light";

        var storyboard = StoryboardResource("ThemeToggleStoryboard");
        ((DoubleAnimation)storyboard.Children[0]).To = dark ? 0d : 20d;
        storyboard.Begin();
    }

    private void ApplyWindowIcon()
    {
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "mem-booster.ico");
            if (!File.Exists(iconPath))
            {
                _loggerService.Write($"Window icon missing: {iconPath}");
                return;
            }

            var hwnd = WindowNative.GetWindowHandle(this);
            var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
            var appWindow = AppWindow.GetFromWindowId(windowId);
            appWindow.SetIcon(iconPath);
            _loggerService.Write($"Window icon applied: {iconPath}");
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Failed to apply window icon: {ex}");
        }
    }

    // Single scan-and-merge path used by every refresh (manual, initial, post-boost),
    // so all of them get instance reuse and the in-place list diff.
    private async Task ReloadProcessGroupsAsync()
    {
        var snapshots = await Task.Run(() => _processService.GetProcessGroups());

        // Reuse existing ProcessGroup instances by exe name instead of recreating
        // everything: UpdateFrom mutates in place, so unchanged rows keep the same
        // object reference. Combined with the in-place diff in ApplyFilter, a
        // refresh only touches ListView containers for rows that actually changed,
        // instead of tearing down and rebuilding the whole list.
        var existingByName = _allProcessGroups.ToDictionary(g => g.ExeName, StringComparer.OrdinalIgnoreCase);

        _syncingSelection = true;
        List<ProcessGroup> ordered;
        try
        {
            ordered = snapshots
                .Select(s =>
                {
                    if (existingByName.TryGetValue(s.ExeName, out var group))
                    {
                        existingByName.Remove(s.ExeName);
                    }
                    else
                    {
                        group = new ProcessGroup(s.ExeName);
                        group.PropertyChanged += ProcessGroup_PropertyChanged;
                    }

                    group.UpdateFrom(s, _selectedProcessNames.Contains(s.ExeName));
                    group.ApplyRespawnTag(_respawnTracker.IsRespawner(s.ExeName));
                    return group;
                })
                .ToList(); // Already sorted by memory, then name, in ProcessService.

            // Whatever is left in existingByName is no longer running: unsubscribe.
            foreach (var gone in existingByName.Values)
            {
                gone.PropertyChanged -= ProcessGroup_PropertyChanged;
            }

            _allProcessGroups.Clear();
            _allProcessGroups.AddRange(ordered);
        }
        finally
        {
            _syncingSelection = false;
        }

        ApplyFilter();
        UpdateSelectionSummary();

        // List is on screen now; fill in publishers in the background.
        _ = ResolvePublishersAsync();
    }

    private static string BuildChipSubtitle(ProcessGroup group)
    {
        return string.IsNullOrEmpty(group.Publisher)
            ? $"{group.ExeName} • {group.MemoryText}"
            : $"{group.ExeName} • {group.MemoryText} • {group.Publisher}";
    }

    private async Task ResolvePublishersAsync()
    {
        if (!_processService.HasPendingPublishers)
        {
            return;
        }

        IReadOnlyDictionary<string, string> resolved;
        try
        {
            resolved = await Task.Run(() => _processService.ResolvePendingPublishers());
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Publisher lookup failed: {ex.Message}");
            return;
        }

        if (resolved.Count == 0 || _isClosing)
        {
            return;
        }

        foreach (var group in _allProcessGroups)
        {
            if (!resolved.TryGetValue(group.ExeName, out var publisher) || group.Publisher == publisher)
            {
                continue;
            }

            group.Publisher = publisher; // Row updates via INotifyPropertyChanged.

            // Swap just this chip so the sidebar doesn't re-animate every item.
            for (var i = 0; i < SelectedApps.Count; i++)
            {
                if (string.Equals(SelectedApps[i].ExeName, group.ExeName, StringComparison.OrdinalIgnoreCase))
                {
                    SelectedApps[i] = new SelectedAppItem(group.DisplayName, group.ExeName, BuildChipSubtitle(group));
                    break;
                }
            }
        }

        // Publisher is searchable, so re-apply an active search with the new data.
        if (!string.IsNullOrWhiteSpace(_searchText))
        {
            ApplyFilter();
        }
    }

    private async Task RefreshProcessesAsync(string context, bool showProgress)
    {
        if (_busyOperation)
        {
            return;
        }

        _busyOperation = true;
        var watch = Stopwatch.StartNew();
        try
        {
            if (showProgress)
            {
                ShowProgress($"{context}: scanning running apps...", 15);
            }

            RefreshMemory();

            await ReloadProcessGroupsAsync();

            watch.Stop();
            StatusTextBlock.Text = $"Running apps refreshed in {watch.ElapsedMilliseconds} ms.";
            if (!string.Equals(context, "Manual refresh", StringComparison.OrdinalIgnoreCase) || watch.ElapsedMilliseconds >= 50)
            {
                _loggerService.Write($"WinUI refresh complete: context={context}; groups={_allProcessGroups.Count}; visible={ProcessGroups.Count}; selected={_selectedProcessNames.Count}; elapsedMs={watch.ElapsedMilliseconds}");
            }

            if (showProgress)
            {
                ShowProgress($"Loaded {ProcessGroups.Count} app group(s)", 100);
                await Task.Delay(120);
            }
        }
        catch (Exception ex)
        {
            StatusTextBlock.Text = $"Refresh failed: {ex.Message}";
            _loggerService.Write($"WinUI refresh failed: {ex}");
            await ShowMessageAsync("Refresh failed", ex.Message);
        }
        finally
        {
            HideProgress();
            _busyOperation = false;
        }
    }

    private void ApplyFilter()
    {
        var query = _searchText.Trim();

        // Compute the target visible set in order.
        var desired = new List<ProcessGroup>(_allProcessGroups.Count);
        foreach (var group in _allProcessGroups)
        {
            if (!string.IsNullOrWhiteSpace(query))
            {
                var match = group.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || group.ExeName.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || group.Publisher.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || group.RiskLabel.Contains(query, StringComparison.OrdinalIgnoreCase);

                if (!match)
                {
                    continue;
                }
            }

            desired.Add(group);
        }

        // Apply a minimal diff against the current ObservableCollection instead of
        // Clear()+Add() — that rebuilds every ListView container and is the slow path.
        // Removing stale rows and inserting new matches in place keeps containers alive
        // and lets the built-in list transitions animate only what actually changed.
        var desiredSet = new HashSet<ProcessGroup>(desired);

        for (var i = ProcessGroups.Count - 1; i >= 0; i--)
        {
            if (!desiredSet.Contains(ProcessGroups[i]))
            {
                ProcessGroups.RemoveAt(i);
            }
        }

        for (var i = 0; i < desired.Count; i++)
        {
            var target = desired[i];
            if (i < ProcessGroups.Count && ReferenceEquals(ProcessGroups[i], target))
            {
                continue;
            }

            // A row whose memory rank changed is already further down the list: take it
            // out first, or the insert below would leave it in the list twice.
            var currentIndex = IndexOfReference(ProcessGroups, target, i + 1);
            if (currentIndex >= 0)
            {
                ProcessGroups.RemoveAt(currentIndex);
            }

            ProcessGroups.Insert(i, target);
        }

        while (ProcessGroups.Count > desired.Count)
        {
            ProcessGroups.RemoveAt(ProcessGroups.Count - 1);
        }

        _ = AnimateProcessCountAsync(_allProcessGroups.Count);
    }

    private static int IndexOfReference(IList<ProcessGroup> list, ProcessGroup item, int startIndex)
    {
        for (var i = startIndex; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i], item))
            {
                return i;
            }
        }

        return -1;
    }

    private int _displayedProcessCount;
    private int _processCountAnimVersion;

    // Count-up/down animation for the Running apps stat. A version stamp cancels any
    // in-flight animation when a newer one starts, so rapid refreshes never fight.
    private async Task AnimateProcessCountAsync(int target)
    {
        var version = ++_processCountAnimVersion;
        var start = _displayedProcessCount;
        if (start == target)
        {
            ProcessCountTextBlock.Text = target.ToString();
            return;
        }

        const int frames = 14;
        for (var i = 1; i <= frames; i++)
        {
            if (version != _processCountAnimVersion)
            {
                return;
            }

            var t = i / (double)frames;
            var eased = 1d - Math.Pow(1d - t, 3d);
            _displayedProcessCount = (int)Math.Round(start + ((target - start) * eased));
            ProcessCountTextBlock.Text = _displayedProcessCount.ToString();
            await Task.Delay(14);
        }

        _displayedProcessCount = target;
        ProcessCountTextBlock.Text = target.ToString();
    }

    private MemoryInfo RefreshMemory()
    {
        var info = _memoryService.GetMemoryInfo();
        MemoryTextBlock.Text = info.Summary;
        ApplyMemoryBarColor(info.UsedPercent);
        _ = AnimateMemoryBarAsync(info.UsedPercent);
        return info;
    }

    // Free physical RAM before vs after a boost. Other apps keep allocating meanwhile, so
    // this is an honest estimate of what the boost handed back, not an exact figure.
    // Shown right after the boost, then updated by the re-check once Windows settles.
    private void ShowBoostGain(ulong availableBefore, MemoryInfo after, bool settled)
    {
        if (availableBefore == 0 || after.TotalBytes == 0)
        {
            return;
        }

        var freed = (long)after.AvailableBytes - (long)availableBefore;
        var label = _boostChainCount > 1 ? "Back-to-back boosts freed" : "Last boost freed";
        LastBoostTextBlock.Text = freed >= 16L * 1024 * 1024
            ? $"{label} \u2248 {FormatBytes(freed)}"
            : "Last boost: no measurable change in free RAM";
        LastBoostTextBlock.Visibility = Visibility.Visible;
        _loggerService.WritePerformance($"Boost RAM gain ({(settled ? "settled" : "immediate")}; chain={_boostChainCount}): availableBefore={FormatBytes((long)availableBefore)}; availableAfter={FormatBytes((long)after.AvailableBytes)}; freed={FormatBytes(Math.Max(0, freed))}");
    }

    private string FreedSuffix(ulong availableBefore, MemoryInfo after)
    {
        var freed = (long)after.AvailableBytes - (long)availableBefore;
        if (availableBefore == 0 || freed < 16L * 1024 * 1024)
        {
            return string.Empty;
        }

        return _boostChainCount > 1
            ? $" Freed \u2248 {FormatBytes(freed)} RAM together with the boost just before."
            : $" Freed \u2248 {FormatBytes(freed)} RAM.";
    }

    // Green while comfortable, amber under pressure, red when critical — an instant
    // visual read on whether a boost is worth running.
    private void ApplyMemoryBarColor(double usedPercent)
    {
        var color = usedPercent >= 85d
            ? Windows.UI.Color.FromArgb(255, 0xEF, 0x44, 0x44)
            : usedPercent >= 60d
                ? Windows.UI.Color.FromArgb(255, 0xF5, 0x9E, 0x0B)
                : Windows.UI.Color.FromArgb(255, 0x22, 0xC5, 0x5E);

        if (MemoryBar.Foreground is SolidColorBrush brush && brush.Color == color)
        {
            return;
        }

        MemoryBar.Foreground = new SolidColorBrush(color);
    }

    private async Task AnimateMemoryBarAsync(double target)
    {
        var start = MemoryBar.Value;
        var delta = target - start;
        if (Math.Abs(delta) < 0.5d)
        {
            MemoryBar.Value = target;
            return;
        }

        const int frames = 16;
        for (var i = 1; i <= frames; i++)
        {
            var t = i / (double)frames;
            var eased = 1d - Math.Pow(1d - t, 3d);
            MemoryBar.Value = start + (delta * eased);
            await Task.Delay(10);
        }
        MemoryBar.Value = target;
    }

    private void ProcessGroup_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_syncingSelection || e.PropertyName != nameof(ProcessGroup.IsSelected) || sender is not ProcessGroup group)
        {
            return;
        }

        if (group.IsSelected)
        {
            _selectedProcessNames.Add(group.ExeName);
            AddSelectedAppItem(group);
        }
        else
        {
            _selectedProcessNames.Remove(group.ExeName);
            RemoveSelectedAppItem(group.ExeName);
        }

        UpdateSelectionCounts();
    }

    // Insert a single chip in the right place (sorted by memory, then name)
    // instead of clearing and rebuilding the whole sidebar collection.
    private void AddSelectedAppItem(ProcessGroup group)
    {
        var existing = SelectedApps.FirstOrDefault(a => string.Equals(a.ExeName, group.ExeName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            return;
        }

        var item = new SelectedAppItem(
            group.DisplayName,
            group.ExeName,
            BuildChipSubtitle(group));

        var insertIndex = 0;
        while (insertIndex < SelectedApps.Count)
        {
            var current = _allProcessGroups.FirstOrDefault(g => string.Equals(g.ExeName, SelectedApps[insertIndex].ExeName, StringComparison.OrdinalIgnoreCase));
            var currentWeight = current?.MemoryBytes ?? 0;
            if (group.MemoryBytes > currentWeight)
            {
                break;
            }

            insertIndex++;
        }

        SelectedApps.Insert(insertIndex, item);
    }

    private void RemoveSelectedAppItem(string exeName)
    {
        var existing = SelectedApps.FirstOrDefault(a => string.Equals(a.ExeName, exeName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            SelectedApps.Remove(existing);
        }
    }

    private void UpdateSelectionCounts()
    {
        var running = 0;
        long reclaimableBytes = 0;
        foreach (var group in _allProcessGroups)
        {
            if (_selectedProcessNames.Contains(group.ExeName))
            {
                running++;

                // Apps that come straight back don't free memory for long; leave them out.
                if (!group.Respawns)
                {
                    reclaimableBytes += group.MemoryBytes;
                }
            }
        }

        var total = _selectedProcessNames.Count;
        var text = total == 0 ? "0 selected" : $"{running} active / {total} apps";
        SelectedTextBlock.Text = text;
        SelectedPanelTextBlock.Text = text;

        // Estimated RAM the boost would free right now — the number gamers care about.
        if (reclaimableBytes > 0)
        {
            SelectedReclaimTextBlock.Text = $"\u2248 {FormatBytes(reclaimableBytes)} reclaimable";
            SelectedReclaimTextBlock.Visibility = Visibility.Visible;
        }
        else
        {
            SelectedReclaimTextBlock.Visibility = Visibility.Collapsed;
        }
    }

    // Full rebuild — used after bulk operations (refresh, Safe/Extreme/Aggressive
    // Select, Load XML) where many items change at once. Single toggles use the
    // incremental Add/Remove path above instead.
    private void UpdateSelectionSummary()
    {
        SelectedApps.Clear();

        var selectedGroups = _allProcessGroups
            .Where(g => _selectedProcessNames.Contains(g.ExeName))
            .OrderByDescending(g => g.MemoryBytes)
            .ThenBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var group in selectedGroups)
        {
            SelectedApps.Add(new SelectedAppItem(
                group.DisplayName,
                group.ExeName,
                BuildChipSubtitle(group)));
        }

        UpdateSelectionCounts();

        _syncingSelection = true;
        try
        {
            foreach (var group in _allProcessGroups)
            {
                var shouldBeSelected = _selectedProcessNames.Contains(group.ExeName) && group.CanSelect;
                if (group.IsSelected != shouldBeSelected)
                {
                    group.IsSelected = shouldBeSelected;
                }
            }
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    private void SetSelection(IEnumerable<string> executableNames, string mode)
    {
        _selectedProcessNames.Clear();

        // Round-trip rule: anything the user can manually tick in the UI must survive
        // save -> load. Only hard-blocked (protected) names are refused, matching the
        // manual selection rules exactly. Safe/Extreme/Aggressive stay unaffected —
        // their input lists are already pre-filtered before reaching here.
        var skippedProtected = 0;
        foreach (var exe in executableNames)
        {
            var name = SafetyRules.NormaliseProcessName(exe);
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            if (SafetyRules.IsBlocked(name))
            {
                skippedProtected++;
                continue;
            }

            _selectedProcessNames.Add(name);
        }

        UpdateSelectionSummary();
        ApplyFilter();

        var running = _allProcessGroups.Count(g => _selectedProcessNames.Contains(g.ExeName));
        var summary = $"{mode}: {_selectedProcessNames.Count} selected, {running} currently running.";
        if (skippedProtected > 0)
        {
            summary += $" Skipped {skippedProtected} protected entr{(skippedProtected == 1 ? "y" : "ies")}.";
        }

        ProfileStatusTextBlock.Text = summary;

        // Logging a bulk selection can write hundreds of lines. Snapshot the data and
        // write it off the UI thread so Safe/Extreme/Aggressive Select stay instant.
        var selectedSnapshot = _selectedProcessNames.ToArray();
        var groupSnapshot = _allProcessGroups.ToArray();
        _ = Task.Run(() => _loggerService.WriteSelection($"WinUI {mode}", selectedSnapshot, groupSnapshot));
    }

    private void ToggleProcess(ProcessGroup group)
    {
        if (_busyOperation)
        {
            StatusTextBlock.Text = "Please wait for the current operation to finish.";
            return;
        }

        if (!group.CanSelect)
        {
            StatusTextBlock.Text = $"{group.DisplayName} is protected and cannot be selected.";
            return;
        }

        group.IsSelected = !group.IsSelected;
        StatusTextBlock.Text = group.IsSelected ? $"Selected {group.DisplayName}." : $"Removed {group.DisplayName}.";
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshProcessesAsync("Manual refresh", true);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchText = SearchBox.Text;

        // Debounce: only re-filter once the user pauses typing. This avoids a full
        // list teardown/rebuild on every keystroke, which is the costly part.
        _searchDebounceTimer ??= CreateSearchDebounceTimer();
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private DispatcherTimer CreateSearchDebounceTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            ApplyFilter();
        };
        return timer;
    }

    private void ProcessCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ProcessGroup group })
        {
            ToggleProcess(group);
        }
    }

    private void ProcessRowButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ProcessGroup group })
        {
            ToggleProcess(group);
        }
    }

    private void RemoveSelectedApp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SelectedAppItem item })
        {
            _selectedProcessNames.Remove(item.ExeName);
            RemoveSelectedAppItem(item.ExeName);
            UpdateSelectionCounts();

            // Untick the matching row without rebuilding the whole list.
            var group = _allProcessGroups.FirstOrDefault(g => string.Equals(g.ExeName, item.ExeName, StringComparison.OrdinalIgnoreCase));
            if (group is not null && group.IsSelected)
            {
                _syncingSelection = true;
                try { group.IsSelected = false; }
                finally { _syncingSelection = false; }
            }

            StatusTextBlock.Text = $"Removed {item.DisplayName}.";
        }
    }

    private void SelectRecommendedButton_Click(object sender, RoutedEventArgs e)
    {
        SetSelection(_allProcessGroups
            .Where(p => p.CanSelect && SafetyRules.IsRecommendedForGamingBoost(p.ExeName))
            .Select(p => p.ExeName), "Safe Select");
    }

    private void ExtremeSelectButton_Click(object sender, RoutedEventArgs e)
    {
        SetSelection(_allProcessGroups
            .Where(p => p.CanSelect && SafetyRules.IsExtremeRecommendedForGamingBoost(p.ExeName))
            .Select(p => p.ExeName), "Extreme Select");
    }

    private void AggressiveSelectButton_Click(object sender, RoutedEventArgs e)
    {
        SetSelection(_allProcessGroups
            .Where(p => p.CanSelect && SafetyRules.IsAggressiveRecommendedForGamingBoost(p.ExeName))
            .Select(p => p.ExeName), "Aggressive Select");
    }

    private void ClearSelectionButton_Click(object sender, RoutedEventArgs e)
    {
        _selectedProcessNames.Clear();
        UpdateSelectionSummary();
        ApplyFilter();
        ProfileStatusTextBlock.Text = "Selection cleared.";
        StatusTextBlock.Text = "Selection cleared.";
    }

    private async void PreviewButton_Click(object sender, RoutedEventArgs e)
    {
        var running = _allProcessGroups
            .Where(p => _selectedProcessNames.Contains(p.ExeName))
            .OrderByDescending(p => p.MemoryBytes)
            .ToList();

        var body = running.Count == 0
            ? "No selected apps are currently running."
            : string.Join(Environment.NewLine, running.Take(40).Select(p => $"• {p.DisplayName} ({p.ExeName}) - {p.MemoryText}"));

        await ShowMessageAsync("Preview Boost", body);
    }

    private async void BoostButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busyOperation)
        {
            return;
        }

        if (DateTime.UtcNow - _lastBoostFinishedUtc < BoostCooldown)
        {
            StatusTextBlock.Text = "Boost just finished; ignored the extra click.";
            return;
        }

        AnimateBoostButtonPress();

        var runningTargets = _allProcessGroups
            .Where(p => _selectedProcessNames.Contains(p.ExeName))
            .ToList();

        if (runningTargets.Count == 0)
        {
            await ShowMessageAsync("Nothing to boost", "No selected apps are currently running.");
            return;
        }

        var elevated = AdminService.IsCurrentProcessElevated();
        if (!elevated && !_continueWithoutAdmin)
        {
            var adminChoice = await ShowConfirmAsync(
                "Run as administrator?",
                "Mem-Booster is currently in Standard mode. Some elevated apps may refuse to close, and app services can't be stopped. Relaunch as administrator now?",
                "Relaunch",
                "Continue");
            if (!adminChoice)
            {
                _continueWithoutAdmin = true; // Don't ask again this session.
            }
            else
            {
                try
                {
                    _profileService.SaveLocalProfile(_selectedProcessNames, _selectedServiceKeys, _autoStopServices);
                    if (AdminService.RelaunchAsAdministrator())
                    {
                        Close();
                    }
                }
                catch (Exception ex)
                {
                    await ShowMessageAsync("Admin relaunch failed", ex.Message);
                }

                return;
            }
        }

        // Selected apps that run as Windows services get stopped through the Service
        // Control Manager instead of killed: a killed service is restarted by Windows
        // within seconds, a stopped one stays stopped. Needs admin, so only when elevated.
        var selectionForServices = _selectedProcessNames.ToArray();
        IReadOnlyList<AppServiceTarget> appServices = Array.Empty<AppServiceTarget>();
        if (elevated)
        {
            try
            {
                appServices = await Task.Run(() => _serviceControlService.FindServicesForApps(selectionForServices));
            }
            catch (Exception ex)
            {
                _loggerService.WriteServices($"App service lookup failed: {ex.Message}");
            }
        }

        // Apps tagged Respawns come straight back when closed, so closing them only causes
        // churn (e.g. the Start menu flickering). They're trimmed instead: memory paged
        // out, app left running. A service-backed app is never in this set: stopping its
        // service is what keeps it closed.
        var serviceExeSet = new HashSet<string>(appServices.Select(t => t.ExeName), StringComparer.OrdinalIgnoreCase);
        var respawnSkipSet = new HashSet<string>(
            runningTargets.Where(p => p.Respawns && !serviceExeSet.Contains(p.ExeName)).Select(p => p.ExeName),
            StringComparer.OrdinalIgnoreCase);
        var closableTargets = runningTargets.Where(p => !respawnSkipSet.Contains(p.ExeName)).ToList();

        var unseenServices = appServices.Where(t => !_acknowledgedAppServices.Contains(t.ServiceName)).ToList();
        if (!_boostWarningAcknowledged || unseenServices.Count > 0)
        {
            var selectedMemory = closableTargets.Sum(p => p.MemoryBytes);
            var warning = closableTargets.Count > 0
                ? $"Mem-Booster will close {closableTargets.Count} selected running app group(s).{Environment.NewLine}{Environment.NewLine}" +
                  $"Memory in use by these apps: about {FormatBytes(selectedMemory)}{Environment.NewLine}{Environment.NewLine}"
                : string.Empty;

            if (respawnSkipSet.Count > 0)
            {
                warning += $"{respawnSkipSet.Count} selected app(s) marked Respawns will be trimmed instead of closed: Windows restarts them " +
                           $"straight away, so their memory is paged out and the apps keep running.{Environment.NewLine}{Environment.NewLine}";
            }

            if (appServices.Count > 0)
            {
                var names = string.Join(", ", appServices.Select(t => t.DisplayName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
                warning += $"{appServices.Count} of these run as Windows services ({names}). They'll be stopped properly so Windows " +
                           $"doesn't restart them. Use Restore Services to bring them back.{Environment.NewLine}{Environment.NewLine}";
            }

            warning += "Save your work first. Heavy boost may stop background sync, helpers, web views, editors or work apps. " +
                       "Restart Windows after gaming if you want the normal background-app state back.";

            var accepted = await ShowTimedWarningAsync("Boost Now Warning", warning, 5);
            if (!accepted)
            {
                StatusTextBlock.Text = "Boost cancelled.";
                return;
            }

            _boostWarningAcknowledged = true;
            foreach (var target in appServices)
            {
                _acknowledgedAppServices.Add(target.ServiceName);
            }
        }

        _busyOperation = true;
        _operationWatch.Restart();
        AnimateBoostGlow();
        StartServiceScan(); // Fresh Gaming Mode scan runs alongside the boost.
        var boostCompleted = false;

        try
        {
            ShowProgress("Preparing boost...", 10);
            var availableNow = _memoryService.GetMemoryInfo().AvailableBytes;
            if (_boostChainBaseline > 0 && DateTime.UtcNow - _lastBoostFinishedUtc < BoostChainWindow)
            {
                _boostChainCount++; // Follow-up boost: keep measuring from before the first one.
            }
            else
            {
                _boostChainBaseline = availableNow;
                _boostChainCount = 1;
            }

            var availableBefore = _boostChainBaseline;

            // Freeze the selection: the background work must never enumerate the live
            // HashSet while the UI thread could still change it.
            var targets = _selectedProcessNames.ToArray();
            var groupsBefore = _allProcessGroups.ToArray();

            // The before-boost CSV is diagnostics only — write it alongside the boost
            // instead of making the user wait for disk I/O before anything closes.
            var beforeSnapshotTask = Task.Run(() =>
            {
                try
                {
                    _loggerService.WriteProcessSnapshot("before-boost", groupsBefore, targets);
                }
                catch (Exception ex)
                {
                    _loggerService.Write($"WinUI before-boost snapshot failed: {ex.Message}");
                }
            });

            var fastBoost = FastBoostCheckBox.IsChecked == true;
            var smartClose = SmartCloseCheckBox.IsChecked == true && !fastBoost;
            var options = fastBoost
                ? new TerminationOptions(false, 0, 900)
                : new TerminationOptions(smartClose, 750, 1200);

            var serviceTrace = new LogBuffer();
            var traceLines = new LogBuffer();
            var serviceClosedExes = new List<string>();

            // Pass A, in parallel: stop app services while closing every other app.
            // Service exes are held back from this kill pass so it can't race the stop.
            var passATargets = targets
                .Where(n => !serviceExeSet.Contains(n) && !respawnSkipSet.Contains(n))
                .ToArray();

            ShowProgress(appServices.Count > 0
                ? $"Stopping {appServices.Count} app service(s) and closing apps..."
                : "Closing selected app process trees...", 40);

            var serviceTask = appServices.Count > 0
                ? Task.Run(() => (ServiceStopResult?)_serviceControlService.StopAppServices(appServices, line => serviceTrace.Add(line)))
                : Task.FromResult<ServiceStopResult?>(null);
            var killTask = passATargets.Length > 0
                ? Task.Run(() => _processService.KillProcessTreesByExecutableNames(passATargets, options, line => traceLines.Add($"WinUI boost: {line}")))
                : Task.FromResult(BoostResult.Empty);

            // Respawning apps: page their memory out instead of closing them.
            var trimTargets = respawnSkipSet.ToArray();
            var trimTask = trimTargets.Length > 0
                ? Task.Run(() => _processService.TrimWorkingSets(trimTargets, line => traceLines.Add($"WinUI boost (trim): {line}")))
                : Task.FromResult(TrimResult.Empty);

            await Task.WhenAll(serviceTask, killTask, trimTask);
            var serviceResult = serviceTask.Result;
            var result = killTask.Result;
            var trimResult = trimTask.Result;

            // Services still shutting down cleanly when the wait ended (e.g. Windows Search
            // flushing its index). Their processes are left to finish on their own.
            var stillStoppingNames = new HashSet<string>(
                serviceResult?.StillStoppingServiceNames ?? (IReadOnlyList<string>)Array.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);
            var stillStoppingExes = new HashSet<string>(
                appServices.Where(t => stillStoppingNames.Contains(t.ServiceName)).Select(t => t.ExeName),
                StringComparer.OrdinalIgnoreCase);

            if (serviceResult is not null)
            {
                // A still-stopping service's exe may be running at the re-check for a few
                // more seconds; leave it out so it isn't mistaken for a respawner.
                var stoppedNames = new HashSet<string>(serviceResult.StoppedServiceNames, StringComparer.OrdinalIgnoreCase);
                serviceClosedExes.AddRange(appServices
                    .Where(t => stoppedNames.Contains(t.ServiceName) && !stillStoppingNames.Contains(t.ServiceName))
                    .Select(t => t.ExeName));
                RestoreServicesButton.IsEnabled = _serviceControlService.HasStoppedServices();
            }

            // Pass B: now that services are done, close anything still running under a
            // service exe name — a same-name tray app (e.g. Everything.exe) or a service
            // that refused to stop. A service that is still stopping is not killed: that
            // risks its data and can make Windows restart it.
            var passBTargets = serviceExeSet.Where(exe => !stillStoppingExes.Contains(exe)).ToArray();
            foreach (var exe in stillStoppingExes)
            {
                traceLines.Add($"WinUI boost (pass B): left {exe} alone while its service finishes stopping");
            }

            if (passBTargets.Length > 0)
            {
                ShowProgress("Closing remaining app processes...", 65);
                var passB = await Task.Run(() => _processService.KillProcessTreesByExecutableNames(
                    passBTargets, options, line => traceLines.Add($"WinUI boost (pass B): {line}")));
                result = BoostResult.Combine(result, passB);
            }

            var selectedLabel = string.Join(", ", targets.OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
            var serviceResultForLog = serviceResult;
            _ = Task.Run(async () =>
            {
                await beforeSnapshotTask;
                _loggerService.WritePerformanceBatch(traceLines);
                _loggerService.WriteBoost(selectedLabel, result);
                if (serviceResultForLog is not null)
                {
                    _loggerService.WriteServicesBatch(serviceTrace);
                    _loggerService.WriteServicesBatch(serviceResultForLog.Messages
                        .Select(m => "  " + m)
                        .Prepend("Boost app services: " + serviceResultForLog.Summary));
                }
            });

            ShowProgress("Refreshing memory and running app list...", 80);
            var memoryAfter = await RefreshProcessesAfterBoostAsync();
            ShowBoostGain(availableBefore, memoryAfter, settled: false);

            ShowProgress("Boost complete.", 100);
            var serviceNote = serviceResult is { Stopped: > 0 }
                ? $" Stopped {serviceResult.Stopped} app service(s); use Restore Services to bring them back."
                : string.Empty;
            var respawnNote = trimResult.Trimmed > 0
                ? $" Trimmed {trimTargets.Length} respawning app(s) instead of closing them (\u2248 {FormatBytes(trimResult.BytesTrimmed)} paged out)."
                : respawnSkipSet.Count > 0
                    ? $" Left {respawnSkipSet.Count} respawning app(s) running (couldn't trim them)."
                    : string.Empty;
            StatusTextBlock.Text = $"Boost complete:{FreedSuffix(availableBefore, memoryAfter)} {result.Summary}.{serviceNote}{respawnNote} Re-checking in a few seconds...";
            ElapsedTextBlock.Text = $"{_operationWatch.Elapsed.TotalSeconds:0.0}s";

            // Re-scan shortly after so apps Windows restarts show up, and tag them.
            var closedThisBoost = result.ClosedExeNames.Concat(serviceClosedExes).ToArray();
            _ = CheckForRespawnsAsync(closedThisBoost, ++_boostVersion, availableBefore);
            boostCompleted = true;
        }
        catch (Exception ex)
        {
            StatusTextBlock.Text = $"Boost failed: {ex.Message}";
            _loggerService.Write($"WinUI boost failed: {ex}");
            await ShowMessageAsync("Boost failed", ex.Message);
        }
        finally
        {
            _operationWatch.Stop();
            await Task.Delay(150);
            HideProgress();
            _busyOperation = false;
            _lastBoostFinishedUtc = DateTime.UtcNow;
        }

        if (boostCompleted && !_isClosing)
        {
            await OfferGamingModeServicesAsync();
        }
    }

    private async Task CheckForRespawnsAsync(IReadOnlyCollection<string> closedExeNames, int version, ulong availableBefore)
    {
        if (closedExeNames.Count == 0)
        {
            return;
        }

        try
        {
            // Long enough for Windows service recovery and shell restarts to kick in.
            await Task.Delay(4000);

            // Wait briefly if the user started something else; give up rather than interfere.
            for (var attempt = 0; attempt < 3 && _busyOperation; attempt++)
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
                var memoryNow = RefreshMemory();
                await ReloadProcessGroupsAsync();
                ShowBoostGain(availableBefore, memoryNow, settled: true);
                var freedNote = FreedSuffix(availableBefore, memoryNow);

                var runningNow = new HashSet<string>(_allProcessGroups.Select(g => g.ExeName), StringComparer.OrdinalIgnoreCase);
                var cameBack = closedExeNames.Where(runningNow.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var newlyTagged = _respawnTracker.Update(closedExeNames, runningNow);

                foreach (var group in _allProcessGroups)
                {
                    if (_respawnTracker.IsRespawner(group.ExeName))
                    {
                        group.ApplyRespawnTag(true);
                    }
                }

                UpdateSelectionCounts();

                if (cameBack.Count == 0)
                {
                    StatusTextBlock.Text = $"Re-check: everything the boost closed has stayed closed.{freedNote}";
                }
                else
                {
                    var list = string.Join(", ", cameBack.Take(6)) + (cameBack.Count > 6 ? $" +{cameBack.Count - 6} more" : string.Empty);
                    StatusTextBlock.Text = $"Re-check: {cameBack.Count} app(s) came straight back ({list}). Marked as Respawns.{freedNote}";
                }

                var newlyText = newlyTagged.Count > 0 ? string.Join(", ", newlyTagged) : "none";
                _ = Task.Run(() => _loggerService.Write(
                    $"Respawn check: closed={closedExeNames.Count}; cameBack={cameBack.Count} [{string.Join(", ", cameBack)}]; newlyTagged={newlyText}"));
            }
            finally
            {
                _busyOperation = false;
            }
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Respawn check failed: {ex.Message}");
        }
    }

    private async Task<MemoryInfo> RefreshProcessesAfterBoostAsync()
    {
        var memory = RefreshMemory();
        await ReloadProcessGroupsAsync();

        var groupsAfter = _allProcessGroups.ToArray();
        var selectedAfter = _selectedProcessNames.ToArray();
        _ = Task.Run(() =>
        {
            try
            {
                _loggerService.WriteProcessSnapshot("after-boost", groupsAfter, selectedAfter);
            }
            catch (Exception ex)
            {
                _loggerService.Write($"WinUI after-boost snapshot failed: {ex.Message}");
            }
        });

        return memory;
    }

    private void SaveLocalButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedProcessNames.Count == 0)
        {
            StatusTextBlock.Text = "Nothing to save — select at least one app first.";
            return;
        }

        _profileService.SaveLocalProfile(_selectedProcessNames, _selectedServiceKeys, _autoStopServices);
        ProfileStatusTextBlock.Text = $"Current profile saved with {DescribeProfileContents()}.";
        StatusTextBlock.Text = "Current profile saved to this PC.";
    }

    private async void ExportXmlButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedProcessNames.Count == 0)
        {
            await ShowMessageAsync("Nothing to export", "Select at least one app before exporting a profile.");
            return;
        }

        try
        {
            var filePath = await PickSaveProfilePathAsync();
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return;
            }

            _profileService.SaveProfile(filePath, new ProfileData("Gaming Boost", _selectedProcessNames)
            {
                ServiceNames = _selectedServiceKeys.ToArray(),
                AutoStopServices = _autoStopServices
            });
            StatusTextBlock.Text = $"Profile exported ({_selectedProcessNames.Count} app(s)): {Path.GetFileName(filePath)}";
        }
        catch (Exception ex)
        {
            _loggerService.Write($"WinUI export profile failed: {ex}");
            await ShowMessageAsync("Export failed", ToUserError(ex));
        }
    }

    private async void LoadXmlButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var filePath = await PickOpenProfilePathAsync();
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return;
            }

            var profile = _profileService.LoadProfile(filePath);
            ApplyProfileServices(profile);
            SetSelection(profile.ExecutableNames, $"Loaded XML: {profile.Name}");
            StatusTextBlock.Text = $"Loaded profile: {Path.GetFileName(filePath)}";
        }
        catch (Exception ex)
        {
            _loggerService.Write($"WinUI load profile failed: {ex}");
            await ShowMessageAsync("Load failed", ToUserError(ex));
        }
    }


    private Task<string?> PickOpenProfilePathAsync()
    {
        try
        {
            _nativeDialogOpen = true;
            var path = NativeFileDialogService.ShowOpenXmlProfileDialog(WindowNative.GetWindowHandle(this));
            return Task.FromResult(path);
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Explorer profile open dialog failed: {ex}");
            throw new InvalidOperationException("The Explorer file picker could not open. " + ToUserError(ex), ex);
        }
        finally
        {
            _nativeDialogOpen = false;
            NoteInteraction();
        }
    }

    private Task<string?> PickSaveProfilePathAsync()
    {
        try
        {
            _nativeDialogOpen = true;
            var path = NativeFileDialogService.ShowSaveXmlProfileDialog(WindowNative.GetWindowHandle(this));
            return Task.FromResult(path);
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Explorer profile save dialog failed: {ex}");
            throw new InvalidOperationException("The Explorer file picker could not open. " + ToUserError(ex), ex);
        }
        finally
        {
            _nativeDialogOpen = false;
            NoteInteraction();
        }
    }

    private static string ToUserError(Exception ex)
    {
        if (!string.IsNullOrWhiteSpace(ex.Message))
        {
            return ex.Message;
        }

        return ex.ToString();
    }

    private async void DeviceOptimiseButton_Click(object sender, RoutedEventArgs e)
    {
        if (!AdminService.IsCurrentProcessElevated())
        {
            var relaunch = await ShowConfirmAsync(
                "Administrator mode recommended",
                "Device Optimise changes Windows settings and should be run as administrator.",
                "Relaunch",
                "Cancel");

            if (relaunch)
            {
                try
                {
                    if (AdminService.RelaunchAsAdministrator())
                    {
                        Close();
                    }
                }
                catch (Exception ex)
                {
                    await ShowMessageAsync("Admin relaunch failed", ex.Message);
                }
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
            "Selected Windows 11 gaming-session settings will be applied. Save work first. Use Revert Device Optimise to restore captured settings.",
            15);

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

            RevertDeviceOptimiseButton.IsEnabled = _deviceOptimizationService.HasActiveState();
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
        }
    }

    private async void RevertDeviceOptimiseButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_deviceOptimizationService.HasActiveState())
        {
            await ShowMessageAsync("Nothing to revert", "No Device Optimise state is currently captured.");
            return;
        }

        var accepted = await ShowTimedWarningAsync(
            "Revert Device Optimise",
            "Captured Windows setting values will be restored. Some changes may still require a restart to fully apply.",
            15);

        if (!accepted)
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

            RevertDeviceOptimiseButton.IsEnabled = _deviceOptimizationService.HasActiveState();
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
        }
    }

    private async void CheckUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        await CheckUpdatesAsync(silent: false);
    }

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
                ShowUpdateButtonState(settings.LatestReleaseVersion);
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

    private void ShowUpdateButtonState(string? latestVersion)
    {
        UpdateButton.Content = UpdateService.IsNewer(latestVersion, CurrentVersion)
            ? $"Update v{latestVersion}"
            : "Up to date";
    }

    private async Task CheckUpdatesAsync(bool silent)
    {
        try
        {
            var result = await _updateService.CheckLatestAsync(CurrentVersion);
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

            ShowUpdateButtonState(result.LatestVersion);
            _loggerService.Write($"Update check: running v{CurrentVersion}; latest GitHub release={(string.IsNullOrWhiteSpace(result.LatestVersion) ? "none" : "v" + result.LatestVersion)}");

            if (silent)
            {
                return;
            }

            if (result.IsUpdateAvailable)
            {
                var open = await ShowConfirmAsync(
                    "Update available",
                    $"v{result.LatestVersion} is available. You're running v{CurrentVersion}.",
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
                    ? $"No GitHub release was found yet. You're running v{CurrentVersion}."
                    : UpdateService.Compare(result.LatestVersion, CurrentVersion) < 0
                        ? $"You're running v{CurrentVersion}, which is newer than the latest GitHub release (v{result.LatestVersion})."
                        : $"You're on the latest version (v{CurrentVersion}).";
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

            UpdateButton.Content = "Update check failed";
            if (!silent)
            {
                await ShowMessageAsync("Update check failed", ex.Message);
            }
        }
    }

    private async void CollectDiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var package = _diagnosticsService.Collect(_appDataDirectory, CurrentVersion);
            StatusTextBlock.Text = $"Diagnostics created: {package}";
            await ShowMessageAsync("Diagnostics created", package);
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Diagnostics failed", ex.Message);
        }
    }

    private async void OpenLogsButton_Click(object sender, RoutedEventArgs e)
    {
        var logsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Mem-Booster",
            "logs");
        Directory.CreateDirectory(logsPath);
        await Launcher.LaunchFolderPathAsync(logsPath);
    }

    private async void OpenGithub_Click(object sender, RoutedEventArgs e)
    {
        await Launcher.LaunchUriAsync(new Uri(RepositoryUrl));
    }

    private async void RunAsAdminButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _profileService.SaveLocalProfile(_selectedProcessNames, _selectedServiceKeys, _autoStopServices);
            if (AdminService.RelaunchAsAdministrator())
            {
                Close();
            }
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Admin relaunch failed", ex.Message);
        }
    }

    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _isDarkTheme = !_isDarkTheme;
        var theme = _isDarkTheme ? "Dark" : "Light";
        _profileService.SaveThemePreference(theme);
        ApplyTheme(theme, animate: true);
        StatusTextBlock.Text = $"{theme} theme enabled.";
    }

    // ═══════════════════════════════════════════
    // SERVICES
    // ═══════════════════════════════════════════

    private async void StopServicesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busyOperation)
        {
            return;
        }

        if (!await EnsureElevatedAsync("Stop Services", "Stopping Windows services requires administrator rights."))
        {
            return;
        }

        var serviceTrace = new LogBuffer();
        var running = await Task.Run(() => _serviceControlService.GetStoppableRunningServices(line => serviceTrace.Add(line)));
        _ = Task.Run(() => _loggerService.WriteServicesBatch(serviceTrace));
        if (running.Count == 0)
        {
            await ShowMessageAsync("Nothing to stop", "None of the services Mem-Booster can safely stop are running right now.");
            return;
        }

        var choice = await ShowServicesDialogAsync(running, afterBoost: false);
        if (choice is null || choice.ServiceNames.Count == 0)
        {
            StatusTextBlock.Text = "Stop Services cancelled.";
            return;
        }

        RememberServiceChoice(choice);
        await StopChosenServicesAsync(choice.ServiceNames, showSummary: true);
    }

    // ═══════════════════════════════════════════
    // GAMING MODE (services step after a boost)
    // ═══════════════════════════════════════════
    // Services that interfere with gaming are checked in the background when the app
    // starts and again while each boost runs, so this step opens with no wait. Only
    // services on the allowlist that are running right now are shown. They are only
    // ever stopped, never disabled: Restore Services or a restart brings back the
    // normal workstation.

    private Task<IReadOnlyList<RunningServiceInfo>>? _serviceScanTask;
    private bool _gamingModeAdminPromptShown;

    private void StartServiceScan()
    {
        _serviceScanTask = Task.Run(() =>
        {
            var trace = new LogBuffer();
            var watch = Stopwatch.StartNew();
            var found = _serviceControlService.GetStoppableRunningServices(line => trace.Add(line));
            trace.Add($"Gaming Mode scan: {found.Count} stoppable service(s) running; elapsedMs={watch.ElapsedMilliseconds}");
            _loggerService.WriteServicesBatch(trace);
            return found;
        });
    }

    private async Task OfferGamingModeServicesAsync()
    {
        try
        {
            var running = _serviceScanTask is null
                ? Array.Empty<RunningServiceInfo>()
                : await _serviceScanTask;
            if (running.Count == 0 || _isClosing)
            {
                return;
            }

            if (!AdminService.IsCurrentProcessElevated())
            {
                // Ask once per session; a boost without admin is still a good boost.
                if (_gamingModeAdminPromptShown)
                {
                    return;
                }

                _gamingModeAdminPromptShown = true;
                if (_selectedProcessNames.Count > 0)
                {
                    _profileService.SaveLocalProfile(_selectedProcessNames, _selectedServiceKeys, _autoStopServices);
                }

                await EnsureElevatedAsync(
                    "Gaming Mode",
                    $"{running.Count} running Windows service(s) can interrupt gaming (search indexing, updates, telemetry). Stopping them needs administrator rights.");
                return;
            }

            if (_autoStopServices && _selectedServiceKeys.Count > 0)
            {
                // The profile says: stop my saved services without asking.
                var saved = running
                    .Where(r => _selectedServiceKeys.Contains(r.Candidate.ServiceName))
                    .Select(r => r.ServiceName)
                    .ToList();
                if (saved.Count > 0)
                {
                    await StopChosenServicesAsync(saved, showSummary: false);
                }

                return;
            }

            var choice = await ShowServicesDialogAsync(running, afterBoost: true);
            if (choice is null || choice.ServiceNames.Count == 0)
            {
                StatusTextBlock.Text += " Gaming Mode services skipped.";
                return;
            }

            RememberServiceChoice(choice);
            await StopChosenServicesAsync(choice.ServiceNames, showSummary: true);
        }
        catch (Exception ex)
        {
            _loggerService.WriteServices("Gaming Mode step failed: " + ex);
        }
    }

    // The ticked services become the profile's service selection; it's written to disk
    // when you save the profile (or export XML), exactly like app selections.
    private void RememberServiceChoice(ServiceChoice choice)
    {
        _selectedServiceKeys.Clear();
        foreach (var key in choice.CatalogKeys)
        {
            _selectedServiceKeys.Add(key);
        }

        _autoStopServices = choice.AutoStop && _selectedServiceKeys.Count > 0;
        ProfileStatusTextBlock.Text = $"Selection: {DescribeProfileContents()} (save the profile to keep it).";
    }

    private void ApplyProfileServices(ProfileData profile)
    {
        _selectedServiceKeys.Clear();
        foreach (var key in profile.ServiceNames)
        {
            _selectedServiceKeys.Add(key);
        }

        _autoStopServices = profile.AutoStopServices && _selectedServiceKeys.Count > 0;
    }

    private string DescribeProfileContents()
    {
        var text = $"{_selectedProcessNames.Count} app(s)";
        if (_selectedServiceKeys.Count > 0)
        {
            text += $" and {_selectedServiceKeys.Count} service(s){(_autoStopServices ? ", stopped automatically" : string.Empty)}";
        }

        return text;
    }

    private async Task StopChosenServicesAsync(IReadOnlyCollection<string> serviceNames, bool showSummary)
    {
        // The post-boost re-check may be running for a moment; wait for it rather than
        // dropping the user's choice.
        for (var waited = 0; _busyOperation && waited < 100 && !_isClosing; waited++)
        {
            await Task.Delay(100);
        }

        if (_busyOperation || _isClosing)
        {
            StatusTextBlock.Text = "Gaming Mode: busy, services not stopped. Try Stop Services in a moment.";
            return;
        }

        _busyOperation = true;
        try
        {
            ShowProgress($"Stopping {serviceNames.Count} service(s)...", 30);
            var serviceTrace = new LogBuffer();
            var result = await Task.Run(() => _serviceControlService.StopServices(serviceNames, line => serviceTrace.Add(line)));

            RestoreServicesButton.IsEnabled = _serviceControlService.HasStoppedServices();
            StatusTextBlock.Text = $"Gaming Mode: {result.Summary}. Restart Windows or press Restore Services to return to normal.";
            _ = Task.Run(() =>
            {
                _loggerService.WriteServicesBatch(serviceTrace);
                _loggerService.WriteServicesBatch(result.Messages.Select(m => "  " + m).Prepend("Gaming Mode: " + result.Summary));
            });

            ShowProgress("Services stopped.", 100);
            RefreshMemory();

            if (showSummary && (result.Stopped > 0 || result.Messages.Count > 0))
            {
                var details = result.Messages.Count > 0
                    ? $"\n\n{string.Join("\n", result.Messages.Take(12))}"
                    : string.Empty;
                await ShowMessageAsync(
                    "Gaming Mode on",
                    $"Stopped {result.Stopped} service(s) that interfere with gaming.{details}\n\n" +
                    "Nothing was disabled: restart Windows, or press Restore Services, to get your normal workstation back.");
            }
        }
        catch (Exception ex)
        {
            StatusTextBlock.Text = $"Stop Services failed: {ex.Message}";
            _loggerService.WriteServices("Stop failed: " + ex);
            await ShowMessageAsync("Stop Services failed", ex.Message);
        }
        finally
        {
            await Task.Delay(150);
            HideProgress();
            _busyOperation = false;
        }
    }

    private async void RestoreServicesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busyOperation)
        {
            return;
        }

        if (!_serviceControlService.HasStoppedServices())
        {
            RestoreServicesButton.IsEnabled = false;
            await ShowMessageAsync("Nothing to restore", "Mem-Booster has no stopped services on record.");
            return;
        }

        if (!await EnsureElevatedAsync("Restore Services", "Starting Windows services requires administrator rights."))
        {
            return;
        }

        _busyOperation = true;
        try
        {
            ShowProgress("Restoring services...", 30);
            var serviceTrace = new LogBuffer();
            var result = await Task.Run(() => _serviceControlService.RestoreServices(line => serviceTrace.Add(line)));

            RestoreServicesButton.IsEnabled = _serviceControlService.HasStoppedServices();
            StatusTextBlock.Text = result.Summary + ".";
            _ = Task.Run(() =>
            {
                _loggerService.WriteServicesBatch(serviceTrace);
                _loggerService.WriteServicesBatch(result.Messages.Select(m => "  " + m).Prepend(result.Summary));
            });

            ShowProgress("Services restored.", 100);

            if (result.Failed > 0 || result.Messages.Count > 0)
            {
                await ShowMessageAsync("Restore Services", $"{result.Summary}\n\n{string.Join("\n", result.Messages.Take(12))}");
            }
        }
        catch (Exception ex)
        {
            StatusTextBlock.Text = $"Restore Services failed: {ex.Message}";
            _loggerService.WriteServices("Restore failed: " + ex);
            await ShowMessageAsync("Restore Services failed", ex.Message);
        }
        finally
        {
            await Task.Delay(150);
            HideProgress();
            _busyOperation = false;
        }
    }

    private async Task<bool> EnsureElevatedAsync(string feature, string reason)
    {
        if (AdminService.IsCurrentProcessElevated())
        {
            return true;
        }

        var relaunch = await ShowConfirmAsync(
            "Administrator mode required",
            $"{reason} Relaunch Mem-Booster as administrator to use {feature}?",
            "Relaunch",
            "Cancel");

        if (relaunch)
        {
            try
            {
                if (AdminService.RelaunchAsAdministrator())
                {
                    Close();
                }
            }
            catch (Exception ex)
            {
                await ShowMessageAsync("Admin relaunch failed", ex.Message);
            }
        }

        return false;
    }

    private sealed record ServiceChoice(IReadOnlyList<string> ServiceNames, IReadOnlyList<string> CatalogKeys, bool AutoStop);

    private async Task<ServiceChoice?> ShowServicesDialogAsync(IReadOnlyList<RunningServiceInfo> services, bool afterBoost)
    {
        // Pre-tick what the profile saved; with nothing saved, tick the biggest-impact tier.
        var useSaved = _selectedServiceKeys.Count > 0;
        bool IsPreselected(RunningServiceInfo s) => useSaved
            ? _selectedServiceKeys.Contains(s.Candidate.ServiceName)
            : s.Candidate.DefaultSelected;

        var checks = new List<(CheckBox Box, RunningServiceInfo Service)>();
        var panel = new StackPanel { Spacing = 8 };

        panel.Children.Add(new TextBlock
        {
            Text = (afterBoost ? "Boost done. " : string.Empty) +
                   "These running services can interrupt gaming with background disk, CPU or network activity. " +
                   "They're only stopped, never disabled: restart Windows or press Restore Services to get your normal workstation back.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Opacity = 0.85
        });

        var selectAll = new CheckBox
        {
            Content = "Select all",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 0)
        };
        panel.Children.Add(selectAll);

        ServiceTier? currentTier = null;
        foreach (var service in services)
        {
            if (currentTier != service.Candidate.Tier)
            {
                currentTier = service.Candidate.Tier;
                panel.Children.Add(new TextBlock
                {
                    Text = currentTier == ServiceTier.Recommended
                        ? "Biggest gaming impact"
                        : "Situational: you lose the feature until restored",
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Margin = new Thickness(0, 10, 0, 0)
                });
            }

            var check = new CheckBox
            {
                Content = service.Candidate.FriendlyName,
                IsChecked = IsPreselected(service)
            };
            ToolTipService.SetToolTip(check, $"{service.ServiceName} ({service.DisplayName})");

            checks.Add((check, service));
            panel.Children.Add(check);
            panel.Children.Add(new TextBlock
            {
                Text = service.Candidate.Description,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Margin = new Thickness(28, -8, 0, 2)
            });
        }

        // Select all <-> individual boxes, kept in step without feedback loops.
        var syncing = false;
        void SyncSelectAll()
        {
            if (syncing)
            {
                return;
            }

            syncing = true;
            var ticked = checks.Count(c => c.Box.IsChecked == true);
            selectAll.IsChecked = ticked == checks.Count ? true : ticked == 0 ? false : null;
            syncing = false;
        }

        void SetAll(bool value)
        {
            if (syncing)
            {
                return;
            }

            syncing = true;
            foreach (var c in checks)
            {
                c.Box.IsChecked = value;
            }

            syncing = false;
        }

        selectAll.Checked += (_, _) => SetAll(true);
        selectAll.Unchecked += (_, _) => SetAll(false);
        foreach (var c in checks)
        {
            c.Box.Checked += (_, _) => SyncSelectAll();
            c.Box.Unchecked += (_, _) => SyncSelectAll();
        }

        SyncSelectAll();

        var autoStop = new CheckBox
        {
            Content = "Stop my saved services after every boost without asking",
            IsChecked = _autoStopServices,
            Margin = new Thickness(0, 12, 0, 0)
        };
        panel.Children.Add(autoStop);
        panel.Children.Add(new TextBlock
        {
            Text = "Your ticks are kept with your apps: Save Current Profile or Export XML to keep them for next time.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Opacity = 0.7
        });

        var dialog = new ContentDialog
        {
            Title = afterBoost
                ? $"Gaming Mode: {services.Count} service(s) can interrupt gaming"
                : $"Stop Services ({services.Count} running)",
            Content = new ScrollViewer { Content = panel, MaxHeight = 560 },
            PrimaryButtonText = "Stop selected",
            CloseButtonText = afterBoost ? "Skip" : "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot
        };

        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary)
        {
            return null;
        }

        var chosen = checks.Where(c => c.Box.IsChecked == true).Select(c => c.Service).ToList();
        return new ServiceChoice(
            chosen.Select(c => c.ServiceName).ToList(),
            chosen.Select(c => c.Candidate.ServiceName).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            autoStop.IsChecked == true);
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
        ProgressPanel.Visibility = Visibility.Visible;
        OperationProgress.Value = Math.Clamp(value, 0, 100);
        OperationProgressText.Text = message;
        if (_operationWatch.IsRunning)
        {
            ElapsedTextBlock.Text = $"{_operationWatch.Elapsed.TotalSeconds:0.0}s";
        }
    }

    private void HideProgress()
    {
        ProgressPanel.Visibility = Visibility.Collapsed;
        OperationProgress.Value = 0;
        OperationProgressText.Text = string.Empty;
    }

    private static string FormatBytes(long bytes)
    {
        var mb = bytes / 1024d / 1024d;
        return mb >= 1024 ? $"{mb / 1024d:0.0} GB" : $"{mb:0} MB";
    }
}
