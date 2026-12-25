using MemBooster.Services;
using MemBooster.Views;
using Microsoft.UI.Xaml;

namespace MemBooster;

// The Games page: each game with its own apps and services, one click from desktop to match.
public sealed partial class MainWindow
{
    private readonly GameLibrary _gameLibrary;
    private GamesView? _gamesView;
    private GameEntry? _playGame; // Picked with "Boost and play"; wins over the normal game.
    private int _gamesVersion;

    private string? GameTarget => _playGame?.Target ?? _settings.GamePath;

    /// <summary>The game the Results page offers, or null when there's none or it has moved.</summary>
    private string? GameName =>
        _playGame?.Name
        ?? (GameLauncher.IsUsable(_settings.GamePath) ? _settings.GameTitle ?? GameLauncher.DisplayName(_settings.GamePath!) : null);

    private GamesView GamesPage
    {
        get
        {
            if (_gamesView is null)
            {
                _gamesView = new GamesView();
                _gamesView.CommandRequested += async (game, command) => await RunGameCommandAsync(game, command);
                _gamesView.AddRequested += async () => await AddGameAsync();
                _gamesView.RefreshRequested += async () => await RefreshGamesAsync();
            }

            return _gamesView;
        }
    }

    private void NavGames_Click(object sender, RoutedEventArgs e)
    {
        TickNav(NavGames);
        ShowInHost(GamesPage);
        _ = RefreshGamesAsync();
    }

    // Nothing is looked up until the page is opened, so launch stays as fast as before.
    private async Task RefreshGamesAsync()
    {
        var version = ++_gamesVersion;
        var afterBoost = _settings.GamePath;
        try
        {
            var rows = await Task.Run(() =>
            {
                var games = _gameLibrary.Merge(GameFinder.FindInstalled(_loggerService.Write));

                // A game chosen in an earlier version is only in the settings: list it too.
                if (GameLauncher.IsUsable(afterBoost) && !GameLauncher.IsStoreLink(afterBoost) && games.All(g => !SameTarget(g.Target, afterBoost)))
                {
                    _gameLibrary.Remember(GameLibrary.FromFile(afterBoost!));
                    games = _gameLibrary.Merge(games.Where(g => !g.IsAddedByHand).ToList());
                }

                var result = games
                    .Select(g => new GameRow(g, DescribeGame(g), _gameLibrary.HasProfile(g.Id), SameTarget(g.Target, afterBoost)))
                    .ToList();
                return result;
            });

            if (!_isClosing && version == _gamesVersion)
            {
                GamesPage.ShowGames(rows);
            }
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Games page failed: {ex}");
            StatusTextBlock.Text = $"Couldn't list your games: {ex.Message}";
        }
    }

