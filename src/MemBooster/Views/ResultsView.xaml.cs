using MemBooster.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MemBooster.Views;

/// <summary>What was ticked on the Gaming Mode step.</summary>
/// <param name="ServiceNames">Installed service names to stop.</param>
/// <param name="CatalogKeys">The same choice as saved in a profile.</param>
public sealed record GamingModeChoice(
    IReadOnlyList<string> ServiceNames,
    IReadOnlyList<string> CatalogKeys,
    bool HighPerformancePower,
    bool AutoStop);

/// <summary>
/// The page a boost runs on: progress, then what it achieved, then the Gaming Mode step.
/// It only displays things and reports clicks; MainWindow decides what happens.
/// </summary>
public sealed partial class ResultsView : UserControl
{
    private readonly List<(CheckBox Box, RunningServiceInfo Service)> _rows = new();
    private CheckBox? _powerBox;
    private CheckBox? _autoStopBox;
    private Action? _action;
    private bool _thenPlay;

    public event Action? BackRequested;
    public event Action? CloseRequested;
    public event Action<GamingModeChoice>? StopRequested;
    public event Action? ElevateRequested;
    public event Action? PlayRequested;

    public ResultsView()
    {
        InitializeComponent();
    }

    /// <summary>With a game, this page is the last stop before it starts and the buttons say so.</summary>
    public void SetGame(string? name)
    {
        _thenPlay = name is not null;
        PlayButton.Content = name is null ? string.Empty : new TextBlock { Text = $"Play {name}", TextTrimming = TextTrimming.CharacterEllipsis };
        PlayButton.Visibility = name is null ? Visibility.Collapsed : Visibility.Visible;
    }

    public void ShowBoosting(string message)
    {
        Reset();
        TitleText.Text = "Boosting...";
        SubtitleText.Text = message;
        StatsPanel.Visibility = Visibility.Collapsed;
        Progress.Visibility = Visibility.Visible;
        Progress.Value = 8;
        SetButtons(enabled: false);
    }

    public void SetProgress(string message, double value)
    {
        SubtitleText.Text = message;
        Progress.Value = value;
    }

    /// <summary>For the Gaming Mode step opened from Settings or Game Ready, without a boost.</summary>
    public void ShowGamingModeOnly()
    {
        Reset();
        TitleText.Text = "Gaming Mode";
        SubtitleText.Text = "Quiet the Windows services that interrupt games. One restart brings everything back.";
        StatsPanel.Visibility = Visibility.Collapsed;
        SetButtons(enabled: true);
    }

    public void ShowOutcome(string title, string subtitle, int closed, int trimmed, int services)
    {
        Progress.Visibility = Visibility.Collapsed;
        TitleText.Text = title;
        SubtitleText.Text = subtitle;
        ClosedText.Text = closed.ToString();
        TrimmedText.Text = trimmed.ToString();
        ServicesText.Text = services.ToString();
        StatsPanel.Visibility = Visibility.Visible;
        SetButtons(enabled: true);
    }

    public void UpdateHeadline(string title, string subtitle)
    {
        TitleText.Text = title;
        SubtitleText.Text = subtitle;
    }

    public void SetServicesStopped(int count) => ServicesText.Text = count.ToString();

    public void ShowServiceChoices(
        IReadOnlyList<RunningServiceInfo> services,
        IReadOnlySet<string> savedKeys,
        bool offerPower,
        bool powerSelected,
        bool autoStop)
    {
        ClearServices();
        ServicesCard.Visibility = Visibility.Visible;
        ServicesTitle.Text = _thenPlay
            ? $"Last question: stop these {services.Count} background service(s) while you play?"
            : $"Gaming Mode: {services.Count} running service(s) can interrupt games";
        ServicesIntro.Text = "They use disk, CPU or network in the background. Mem-Booster only stops them, never disables them: " +
                             "restart Windows or press Back to normal and they return.";

        // With nothing saved, tick the biggest-impact group.
        bool IsTicked(RunningServiceInfo s) => savedKeys.Count > 0
            ? savedKeys.Contains(s.Candidate.ServiceName)
            : s.Candidate.DefaultSelected;

        ServiceTier? tier = null;
        foreach (var service in services)
        {
            if (tier != service.Candidate.Tier)
            {
                tier = service.Candidate.Tier;
                AddHeading(tier == ServiceTier.Recommended ? "Biggest gaming impact" : "Situational: you lose the feature until it's restored");
            }

            var box = AddCheck(service.Candidate.FriendlyName, service.Candidate.Description, IsTicked(service));
            ToolTipService.SetToolTip(box, $"{service.ServiceName} ({service.DisplayName})");
            box.Click += (_, _) => SyncButtons();
            _rows.Add((box, service));
        }

        AddHeading("For this session");
        if (offerPower)
        {
            _powerBox = AddCheck(
                "High performance power plan",
                "Keeps the CPU from slowing down between bursts. Uses more power and heat. Switches back at your next sign-in. " +
                "AMD advises the Balanced plan for X3D processors with two chiplets.",
                powerSelected);
            _powerBox.Click += (_, _) => SyncButtons();
        }

        _autoStopBox = AddCheck(
            "Do this every time without asking",
            "Your choice is kept with this list either way. Tick this to skip the question next time; the one-click shortcut needs it too.",
            autoStop);
        _autoStopBox.Click += (_, _) => SyncButtons();

        SelectAllBox.Visibility = Visibility.Visible;
        ActionButton.Visibility = Visibility.Visible;
        _action = () => StopRequested?.Invoke(GetChoice());
        SyncButtons();
    }

