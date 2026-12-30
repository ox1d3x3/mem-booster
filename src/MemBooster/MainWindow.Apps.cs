using System.ComponentModel;
using System.Diagnostics;
using MemBooster.Models;
using MemBooster.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace MemBooster;

// The running-apps list, search, selection and the memory readout.
public sealed partial class MainWindow
{
    private readonly HashSet<string> _selectedNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ProcessGroup> _allGroups = new();
    private bool _syncingSelection;
    private string _searchText = string.Empty;
    private DispatcherTimer? _searchTimer;

    private async Task RefreshAppsAsync(string context)
    {
        if (_busyOperation)
        {
            return;
        }

        _busyOperation = true;
        var watch = Stopwatch.StartNew();
        try
        {
            RefreshMemory();
            _activity = NoActivity;
            await ReloadGroupsAsync();
            StatusTextBlock.Text = $"{_allGroups.Count} running apps found in {watch.ElapsedMilliseconds} ms.";
            _loggerService.Write($"Refresh: context={context}; groups={_allGroups.Count}; selected={_selectedNames.Count}; elapsedMs={watch.ElapsedMilliseconds}");
        }
        catch (Exception ex)
        {
            StatusTextBlock.Text = $"Refresh failed: {ex.Message}";
            _loggerService.Write($"Refresh failed: {ex}");
        }
        finally
        {
            _busyOperation = false;
        }
    }

    // The one scan-and-merge path. Rows are updated in place and reused by exe name, so a
    // refresh only touches the rows that changed.
    private async Task ReloadGroupsAsync()
    {
        var snapshots = await Task.Run(() => _processService.GetProcessGroups());
        var previous = _allGroups.ToDictionary(g => g.ExeName, StringComparer.OrdinalIgnoreCase);

        _syncingSelection = true;
        try
        {
            _allGroups.Clear();
            foreach (var snapshot in snapshots) // Already sorted by memory, then name.
            {
                if (!previous.Remove(snapshot.ExeName, out var group))
                {
                    group = new ProcessGroup(snapshot.ExeName);
                    group.PropertyChanged += Group_PropertyChanged;
                }

                group.UpdateFrom(snapshot, _selectedNames.Contains(snapshot.ExeName));
                group.ApplyRespawnTag(_respawnTracker.IsRespawner(snapshot.ExeName));
                group.ActivityText = _activity.TryGetValue(snapshot.ExeName, out var activity) ? activity.Text : string.Empty;
                _allGroups.Add(group);
            }

            if (_activity.Count > 0) // Right after "Find hogs": busiest first, then by memory.
            {
                var ranked = _allGroups.OrderByDescending(g => _activity.TryGetValue(g.ExeName, out var a) ? a.Score : 0).ToList();
                _allGroups.Clear();
                _allGroups.AddRange(ranked);
            }

            foreach (var gone in previous.Values)
            {
                gone.PropertyChanged -= Group_PropertyChanged;
            }
        }
        finally
        {
            _syncingSelection = false;
        }

        ApplyFilter();
        UpdateSelectionSummary();
        _ = ResolvePublishersAsync(); // The list is already on screen; names fill in after.
    }

    private async Task ResolvePublishersAsync()
    {
        if (!_processService.HasPendingPublishers)
        {
            return;
        }

        try
        {
            var resolved = await Task.Run(() => _processService.ResolvePendingPublishers());
            if (resolved.Count == 0 || _isClosing)
            {
                return;
            }

            foreach (var group in _allGroups)
            {
                if (resolved.TryGetValue(group.ExeName, out var publisher))
                {
                    group.Publisher = publisher;
                }
            }

            if (_searchText.Length > 0)
            {
                ApplyFilter(); // Publisher is searchable.
            }
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Publisher lookup failed: {ex.Message}");
        }
    }

    private void ApplyFilter()
    {
        var query = _searchText;
        var selectedOnly = SelectedOnlyToggle.IsChecked == true;
        var visible = _allGroups
            .Where(g => !selectedOnly || g.IsSelected)
            .Where(g => query.Length == 0
                        || g.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || g.ExeName.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || g.Publisher.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || g.RiskLabel.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();

        ListDiff.Apply(ProcessGroups, visible);
        ListTitleTextBlock.Text = visible.Count == _allGroups.Count
            ? $"App ({visible.Count})"
            : $"App ({visible.Count} of {_allGroups.Count})";
    }

    private void Group_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_syncingSelection || e.PropertyName != nameof(ProcessGroup.IsSelected) || sender is not ProcessGroup group)
        {
            return;
        }

        if (group.IsSelected)
        {
            _selectedNames.Add(group.ExeName);
        }
        else
        {
            _selectedNames.Remove(group.ExeName);
        }

