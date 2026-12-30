using MemBooster.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MemBooster;

// Step 1 on the Boost page: which game is being played, and the list of apps and services
// that goes with it. "Any game" is the normal list; a game uses that too until it gets its own.
public sealed partial class MainWindow
{
    private const string AnyGame = "Any game";
    private readonly GameLibrary _gameLibrary;

    // What the picker shows, in order. Null is "Any game"; "Add a game..." comes after these.
    private readonly List<GameEntry?> _gameChoices = new() { null };
    private GameEntry? _game;
    private bool _hasOwnList;
    private bool _fillingGames;
    private ListState _savedList = ListState.Empty;

    /// <summary>A list as it was loaded or last saved, to tell whether it has been changed since.</summary>
    private sealed record ListState(HashSet<string> Apps, HashSet<string> Services, bool AutoStop, bool Power)
    {
        public static ListState Empty { get; } = new(new(), new(), false, false);

        public bool Matches(ListState other) =>
            AutoStop == other.AutoStop && Power == other.Power && Apps.SetEquals(other.Apps) && Services.SetEquals(other.Services);
    }

    private ListState CurrentList() => new(
        new(_selectedNames, StringComparer.OrdinalIgnoreCase),
        new(_selectedServiceKeys, StringComparer.OrdinalIgnoreCase),
        _autoStopServices,
        _highPerformancePower);

    private bool IsListChanged => !_savedList.Matches(CurrentList());

    // ── The picker ──────────────────────────────────────────────────────────────

    /// <summary>The game to open with: the one from a restart as administrator, or the last one picked.</summary>
    private GameEntry? FindStartupGame(string[] arguments)
    {
        try
        {
            if ((QuickBoost.GetGameId(arguments) ?? _settings.LastGameId) is { } id)
            {
                return _gameLibrary.Find(id);
            }

            // Chosen in a version from before games had their own lists.
            if (GameLauncher.IsUsable(_settings.GamePath))
            {
                var known = _gameLibrary.LoadSaved().FirstOrDefault(g => SameTarget(g.Target, _settings.GamePath));
                if (known is null && !GameLauncher.IsStoreLink(_settings.GamePath))
                {
                    known = GameLibrary.FromFile(_settings.GamePath!);
                    _gameLibrary.Remember(known);
                }

                return known;
            }
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Last game couldn't be read: {ex.Message}");
        }

        return null;
    }

    private static bool SameTarget(string a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // Reads a few small files, off the UI thread. The picker already shows the last game.
    private async Task FindGamesAsync()
    {
        try
        {
            var games = await Task.Run(() => _gameLibrary.Merge(GameFinder.FindInstalled(_loggerService.Write)));
            if (_isClosing)
            {
                return;
            }

            _gameChoices.Clear();
            _gameChoices.Add(null);
            _gameChoices.AddRange(games);
            if (_game is not null && games.All(g => g.Id != _game.Id))
            {
                _loggerService.Write($"{_game.Id} isn't installed any more.");
                OpenGame(null);
            }

            FillGamePicker();
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Finding games failed: {ex}");
        }
    }

    private void FillGamePicker()
    {
        _fillingGames = true;
        try
        {
            if (_game is not null && _gameChoices.All(g => g?.Id != _game.Id))
            {
                _gameChoices.Add(_game);
            }

            var names = _gameChoices.Select(g => g?.Name ?? AnyGame).Append("Add a game...").ToList();
            if (!names.SequenceEqual(GamePicker.Items.OfType<string>()))
            {
                GamePicker.Items.Clear();
                foreach (var name in names)
                {
                    GamePicker.Items.Add(name);
                }
            }

            GamePicker.SelectedIndex = _gameChoices.FindIndex(g => g?.Id == _game?.Id);
        }
        finally
        {
            _fillingGames = false;
        }
    }

    private async void GamePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var index = GamePicker.SelectedIndex;
        if (_fillingGames || index < 0)
        {
            return;
        }

        try
        {
            await Task.Yield(); // Let the picker finish closing before anything changes it.
            if (_busyOperation)
            {
                FillGamePicker(); // Back to the current game.
                StatusTextBlock.Text = "Mem-Booster is busy. Try again in a moment.";
            }
            else if (index == _gameChoices.Count)
            {
                FillGamePicker();
                await AddGameAsync();
            }
            else
            {
                await SwitchGameAsync(_gameChoices[index]);
            }
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Switching game failed: {ex}");
            await ShowMessageAsync("That didn't work", ex.Message);
        }
    }

    private async Task SwitchGameAsync(GameEntry? game)
    {
        if (game?.Id == _game?.Id)
        {
            return;
        }

        if (_selectedNames.Count > 0
            && IsListChanged
            && await ShowConfirmAsync(
                "Save your changes?",
                $"You changed what closes for {_game?.Name ?? AnyGame.ToLowerInvariant()}.",
                "Save",
                "Don't save"))
        {
            SaveCurrentList();
        }

        OpenGame(game);
        FillGamePicker();
        if (game is not null)
        {
            _gameLibrary.Remember(game); // So the next launch can show it before looking for games.
        }

        _settings = _profileService.LoadSettings() with { LastGameId = game?.Id ?? string.Empty };
        _profileService.SaveSettings(_settings);
        _ = RefreshGameReadyAsync(); // One check is about the chosen game.
    }

