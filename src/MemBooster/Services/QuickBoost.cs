using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace MemBooster.Services;

/// <summary>
/// One-click boost: <c>Mem-Booster.exe --boost</c> runs the saved profile and exits. No
/// window is created and WinUI is never loaded, so it costs a fraction of the normal app.
/// It uses the same engine and the same safety rules as the Boost button.
/// <c>--boost --game id</c> uses that game's own profile and starts that game.
/// </summary>
public static class QuickBoost
{
    public const string Argument = "--boost";
    public const string GameArgument = "--game";
    private const string ElevationTriedArgument = "--no-elevate";

    public static bool IsRequested(string[] args) =>
        args.Any(a => string.Equals(a, Argument, StringComparison.OrdinalIgnoreCase));

    /// <summary>The value after --game, or null without one.</summary>
    public static string? GetGameId(string[] args)
    {
        var at = Array.FindIndex(args, a => string.Equals(a, GameArgument, StringComparison.OrdinalIgnoreCase));
        return at < 0 ? null : at + 1 < args.Length ? args[at + 1] : string.Empty;
    }

    /// <summary>Returns the process exit code.</summary>
    public static int Run(string[] args)
    {
        var profiles = new ProfileService();
        Directory.CreateDirectory(profiles.AppDataDirectory);
        var log = new LoggerService(profiles.AppDataDirectory);
        try
        {
            var library = new GameLibrary(profiles);
            var gameId = GetGameId(args);
            var game = gameId is null ? null : library.Find(gameId);
            if (gameId is not null && game is null)
            {
                Notify("This shortcut's game isn't in Mem-Booster any more, so nothing was closed.\n\nOpen Mem-Booster and create the shortcut again on the Games page.");
                return 2;
            }

            var profile = (game is null ? null : library.LoadProfile(game.Id)) ?? profiles.LoadLocalProfile();
            var selected = profile.ExecutableNames.ToArray();
            if (selected.Length == 0)
            {
                Notify("There's no saved profile yet.\n\nOpen Mem-Booster, tick the apps you want closed, then choose Profile > Save.");
                return 2;
            }

            var elevated = AdminService.IsCurrentProcessElevated();
            if (!elevated && !args.Contains(ElevationTriedArgument, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (AdminService.RelaunchAsAdministrator(game is null
                            ? [Argument, ElevationTriedArgument]
                            : [Argument, GameArgument, game.Id, ElevationTriedArgument]))
                    {
                        return 0;
                    }
                }
                catch (OperationCanceledException)
                {
                    log.Write("Quick boost: admin prompt declined; boosting without services.");
                }
            }

            RunAsync(profiles, profile, selected, game?.Target ?? profiles.LoadSettings().GamePath, elevated, log).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex)
        {
            log.Write($"Quick boost failed: {ex}");
            Notify("The one-click boost failed: " + ex.Message);
            return 1;
        }
    }

