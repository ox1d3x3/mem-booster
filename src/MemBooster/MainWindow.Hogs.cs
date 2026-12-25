using MemBooster.Services;
using Microsoft.UI.Xaml;

namespace MemBooster;

// Find hogs: which apps are really working right now, not just holding memory.
public sealed partial class MainWindow
{
    private const int HogSeconds = 10;

    private static readonly IReadOnlyDictionary<string, AppActivity> NoActivity = new Dictionary<string, AppActivity>();
    private IReadOnlyDictionary<string, AppActivity> _activity = NoActivity;
    private bool _measuring;

    private async void FindHogsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_measuring || _busyOperation)
        {
            return;
        }

        _measuring = true;
        FindHogsButton.IsEnabled = false;
        var boost = _boostVersion;
        try
        {
            // Everything else stays usable meanwhile, including Boost.
            var measuring = Task.Run(() => HogFinder.MeasureAsync(TimeSpan.FromSeconds(HogSeconds), CancellationToken.None, _loggerService.Write));
            StatusTextBlock.Text = "Watching what your apps use. Leave the PC alone for a few seconds for a fair result.";
            for (var left = HogSeconds; left > 0 && !measuring.IsCompleted && !_isClosing; left--)
            {
                FindHogsButton.Content = $"Watching {left}";
                await Task.WhenAny(measuring, Task.Delay(1000));
            }

            var found = await measuring;
            for (var waited = 0; _busyOperation && waited < 100 && !_isClosing; waited++)
            {
                await Task.Delay(100);
            }

            if (_isClosing || _busyOperation || boost != _boostVersion)
            {
                return; // A boost changed everything that was measured.
            }

            _busyOperation = true;
            try
            {
                _activity = found.ToDictionary(a => a.ExeName, StringComparer.OrdinalIgnoreCase);
                await ReloadGroupsAsync();
            }
            finally
            {
                _busyOperation = false;
            }

            var busy = _allGroups.Where(g => g.CanSelect && g.ActivityText.Length > 0).ToList();
            StatusTextBlock.Text = busy.Count == 0
                ? "Good news: none of the apps you can close are working hard."
                : $"Busiest first: {string.Join("; ", busy.Take(3).Select(g => $"{g.DisplayName} ({g.ActivityText})"))}. Tick what you don't need. Refresh sorts by memory again.";
            if (ProcessGroups.Count > 0)
            {
                ProcessesList.ScrollIntoView(ProcessGroups[0]);
            }

            _loggerService.Write("Hog finder: " + string.Join("; ", found.Take(20).Select(a => $"{a.ExeName} {a.Text}")));
        }
        catch (Exception ex)
        {
            StatusTextBlock.Text = $"Couldn't measure your apps: {ex.Message}";
            _loggerService.Write($"Hog finder failed: {ex}");
        }
        finally
        {
            _measuring = false;
            FindHogsButton.IsEnabled = true;
            FindHogsButton.Content = "Find hogs";
        }
    }
}
