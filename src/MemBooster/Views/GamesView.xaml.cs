using MemBooster.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace MemBooster.Views;

public enum GameCommand
{
    BoostAndPlay,
    PlayOnly,
    SaveProfile,
    ShowProfile,
    DeleteProfile,
    CreateShortcut,
    ToggleAfterBoost,
    Remove
}

/// <param name="Detail">What a boost for this game uses.</param>
/// <param name="StartsAfterBoost">Also started after a normal boost.</param>
public sealed record GameRow(GameEntry Game, string Detail, bool HasProfile, bool StartsAfterBoost);

/// <summary>The player's games. It only displays things and reports clicks; MainWindow does the work.</summary>
public sealed partial class GamesView : UserControl
{
    public event Action<GameEntry, GameCommand>? CommandRequested;
    public event Action? AddRequested;
    public event Action? RefreshRequested;

    public GamesView()
    {
        InitializeComponent();
    }

    public void ShowGames(IReadOnlyList<GameRow> rows)
    {
        TitleText.Text = rows.Count switch
        {
            0 => "No games found yet",
            1 => "1 game",
            _ => $"{rows.Count} games"
        };

        GamesPanel.Children.Clear();
        if (rows.Count == 0)
        {
            GamesPanel.Children.Add(new TextBlock
            {
                Text = "Steam, Epic Games, Ubisoft Connect and GOG games show up here by themselves. For anything else, press \"Add a game...\" and pick its shortcut.",
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.7,
                Margin = new Thickness(4, 8, 4, 0)
            });
        }

        foreach (var row in rows)
        {
            GamesPanel.Children.Add(BuildRow(row));
        }
    }

    private Border BuildRow(GameRow row)
    {
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = row.Game.Name,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        text.Children.Add(new TextBlock
        {
            Text = $"{row.Game.Source}. {row.Detail}" + (row.StartsAfterBoost ? " Also starts after a normal boost." : string.Empty),
            FontSize = 12,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap
        });

        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(text);

        void AddColumn(FrameworkElement element)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(element, grid.ColumnDefinitions.Count - 1);
            grid.Children.Add(element);
        }

        if (!row.HasProfile)
        {
            AddColumn(CommandButton(row.Game, "Set up", GameCommand.SaveProfile));
        }

        AddColumn(BuildMenu(row));
        var play = CommandButton(row.Game, "Boost and play", GameCommand.BoostAndPlay);
        play.Style = (Style)Application.Current.Resources["MbPrimaryButtonStyle"];
        AddColumn(play);

        return new Border
        {
            Style = (Style)Application.Current.Resources["MbCardStyle"],
            Padding = new Thickness(16, 10, 16, 10),
            Child = grid
        };
    }

    private Button CommandButton(GameEntry game, string text, GameCommand command)
    {
        var button = new Button { Content = text, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(button, $"{text}: {game.Name}");
        button.Click += (_, _) => CommandRequested?.Invoke(game, command);
        return button;
    }

    private DropDownButton BuildMenu(GameRow row)
    {
        var menu = new MenuFlyout();
        void Item(string text, GameCommand command)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => CommandRequested?.Invoke(row.Game, command);
            menu.Items.Add(item);
        }

        Item("Play without boosting", GameCommand.PlayOnly);
        Item("Create desktop shortcut", GameCommand.CreateShortcut);
        Item(row.StartsAfterBoost ? "Don't start after a normal boost" : "Start after a normal boost", GameCommand.ToggleAfterBoost);
        if (row.HasProfile)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            Item("Show its apps on the Boost page", GameCommand.ShowProfile);
            Item("Replace with the current selection", GameCommand.SaveProfile);
            Item("Remove its own profile", GameCommand.DeleteProfile);
        }

        if (row.Game.IsAddedByHand)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            Item("Remove from this list", GameCommand.Remove);
        }

        var button = new DropDownButton { Content = "More", Flyout = menu, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(button, $"More options: {row.Game.Name}");
        return button;
    }

    private void AddButton_Click(object sender, RoutedEventArgs e) => AddRequested?.Invoke();

    private void LookAgainButton_Click(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke();
}