    // ── The list that goes with it ──────────────────────────────────────────────

    /// <summary>Makes a game current and loads its list, or the normal one when it has none.</summary>
    private void OpenGame(GameEntry? game)
    {
        _game = game;
        ProfileData? own = null;
        var problem = string.Empty;
        try
        {
            own = game is null ? null : _gameLibrary.LoadProfile(game.Id);
        }
        catch (Exception ex)
        {
            _loggerService.Write($"List for {game!.Id} couldn't be read: {ex.Message}");
            problem = $" {game.Name}'s own list is damaged, so your normal list is shown.";
        }

        _hasOwnList = own is not null;
        ProfileData profile;
        try
        {
            profile = own ?? _profileService.LoadLocalProfile();
        }
        catch (Exception ex)
        {
            // A damaged file must not stop the app from opening.
            _loggerService.Write($"Saved profile couldn't be read: {ex.Message}");
            profile = new ProfileData("Local", Array.Empty<string>());
            problem = " Your saved list couldn't be read, so nothing is ticked.";
        }

        ApplyProfileGamingMode(profile);
        SetSelection(profile.ExecutableNames, game?.Name ?? AnyGame);
        _savedList = CurrentList();
        StatusTextBlock.Text += problem;
        UpdateListState();
    }

    // One plain sentence about which list is on screen, and Save only when there's something to save.
    private void UpdateListState()
    {
        var changed = IsListChanged;
        ListStateText.Text = _game is null
            ? changed ? "Changed, not saved." : "Your normal list, for any game."
            : changed
                ? "Changed, not saved."
                : _hasOwnList ? "This game has its own list." : "Using your normal list.";
        SaveListButton.Content = _game is null ? "Save list" : changed || _hasOwnList ? "Save for this game" : "Give it its own list";
        SaveListButton.Visibility = _selectedNames.Count > 0 && (changed || (_game is not null && !_hasOwnList))
            ? Visibility.Visible
            : Visibility.Collapsed;
        BoostButtonText.Text = _game is null ? "Boost" : "Boost and play";
        PlayOnlyItem.Visibility = _game is null ? Visibility.Collapsed : Visibility.Visible;
        ShortcutItem.Text = _game is null ? "Create one-click boost shortcut" : "Create one-click shortcut for this game";
        DropOwnListItem.Visibility = _hasOwnList ? Visibility.Visible : Visibility.Collapsed;
        RemoveGameItem.Visibility = _game is { IsAddedByHand: true } ? Visibility.Visible : Visibility.Collapsed;
        StopStartingItem.Visibility = GameLauncher.IsUsable(_settings.GamePath) ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool SaveCurrentList()
    {
        if (_selectedNames.Count == 0)
        {
            StatusTextBlock.Text = "Nothing to save: tick at least one app first.";
            return false;
        }

        if (_game is null)
        {
            _profileService.SaveLocalProfile(_selectedNames, _selectedServiceKeys, _autoStopServices, _highPerformancePower);
        }
        else
        {
            _gameLibrary.SaveProfile(_game, CurrentSelection(_game.Name));
            _hasOwnList = true;
        }

        _savedList = CurrentList();
        StatusTextBlock.Text = $"Saved for {_game?.Name ?? AnyGame.ToLowerInvariant()}: {DescribeSelection()}.";
        UpdateListState();
        return true;
    }

    /// <summary>
    /// Keeps a Gaming Mode choice with the list it was made for, so it never has to be saved
    /// by hand. Only the services change: unsaved ticks in the app list stay unsaved.
    /// </summary>
    private void SaveGamingModeChoice()
    {
        try
        {
            var stored = _hasOwnList && _game is not null ? _gameLibrary.LoadProfile(_game.Id) : _profileService.LoadLocalProfile();
            if (stored is null || !stored.ExecutableNames.Any())
            {
                return; // Nothing saved yet; Save will take the services along.
            }

            if (_hasOwnList && _game is not null)
            {
                _gameLibrary.SaveProfile(_game, stored with
                {
                    ServiceNames = _selectedServiceKeys.ToArray(),
                    AutoStopServices = _autoStopServices,
                    HighPerformancePower = _highPerformancePower
                });
            }
            else
            {
                _profileService.SaveLocalProfile(stored.ExecutableNames, _selectedServiceKeys, _autoStopServices, _highPerformancePower);
            }

            var now = CurrentList();
            _savedList = _savedList with { Services = now.Services, AutoStop = now.AutoStop, Power = now.Power };
            UpdateListState();
        }
        catch (Exception ex)
        {
            _loggerService.Write($"Gaming Mode choice wasn't saved: {ex.Message}");
        }
    }

    private async void SaveListButton_Click(object sender, RoutedEventArgs e) => await TryAsync("Couldn't save the list", () =>
    {
        SaveCurrentList();
        return Task.CompletedTask;
    });

    // ── The More menu ───────────────────────────────────────────────────────────

    private async Task TryAsync(string title, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            _loggerService.Write($"{title}: {ex}");
            await ShowMessageAsync(title, ex.Message);
        }
    }