        UpdateSelectionSummary();
    }

    private void UpdateSelectionSummary()
    {
        var running = 0;
        long reclaimable = 0;
        foreach (var group in _allGroups)
        {
            if (!group.IsSelected)
            {
                continue;
            }

            running++;
            if (!group.Respawns) // Comes straight back, so it doesn't free memory for long.
            {
                reclaimable += group.MemoryBytes;
            }
        }

        var one = running == 1;
        ReclaimTextBlock.Text = _selectedNames.Count == 0
            ? "Nothing ticked yet"
            : running == 0
                ? "None of them are running"
                : $"{running} {(one ? "app" : "apps")}, about {FormatBytes(reclaimable)}";
        SelectionTextBlock.Text = _selectedNames.Count == 0
            ? "Tick apps below, or start with a quick pick."
            : _autoStopServices
                ? _selectedServiceKeys.Count > 0 ? $"Plus {_selectedServiceKeys.Count} service(s). Tick or untick below." : "Services are left alone. Tick or untick below."
                : "You're asked about services afterwards. Tick or untick below.";
        UpdateListState();
    }

    /// <summary>Replaces the selection. Anything you can tick by hand is accepted; only protected apps are refused.</summary>
    private void SetSelection(IEnumerable<string> exeNames, string source)
    {
        var refused = 0;
        _selectedNames.Clear();
        foreach (var name in exeNames.Select(SafetyRules.NormaliseProcessName).Where(n => n.Length > 0))
        {
            if (SafetyRules.IsBlocked(name))
            {
                refused++;
            }
            else
            {
                _selectedNames.Add(name);
            }
        }

        SyncRowsToSelection();
        StatusTextBlock.Text = $"{source}: {_selectedNames.Count} app(s) selected." +
                               (refused > 0 ? $" {refused} protected app(s) left out." : string.Empty);

        // Can be hundreds of lines, so it's written off the UI thread from copies.
        var names = _selectedNames.ToArray();
        var groups = _allGroups.ToArray();
        _ = Task.Run(() => _loggerService.WriteSelection(source, names, groups));
    }

    private void SyncRowsToSelection()
    {
        _syncingSelection = true;
        try
        {
            foreach (var group in _allGroups)
            {
                group.IsSelected = _selectedNames.Contains(group.ExeName);
            }
        }
        finally
        {
            _syncingSelection = false;
        }

        ApplyFilter();
        UpdateSelectionSummary();
    }

    private void ProcessesList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not ProcessGroup group)
        {
            return;
        }

        if (!group.CanSelect)
        {
            StatusTextBlock.Text = $"{group.DisplayName} is protected: {group.RiskDescription}";
            return;
        }

        if (!_busyOperation)
        {
            group.IsSelected = !group.IsSelected;
        }
    }

    private void QuickSelect(string mode, Func<string, bool> rule) =>
        SetSelection(_allGroups.Where(g => g.CanSelect && rule(g.ExeName)).Select(g => g.ExeName), $"{mode} select");

    private void SelectRecommendedButton_Click(object sender, RoutedEventArgs e) =>
        QuickSelect("Safe", SafetyRules.IsRecommendedForGamingBoost);

    private void ExtremeSelectButton_Click(object sender, RoutedEventArgs e) =>
        QuickSelect("Extreme", SafetyRules.IsExtremeRecommendedForGamingBoost);

    private void AggressiveSelectButton_Click(object sender, RoutedEventArgs e) =>
        QuickSelect("Aggressive", SafetyRules.IsAggressiveRecommendedForGamingBoost);

    private void ClearSelectionButton_Click(object sender, RoutedEventArgs e)
    {
        _selectedNames.Clear();
        SyncRowsToSelection();
        StatusTextBlock.Text = "Selection cleared.";
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e) => await RefreshAppsAsync("Manual refresh");

    private void SelectedOnlyToggle_Click(object sender, RoutedEventArgs e) => ApplyFilter();

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        // Filter once typing pauses rather than on every key.
        if (_searchTimer is null)
        {
            _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
            _searchTimer.Tick += (_, _) =>
            {
                _searchTimer.Stop();
                _searchText = SearchBox.Text.Trim();
                ApplyFilter();
            };
        }

        _searchTimer.Stop();
        _searchTimer.Start();
    }

    // The accent colour while comfortable, amber under pressure, red when critical.
    private MemoryInfo RefreshMemory()
    {
        var info = _memoryService.GetMemoryInfo();
        MemoryTextBlock.Text = "Memory " + info.Summary;

        var color = info.UsedPercent >= 85
            ? Windows.UI.Color.FromArgb(255, 0xEF, 0x44, 0x44)
            : info.UsedPercent >= 60
                ? Windows.UI.Color.FromArgb(255, 0xF5, 0x9E, 0x0B)
                : ToColor(_isDarkTheme ? AccentColor.Find(_settings.Accent).OnDark : AccentColor.Find(_settings.Accent).OnLight);
        if (MemoryBarFill.Background is not SolidColorBrush brush || brush.Color != color)
        {
            MemoryBarFill.Background = new SolidColorBrush(color);
        }

        // Stop before changing "To": a running storyboard can't be edited.
        var storyboard = StoryboardResource("MemoryBarStoryboard");
        var from = MemoryBarScale.ScaleX;
        var target = Math.Clamp(info.UsedPercent / 100d, 0d, 1d);
        storyboard.Stop();
        MemoryBarScale.ScaleX = target;
        var animation = (DoubleAnimation)storyboard.Children[0];
        animation.From = from;
        animation.To = target;
        storyboard.Begin();
        return info;
    }
}
