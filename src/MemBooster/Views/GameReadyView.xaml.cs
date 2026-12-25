using MemBooster.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MemBooster.Views;

/// <summary>
/// What on this PC holds games back, worst first, with a fix next to each.
/// It only displays things and reports clicks; MainWindow decides what happens.
/// </summary>
public sealed partial class GameReadyView : UserControl
{
    private static readonly SolidColorBrush Green = new(Windows.UI.Color.FromArgb(255, 0x10, 0xB9, 0x81));
    private static readonly SolidColorBrush Amber = new(Windows.UI.Color.FromArgb(255, 0xF5, 0x9E, 0x0B));
    private static readonly SolidColorBrush Blue = new(Windows.UI.Color.FromArgb(255, 0x3B, 0x82, 0xF6));

    public event Action<GameReadyCheck>? ActionRequested;
    public event Action? FixAllRequested;
    public event Action? UndoRequested;
    public event Action? RefreshRequested;

    public GameReadyView()
    {
        InitializeComponent();
    }

    public void ShowChecks(IReadOnlyList<GameReadyCheck> checks, bool canUndo)
    {
        var improve = checks.Count(c => c.Level == GameReadyLevel.Improve);
        var good = checks.Count(c => c.Level == GameReadyLevel.Good);
        TitleText.Text = improve == 0 ? "Game ready" : improve == 1 ? "1 thing is holding games back" : $"{improve} things are holding games back";
        SubtitleText.Text = $"{good} of {good + improve} checks look good. Nothing changes until you press a button, and settings Mem-Booster changes can be undone.";

        var fixable = checks.Count(c => c is { Level: GameReadyLevel.Improve, Action: GameReadyAction.ApplyOption });
        FixAllButton.Content = $"Fix {fixable} now";
        FixAllButton.Visibility = fixable > 1 ? Visibility.Visible : Visibility.Collapsed;
        UndoButton.Visibility = canUndo ? Visibility.Visible : Visibility.Collapsed;

        ChecksPanel.Children.Clear();
        GameReadyLevel? level = null;
        foreach (var check in checks)
        {
            if (level != check.Level)
            {
                level = check.Level;
                ChecksPanel.Children.Add(new TextBlock
                {
                    Text = level switch
                    {
                        GameReadyLevel.Improve => "Worth fixing",
                        GameReadyLevel.Optional => "Your choice",
                        _ => "Already good"
                    },
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Margin = new Thickness(4, 8, 0, 2)
                });
            }

            ChecksPanel.Children.Add(BuildRow(check));
        }
    }

    public void SetBusy(bool busy)
    {
        ChecksPanel.Opacity = busy ? 0.5 : 1;
        FixAllButton.IsEnabled = !busy;
        UndoButton.IsEnabled = !busy;
    }

    private Border BuildRow(GameReadyCheck check)
    {
        var icon = new FontIcon
        {
            Glyph = check.Level switch
            {
                GameReadyLevel.Improve => "\uE7BA", // Warning
                GameReadyLevel.Optional => "\uE946", // Info
                _ => "\uE73E" // Tick
            },
            Foreground = check.Level switch
            {
                GameReadyLevel.Improve => Amber,
                GameReadyLevel.Optional => Blue,
                _ => Green
            },
            FontSize = 18,
            VerticalAlignment = VerticalAlignment.Center
        };

        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = check.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        text.Children.Add(new TextBlock { Text = check.Found, TextWrapping = TextWrapping.Wrap });
        if (check.Why.Length > 0)
        {
            text.Children.Add(new TextBlock { Text = check.Why, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        }

        var row = new Grid { ColumnSpacing = 16 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(icon);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);

        if (check.ActionText is not null)
        {
            var button = new Button { Content = check.ActionText, VerticalAlignment = VerticalAlignment.Center };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"{check.ActionText}: {check.Title}");
            button.Click += (_, _) => ActionRequested?.Invoke(check);
            Grid.SetColumn(button, 2);
            row.Children.Add(button);
        }

        return new Border
        {
            Style = (Style)Application.Current.Resources["MbCardStyle"],
            Padding = new Thickness(16, 10, 16, 10),
            Child = row
        };
    }

    private void FixAllButton_Click(object sender, RoutedEventArgs e) => FixAllRequested?.Invoke();

    private void UndoButton_Click(object sender, RoutedEventArgs e) => UndoRequested?.Invoke();

    private void CheckAgainButton_Click(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke();
}