    private async void PlayOnlyItem_Click(object sender, RoutedEventArgs e) => await PlayAsync();

    private async void ShortcutItem_Click(object sender, RoutedEventArgs e) => await TryAsync("Couldn't create the shortcut", CreateShortcutAsync);

    private async void DropOwnListItem_Click(object sender, RoutedEventArgs e) => await TryAsync("That didn't work", async () =>
    {
        if (_game is { } game
            && await ShowConfirmAsync("Use the normal list?", $"{game.Name}'s own list is deleted and it uses your normal list again.", "Delete its list", "Cancel"))
        {
            _gameLibrary.DeleteProfile(game.Id);
            OpenGame(game);
        }
    });

    private async void RemoveGameItem_Click(object sender, RoutedEventArgs e) => await TryAsync("That didn't work", async () =>
    {
        if (_game is { IsAddedByHand: true } game
            && await ShowConfirmAsync($"Remove {game.Name}?", "It's taken out of this menu, with its own list if it has one. The game itself isn't touched.", "Remove", "Cancel"))
        {
            _gameLibrary.Forget(game.Id);
            _gameChoices.RemoveAll(g => g?.Id == game.Id);
            if (SameTarget(game.Target, _settings.GamePath))
            {
                ForgetNormalGame();
            }

            _savedList = CurrentList(); // Its changes went with it: nothing to ask about.
            await SwitchGameAsync(null);
            StatusTextBlock.Text = $"{game.Name} was removed from Mem-Booster.";
        }
    });

    // Older versions could start one game after every normal boost. Games have their own
    // shortcuts now, so this can only be switched off.
    private void StopStartingItem_Click(object sender, RoutedEventArgs e)
    {
        ForgetNormalGame();
        UpdateListState();
        StatusTextBlock.Text = "\"Mem-Booster Boost\" on your desktop no longer starts a game.";
    }

    private void ForgetNormalGame()
    {
        _settings = _profileService.LoadSettings() with { GamePath = null, GameTitle = null };
        _profileService.SaveSettings(_settings);
    }

    private async void FindGamesItem_Click(object sender, RoutedEventArgs e)
    {
        await FindGamesAsync();
        StatusTextBlock.Text = $"{_gameChoices.Count - 1} game(s) in the list.";
    }

    private async Task AddGameAsync()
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

        var game = GameLibrary.FromFile(path);
        _gameLibrary.Remember(game);
        if (_gameChoices.All(g => g?.Id != game.Id))
        {
            _gameChoices.Add(game);
        }

        await SwitchGameAsync(game);
        StatusTextBlock.Text = $"{game.Name} added.";
    }

    private async Task CreateShortcutAsync()
    {
        if (_selectedNames.Count == 0)
        {
            StatusTextBlock.Text = "Tick the apps you want closed first, then create the shortcut.";
            return;
        }

        var services = _autoStopServices && _selectedServiceKeys.Count > 0
            ? $" It also stops {_selectedServiceKeys.Count} service(s)."
            : " It leaves services alone, because you haven't ticked \"Do this every time without asking\" for them.";
        var start = _game is not null
            ? $" Then it starts {_game.Name}."
            : GameLauncher.IsUsable(_settings.GamePath) ? $" Then it starts {_settings.GameTitle ?? GameLauncher.DisplayName(_settings.GamePath!)}." : string.Empty;
        if (!await ShowConfirmAsync(
                "One-click shortcut",
                $"Puts a shortcut on your desktop. Opening it closes {_selectedNames.Count} chosen app(s) straight away, without a window and without asking, so save your work before using it." +
                services + start + (IsListChanged ? "\n\nYour changes to the list are saved too." : string.Empty),
                "Create shortcut",
                "Cancel"))
        {
            return;
        }

        if (IsListChanged)
        {
            SaveCurrentList();
        }

        if (_game is not null)
        {
            _gameLibrary.Remember(_game); // The shortcut looks the game up here.
        }

        await QuickBoost.CreateDesktopShortcutAsync(_game);
        StatusTextBlock.Text = $"Shortcut \"{QuickBoost.ShortcutName(_game?.Name)}\" is on your desktop.";
    }

    // ── Playing ─────────────────────────────────────────────────────────────────

    // Start the game, then get out of its way: nothing of Mem-Booster stays in memory.
    private async Task PlayAsync()
    {
        // The re-check after a boost may be running for a moment.
        for (var waited = 0; _busyOperation && waited < 50 && !_isClosing; waited++)
        {
            await Task.Delay(100);
        }

        if (_busyOperation || _isClosing || _game is not { } game)
        {
            return;
        }

        if (GameLauncher.Launch(game.Target) is { } problem)
        {
            _loggerService.Write($"Game not started: {game.Id}: {problem}");
            await ShowMessageAsync("Couldn't start the game", problem);
            return;
        }

        _loggerService.Write($"Game started: {game.Id} ({game.Name})");
        Close();
    }
}