    private static bool SameTarget(string a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private string DescribeGame(GameEntry game)
    {
        try
        {
            return _gameLibrary.LoadProfile(game.Id) is { } own
                ? $"Own profile: {own.ExecutableNames.Count()} app(s), {own.ServiceNames.Count} service(s)."
                : "Uses what's ticked on the Boost page.";
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Profile for {game.Id} couldn't be read: {ex.Message}");
            return "Its own profile is damaged. Replace it from More.";
        }
    }

    private async Task RunGameCommandAsync(GameEntry game, GameCommand command)
    {
        try
        {
            switch (command)
            {
                case GameCommand.BoostAndPlay:
                    await BoostAndPlayAsync(game);
                    return;
                case GameCommand.PlayOnly:
                    _playGame = game;
                    await PlayAsync();
                    return;
                case GameCommand.SaveProfile:
                    await SaveGameProfileAsync(game);
                    break;
                case GameCommand.ShowProfile:
                    if (_gameLibrary.LoadProfile(game.Id) is { } own)
                    {
                        ApplyProfileGamingMode(own);
                        SetSelection(own.ExecutableNames, game.Name);
                        ShowSelectPage();
                    }

                    return;
                case GameCommand.DeleteProfile:
                    _gameLibrary.DeleteProfile(game.Id);
                    StatusTextBlock.Text = $"{game.Name} now uses what's ticked on the Boost page.";
                    break;
                case GameCommand.CreateShortcut:
                    await CreateGameShortcutAsync(game);
                    break;
                case GameCommand.ToggleAfterBoost:
                    var turnOff = SameTarget(game.Target, _settings.GamePath);
                    SetAfterBoostGame(turnOff ? null : game);
                    StatusTextBlock.Text = turnOff
                        ? "No game will be started after a normal boost."
                        : $"After a normal boost, the Results page offers \"Play {game.Name}\". The one-click boost starts it by itself.";
                    break;
                case GameCommand.Remove:
                    if (SameTarget(game.Target, _settings.GamePath))
                    {
                        SetAfterBoostGame(null);
                    }

                    _gameLibrary.Forget(game.Id);
                    StatusTextBlock.Text = $"{game.Name} was taken off the list. The game itself wasn't touched.";
                    break;
            }

            await RefreshGamesAsync();
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Game {command} failed: {ex}");
            await ShowMessageAsync("That didn't work", ex.Message);
        }
    }

    private void SetAfterBoostGame(GameEntry? game)
    {
        _settings = _profileService.LoadSettings() with { GamePath = game?.Target, GameTitle = game?.Name };
        _profileService.SaveSettings(_settings);
        _ = RefreshGameReadyAsync(); // One check is about the chosen game.
    }

    private async Task AddGameAsync()
    {
        try
        {
            if (PickPath(NativeFileDialogService.ShowOpenGameDialog) is not { Length: > 0 } path)
            {
                return;
            }

            if (!GameLauncher.IsUsable(path))
            {
                await ShowMessageAsync("That can't be started", "Choose a game's .exe, or a shortcut to it (.lnk or .url).");
                return;
            }

            _gameLibrary.Remember(GameLibrary.FromFile(path));
            StatusTextBlock.Text = $"{GameLauncher.DisplayName(path)} added.";
            await RefreshGamesAsync();
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Add game failed: {ex}");
            await ShowMessageAsync("Couldn't add the game", ex.Message);
        }
    }

    private async Task SaveGameProfileAsync(GameEntry game)
    {
        if (_selectedNames.Count == 0)
        {
            await ShowMessageAsync("Choose the apps first", $"On the Boost page, tick the apps to close for {game.Name}. Then come back and press Set up.");
            return;
        }

        var services = _selectedServiceKeys.Count == 0
            ? "\n\nNo services are chosen, so none will be stopped for this game. To add some, choose them in Settings > Gaming Mode services first."
            : _autoStopServices
                ? "\n\nIts services will be stopped without asking each time."
                : "\n\nYou'll be asked about the services each time. To skip that, tick \"Do this after every boost without asking\" in Gaming Mode first.";
        if (await ShowConfirmAsync(
                $"Set up {game.Name}",
                $"Use what's selected now for this game: {DescribeSelection()}.{services}",
                "Save",
                "Cancel"))
        {
            _gameLibrary.SaveProfile(game, CurrentSelection(game.Name));
            StatusTextBlock.Text = $"{game.Name} has its own profile: {DescribeSelection()}.";
        }
    }

    private async Task CreateGameShortcutAsync(GameEntry game)
    {
        var own = _gameLibrary.LoadProfile(game.Id);
        var profile = own ?? _profileService.LoadLocalProfile();
        var apps = profile.ExecutableNames.Count();
        if (apps == 0)
        {
            await ShowMessageAsync("Nothing to close yet", $"Press Set up for {game.Name} first, or save a profile on the Boost page.");
            return;
        }

        if (await ShowConfirmAsync(
                $"One-click {game.Name}",
                $"Puts a shortcut on your desktop. Opening it closes {apps} app(s) from {(own is null ? "your saved profile" : "this game's profile")} straight away, without asking, then starts the game. " +
                "Save your work before using it.",
                "Create shortcut",
                "Cancel"))
        {
            _gameLibrary.Remember(game); // The shortcut looks the game up here.
            await QuickBoost.CreateDesktopShortcutAsync(game);
            StatusTextBlock.Text = $"Shortcut \"{QuickBoost.ShortcutName(game.Name)}\" is on your desktop.";
        }
    }

    // The same boost, confirmation and Gaming Mode step as the Boost button. The game starts
    // by itself once there's nothing left to ask; otherwise Play waits on the Results page.
    private async Task BoostAndPlayAsync(GameEntry game)
    {
        if (_busyOperation)
        {
            StatusTextBlock.Text = "Mem-Booster is busy. Try again in a moment.";
            return;
        }

        var own = _gameLibrary.LoadProfile(game.Id);
        if (own is null && _selectedNames.Count == 0)
        {
            await ShowMessageAsync("Choose the apps first", $"Tick the apps to close on the Boost page, or press Set up to give {game.Name} its own list.");
            return;
        }

        if (own is not null)
        {
            ApplyProfileGamingMode(own);
            SetSelection(own.ExecutableNames, game.Name);
        }

        await RefreshAppsAsync("Boost and play");
        _playGame = game;
        var run = await BoostAsync();
        if (run == BoostRun.NotDone)
        {
            _playGame = null;
            return;
        }

        if (run == BoostRun.NothingRunning)
        {
            StartServiceScan();
            Results.ShowGamingModeOnly();
            ShowResultsPage();
        }

        // A game set up without services or power has already answered the Gaming Mode question.
        var skipServices = own is { ServiceNames.Count: 0, HighPerformancePower: false };
        if (skipServices || !await ShowGamingModeStepAsync(allowAutomatic: true))
        {
            await PlayAsync();
        }
    }

    // Start the game, then get out of its way: nothing of Mem-Booster stays in memory.
    private async Task PlayAsync()
    {
        // The re-check after a boost may be running for a moment.
        for (var waited = 0; _busyOperation && waited < 50 && !_isClosing; waited++)
        {
            await Task.Delay(100);
        }

        if (_busyOperation || _isClosing)
        {
            return;
        }

        if (GameLauncher.Launch(GameTarget) is { } problem)
        {
            await ShowMessageAsync("Couldn't start the game", problem);
            return;
        }

        _loggerService.Write($"Game started: {GameName}");
        Close();
    }
}