    /// <summary>Services can't be stopped without admin rights: say so and offer the way there.</summary>
    public void ShowNeedsAdmin(int serviceCount)
    {
        ShowServicesMessage(
            $"Gaming Mode: {serviceCount} running service(s) can interrupt games",
            "Stopping Windows services needs administrator rights. Mem-Booster can restart as administrator and bring you straight back to this step.");
        ActionButton.Content = "Restart as admin";
        ActionButton.IsEnabled = true;
        ActionButton.Visibility = Visibility.Visible;
        _action = () => ElevateRequested?.Invoke();
        if (_thenPlay)
        {
            PlayButton.Content = "Skip and play";
        }
    }

    /// <summary>A plain message where the service list would be. Also the finished state.</summary>
    public void ShowServicesMessage(string title, string text)
    {
        ClearServices();
        ServicesCard.Visibility = Visibility.Visible;
        ServicesTitle.Text = title;
        ServicesIntro.Text = text;
        SetButtons(enabled: true);
    }

    public void SetServicesBusy(string title)
    {
        ServicesTitle.Text = title;
        ServicesScroller.IsEnabled = false;
        SelectAllBox.IsEnabled = false;
        SetButtons(enabled: false);
    }

    private GamingModeChoice GetChoice()
    {
        var chosen = _rows.Where(r => r.Box.IsChecked == true).Select(r => r.Service).ToList();
        return new GamingModeChoice(
            chosen.Select(s => s.ServiceName).ToList(),
            chosen.Select(s => s.Candidate.ServiceName).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            _powerBox?.IsChecked == true,
            _autoStopBox?.IsChecked == true);
    }

    private void AddHeading(string text)
    {
        ServicesPanel.Children.Add(new TextBlock
        {
            Text = text,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(0, 12, 0, 2)
        });
    }

    private CheckBox AddCheck(string title, string description, bool ticked)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = title });
        content.Children.Add(new TextBlock
        {
            Text = description,
            FontSize = 12,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap
        });

        var box = new CheckBox
        {
            Content = content,
            IsChecked = ticked,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        ServicesPanel.Children.Add(box);
        return box;
    }

    private void SyncButtons()
    {
        var ticked = _rows.Count(r => r.Box.IsChecked == true);
        SelectAllBox.IsChecked = ticked == 0 ? false : ticked == _rows.Count ? true : null;
        var power = _powerBox?.IsChecked == true;
        var never = ticked == 0 && !power && _autoStopBox?.IsChecked == true; // "Leave services alone, and don't ask again."
        ActionButton.Content = (ticked > 0 ? $"Stop {ticked}" : never ? "Leave them running" : "Turn on") +
                               (_thenPlay ? " and play" : ticked > 0 ? " service(s)" : string.Empty);
        ActionButton.IsEnabled = ticked > 0 || power || never;
        BackButton.Content = _thenPlay ? "Back to apps" : "Skip";
        if (_thenPlay)
        {
            PlayButton.Content = "Skip and play";
        }
    }

    private void SelectAllBox_Click(object sender, RoutedEventArgs e)
    {
        // Click only fires for the user, so setting the boxes below can't loop back here.
        var value = _rows.Any(r => r.Box.IsChecked != true);
        foreach (var row in _rows)
        {
            row.Box.IsChecked = value;
        }

        SyncButtons();
    }

    private void Reset()
    {
        ClearServices();
        ServicesCard.Visibility = Visibility.Collapsed;
        Progress.Visibility = Visibility.Collapsed;
    }

    private void ClearServices()
    {
        _rows.Clear();
        _powerBox = null;
        _autoStopBox = null;
        _action = null;
        ServicesPanel.Children.Clear();
        ServicesScroller.IsEnabled = true;
        SelectAllBox.IsEnabled = true;
        SelectAllBox.Visibility = Visibility.Collapsed;
        ActionButton.Visibility = Visibility.Collapsed;
        BackButton.Content = "Back to apps";
    }

    private void SetButtons(bool enabled)
    {
        BackButton.IsEnabled = enabled;
        CloseAppButton.IsEnabled = enabled;
        PlayButton.IsEnabled = enabled;
        ActionButton.IsEnabled = enabled;
    }

    private void BackButton_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke();

    private void CloseAppButton_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void PlayButton_Click(object sender, RoutedEventArgs e) => PlayRequested?.Invoke();

    private void ActionButton_Click(object sender, RoutedEventArgs e) => _action?.Invoke();
}
