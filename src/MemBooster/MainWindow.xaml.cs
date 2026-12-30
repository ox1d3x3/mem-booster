using System.Collections.ObjectModel;
using MemBooster.Models;
using MemBooster.Services;
using MemBooster.Views;
using Microsoft.UI.Xaml;

namespace MemBooster;

/// <summary>
/// One window: Boost (select, boost, results with Gaming Mode), Game Ready and
/// Settings. Split by job: Navigation, Apps (list and selection), Hogs, Boost, GamingMode, GameReady, Games,
/// Profiles, Tools, Dialogs and Lifetime. The boost itself lives in <see cref="BoostEngine"/>, without any UI.
/// </summary>
public sealed partial class MainWindow : Window
{
    // Passed when Mem-Booster restarts itself as administrator.
    private const string ResumeArgument = "--resume";
    private const string GamingModeArgument = "--gaming-mode";

    private readonly bool _elevated = AdminService.IsCurrentProcessElevated();
    private readonly string _appDataDirectory;
    private readonly MemoryService _memoryService = new();
    private readonly ProcessService _processService = new();
    private readonly ProfileService _profileService = new();
    private readonly UpdateService _updateService = new();
    private readonly DiagnosticsService _diagnosticsService = new();
    private readonly LoggerService _loggerService;
    private readonly DeviceOptimizationService _deviceOptimizationService;
    private readonly ServiceControlService _serviceControlService;
    private readonly PowerPlanService _powerPlanService;
    private readonly RespawnTracker _respawnTracker;
    private readonly BoostEngine _boostEngine;

    private AppSettings _settings;
    private ResultsView? _results;
    private bool _busyOperation;
    private bool _isClosing;
    private bool _isDarkTheme = true;

    /// <summary>The rows on screen.</summary>
    public ObservableCollection<ProcessGroup> ProcessGroups { get; } = new();

    public MainWindow()
    {
        _settings = _profileService.LoadSettings();
        ApplyAccent(_settings.Accent); // Before any control is created, so nothing is drawn twice.
        InitializeComponent();
        Title = $"Mem-Booster by {AppInfo.Author} v{AppInfo.Version}";

        _appDataDirectory = _profileService.AppDataDirectory;
        Directory.CreateDirectory(_appDataDirectory);
        _loggerService = new LoggerService(_appDataDirectory);
        _deviceOptimizationService = new DeviceOptimizationService(_appDataDirectory);
        _serviceControlService = new ServiceControlService(_appDataDirectory);
        _powerPlanService = new PowerPlanService(_appDataDirectory);
        _respawnTracker = new RespawnTracker(_appDataDirectory);
        _gameLibrary = new GameLibrary(_profileService);
        _boostEngine = new BoostEngine(_processService, _serviceControlService, _loggerService);
        PrepareWindow();
        ApplyTheme(_settings.Theme);
        ApplyAdminState();
        ProcessesList.ItemsSource = ProcessGroups;

        var arguments = Environment.GetCommandLineArgs();
        _game = FindStartupGame(arguments);
        LoadStartupSelection(resume: arguments.Contains(ResumeArgument, StringComparer.OrdinalIgnoreCase));

        FillGamePicker();

        var openGamingMode = arguments.Contains(GamingModeArgument, StringComparer.OrdinalIgnoreCase);
        RootGrid.Loaded += async (_, _) => await StartAsync(openGamingMode);
        Activated += MainWindow_Activated;
        Closed += (_, _) =>
        {
            _isClosing = true;
            _backgroundTrimTimer?.Stop();
            _autoCloseTimer?.Stop();
        };
    }

    private async Task StartAsync(bool openGamingMode)
    {
        PlayEntrance();
        StartAutoClose();
        StartServiceScan(); // Ready before the first boost, so the Gaming Mode step never waits.

        // Forget services and a power plan that a restart has already put back.
        var housekeeping = Task.Run(() =>
        {
            _profileService.ClearRestoreSession();
            _serviceControlService.PruneRestartedServices(_loggerService.WriteServices);
            _powerPlanService.RestoreIfRestarted(_loggerService.WriteServices);
        });

        await RefreshAppsAsync("Initial load");
        _ = FindGamesAsync();

        try
        {
            await housekeeping;
        }
        catch (Exception ex)
        {
            _loggerService.WriteServices($"Startup housekeeping failed: {ex.Message}");
        }

        UpdateGamingModeIndicator();
        _ = RefreshGameReadyAsync();
        _ = CheckUpdatesOnStartupAsync();
        if (openGamingMode && !_isClosing)
        {
            await OpenGamingModeAsync(thenPlay: _game is not null);
        }
    }

    private ResultsView Results
    {
        get
        {
            if (_results is null)
            {
                _results = new ResultsView();
                _results.BackRequested += ShowSelectPage;
                _results.CloseRequested += Close;
                _results.PlayRequested += async () => await PlayAsync();
                _results.ElevateRequested += async () => await RelaunchElevatedAsync(GamingModeArgument);
                _results.StopRequested += async choice =>
                {
                    // Agreeing to the services was the last question, so the game starts now.
                    if (await TurnOnGamingModeAsync(choice, remember: true) && _playAfterServices)
                    {
                        await PlayAsync();
                    }
                };
            }

            return _results;
        }
    }
}