    private static async Task RunAsync(ProfileService profiles, ProfileData profile, string[] selected, string? gameTarget, bool elevated, LoggerService log)
    {
        var watch = Stopwatch.StartNew();
        var memory = new MemoryService();
        var services = new ServiceControlService(profiles.AppDataDirectory);
        var respawners = new RespawnTracker(profiles.AppDataDirectory);
        var engine = new BoostEngine(new ProcessService(), services, log);

        var before = memory.GetMemoryInfo().AvailableBytes;
        var appServices = elevated ? services.FindServicesForApps(selected) : Array.Empty<AppServiceTarget>();
        var plan = BoostEngine.CreatePlan(selected, appServices, selected.Where(respawners.IsRespawner));
        var outcome = await engine.RunAsync(plan, new TerminationOptions(true, 750, 1200)).ConfigureAwait(false);

        // Saved Gaming Mode services are stopped only if the profile says "without asking".
        var stopped = 0;
        if (elevated && profile.AutoStopServices && profile.ServiceNames.Count > 0)
        {
            var saved = new HashSet<string>(profile.ServiceNames, StringComparer.OrdinalIgnoreCase);
            var names = services.GetStoppableRunningServices()
                .Where(s => saved.Contains(s.Candidate.ServiceName))
                .Select(s => s.ServiceName)
                .ToArray();
            if (names.Length > 0)
            {
                var result = services.StopServices(names);
                stopped = result.Stopped;
                log.WriteServicesBatch(result.Messages.Select(m => "  " + m).Prepend("Quick boost: " + result.Summary));
            }
        }

        if (profile.HighPerformancePower)
        {
            new PowerPlanService(profiles.AppDataDirectory).Activate(log.WriteServices);
        }

        var freed = Math.Max(0, (long)memory.GetMemoryInfo().AvailableBytes - (long)before);
        log.Write($"Quick boost: {outcome.Apps.Summary}; servicesStopped={stopped}; freedMB={freed / 1048576}; elapsedMs={watch.ElapsedMilliseconds}");
        MessageBeep(0x40); // The standard Windows "done" sound: nothing to click away.

        if (gameTarget is not null && GameLauncher.Launch(gameTarget) is { } problem)
        {
            log.Write($"Quick boost: game not started: {problem}");
            Notify("The boost is done, but your game didn't start.\n\n" + problem);
        }

        await Task.WhenAll(outcome.LogsWritten, Task.Delay(400)).ConfigureAwait(false); // Let the sound finish.
    }

    /// <summary>
    /// Puts a shortcut on the desktop: "Mem-Booster Boost", or "Boost" and a game's name. Uses Windows' own scripting
    /// host through PowerShell because built-in COM is switched off in this app. Paths
    /// travel in environment variables, so no character in them can break the command.
    /// </summary>
    public static async Task<string> CreateDesktopShortcutAsync(GameEntry? game = null)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Mem-Booster couldn't find its own path.");
        var shortcut = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), ShortcutName(game?.Name) + ".lnk");
        var arguments = game is null ? Argument : $"{Argument} {GameArgument} {game.Id}";

        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        start.Environment["MB_LNK"] = shortcut;
        start.Environment["MB_EXE"] = exe;
        start.Environment["MB_ARGS"] = arguments;
        foreach (var argument in new[]
                 {
                     "-NoProfile", "-NonInteractive", "-Command",
                     "$ErrorActionPreference='Stop'; $s=(New-Object -ComObject WScript.Shell).CreateShortcut($env:MB_LNK); " +
                     "$s.TargetPath=$env:MB_EXE; $s.Arguments=$env:MB_ARGS; $s.WorkingDirectory=(Split-Path -LiteralPath $env:MB_EXE); " +
                     "$s.IconLocation=$env:MB_EXE+',0'; $s.Description='Run your saved Mem-Booster profile'; $s.Save()"
                 })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows couldn't start PowerShell.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var error = await process.StandardError.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        if (process.ExitCode != 0 || !File.Exists(shortcut))
        {
            throw new InvalidOperationException("Windows couldn't create the shortcut. " + error.Trim());
        }

        return shortcut;
    }

    /// <summary>
    /// A safe file name for a game's shortcut. Windows' scripting host can't save names
    /// outside the PC's own character set, so only plain characters are kept.
    /// </summary>
    public static string ShortcutName(string? gameName)
    {
        if (gameName is null)
        {
            return "Mem-Booster Boost";
        }

        var plain = new string(gameName.Where(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '\'' or '&' or '(' or ')').ToArray());
        plain = string.Join(' ', plain.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return "Boost " + (plain.Length == 0 ? "game" : plain.Length <= 80 ? plain : plain[..80].TrimEnd());
    }

    private static void Notify(string message) => MessageBoxW(IntPtr.Zero, message, "Mem-Booster", 0x40);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MessageBeep(uint type);
}
