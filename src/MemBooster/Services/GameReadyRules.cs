namespace MemBooster.Services;

/// <summary>
/// Turns <see cref="GameReadyFacts"/> into plain advice. Pure logic, no Windows calls.
/// Only settings with a real, known effect on frame rate, smoothness or input are here;
/// registry folklore is deliberately left out.
/// </summary>
public static class GameReadyRules
{
    public static IReadOnlyList<GameReadyCheck> Evaluate(GameReadyFacts facts, int runningServices)
    {
        var checks = new List<GameReadyCheck>();
        void Add(GameReadyLevel level, string title, string found, string why, string? action = null, GameReadyAction kind = GameReadyAction.None, string? target = null) =>
            checks.Add(new GameReadyCheck(level, title, found, why, action, kind, target));

        // ── Screen ──
        foreach (var d in facts.Displays)
        {
            var name = facts.Displays.Count > 1 ? $"Refresh rate ({d.Width} x {d.Height} screen)" : "Refresh rate";
            if (d.BestHz - d.CurrentHz > 2) // 59 and 60, or 143 and 144, are the same setting.
            {
                Add(GameReadyLevel.Improve, name, $"Running at {d.CurrentHz} Hz, but this screen can do {d.BestHz} Hz.",
                    "However many frames your PC draws, you only see as many as the screen refreshes. Often the biggest free gain there is.",
                    "Change", GameReadyAction.OpenUri, "ms-settings:display-advanced");
            }
            else
            {
                Add(GameReadyLevel.Good, name, $"Running at its best: {d.CurrentHz} Hz.", string.Empty);
            }
        }

        // ── Power ──
        if (facts.OnBattery is { } onBattery)
        {
            Add(onBattery ? GameReadyLevel.Improve : GameReadyLevel.Good, "Charger",
                onBattery ? "Running on battery." : "Plugged in.",
                onBattery ? "Laptops hold the processor and graphics card back on battery. Plug in before you play." : string.Empty);
        }

        if (facts.PowerSaver)
        {
            Add(GameReadyLevel.Improve, "Power plan", "The Power saver plan is on.",
                "It keeps the processor slow. Gaming Mode can switch to High performance and put your plan back afterwards.",
                "Open Gaming Mode", GameReadyAction.OpenServices);
        }

        // ── Background work ──
        Add(runningServices > 0 ? GameReadyLevel.Improve : GameReadyLevel.Good, "Background services",
            runningServices > 0
                ? $"{runningServices} service(s) known to interrupt games are running."
                : "None of the services known to interrupt games are running.",
            runningServices > 0 ? "Updates, indexing and telemetry can wake up mid-match and cause stutter. You choose which to stop; a restart brings them back." : string.Empty,
            runningServices > 0 ? "Choose" : null,
            runningServices > 0 ? GameReadyAction.OpenServices : GameReadyAction.None);

        Add(facts.BackgroundRecording ? GameReadyLevel.Improve : GameReadyLevel.Good, "Background recording",
            facts.BackgroundRecording ? "Windows is recording your games all the time." : "Off.",
            facts.BackgroundRecording ? "Constant recording uses your graphics card and disk while you play. Turning it off also turns off Game Bar clips." : string.Empty,
            facts.BackgroundRecording ? "Fix" : null,
            facts.BackgroundRecording ? GameReadyAction.ApplyOption : GameReadyAction.None,
            DeviceOptimizationService.GameCaptureOptionId);

        // ── Windows gaming settings ──
        Add(facts.GameModeOff ? GameReadyLevel.Improve : GameReadyLevel.Good, "Windows Game Mode",
            facts.GameModeOff ? "Off." : "On.",
            facts.GameModeOff ? "Game Mode holds back Windows Update installs and favours the game over background work." : string.Empty,
            facts.GameModeOff ? "Fix" : null,
            facts.GameModeOff ? GameReadyAction.ApplyOption : GameReadyAction.None,
            DeviceOptimizationService.GameModeOptionId);

        Add(facts.WindowedOptimisations ? GameReadyLevel.Good : GameReadyLevel.Improve, "Optimisations for windowed games",
            facts.WindowedOptimisations ? "On." : "Off.",
            facts.WindowedOptimisations ? string.Empty : "Lowers input delay in DirectX 10 and 11 games played windowed or borderless. Restart the game afterwards.",
            facts.WindowedOptimisations ? null : "Fix",
            facts.WindowedOptimisations ? GameReadyAction.None : GameReadyAction.ApplyOption,
            DeviceOptimizationService.WindowedGamesOptionId);

        if (facts.GraphicsCards.Count > 1 && facts.GameName is { } game)
        {
            Add(facts.GameUsesFastGpu ? GameReadyLevel.Good : GameReadyLevel.Optional, $"Graphics card for {game}",
                facts.GameUsesFastGpu ? "Set to the high performance card." : $"This PC has {facts.GraphicsCards.Count} graphics cards and Windows decides which one {game} uses.",
                facts.GameUsesFastGpu ? string.Empty : "If a laptop picks the built-in one, frame rate drops a lot. Add the game to the list and choose High performance.",
                facts.GameUsesFastGpu ? null : "Open settings",
                facts.GameUsesFastGpu ? GameReadyAction.None : GameReadyAction.OpenUri, "ms-settings:display-advancedgraphics");
        }

        if (facts.SystemDrive is { } drive)
        {
            var low = drive.FreeBytes < 15L << 30 || drive.FreeBytes < drive.TotalBytes / 20;
            var free = $"{drive.FreeBytes / (double)(1L << 30):0} GB free on the Windows drive.";
            Add(low ? GameReadyLevel.Improve : GameReadyLevel.Good, "Free space", free,
                low ? "Games stutter when Windows has no room for shader caches and its page file." : string.Empty,
                low ? "Free up space" : null, low ? GameReadyAction.OpenUri : GameReadyAction.None, "ms-settings:storagesense");
        }

        AddMemory(facts.MemoryModules, Add);

        // ── Depends on the person or the game ──
        if (facts.GpuScheduling is { } scheduling)
        {
            Add(scheduling ? GameReadyLevel.Good : GameReadyLevel.Optional, "GPU scheduling",
                scheduling ? "Hardware-accelerated GPU scheduling is on." : "Hardware-accelerated GPU scheduling is off.",
                scheduling ? string.Empty : "NVIDIA frame generation needs it. In other games it can help or do nothing. Needs administrator rights and a restart.",
                scheduling ? null : "Turn on",
                scheduling ? GameReadyAction.None : GameReadyAction.ApplyAdminOption,
                DeviceOptimizationService.HardwareGpuSchedulingOptionId);
        }

        Add(facts.PointerPrecision ? GameReadyLevel.Optional : GameReadyLevel.Good, "Mouse acceleration",
            facts.PointerPrecision ? "On (Enhance pointer precision)." : "Off.",
            facts.PointerPrecision ? "Doesn't change FPS. Off means the same hand movement always gives the same aim. It will feel different at first, and may need a sign-out." : string.Empty,
            facts.PointerPrecision ? "Turn off" : null,
            facts.PointerPrecision ? GameReadyAction.ApplyOption : GameReadyAction.None,
            DeviceOptimizationService.MousePrecisionOptionId);

        if (facts.MemoryIntegrity)
        {
            Add(GameReadyLevel.Optional, "Memory integrity", "On.",
                "Microsoft says this protection can lower performance on some PCs. It also blocks malicious drivers, and some anti-cheat expects it. " +
                "Mem-Booster never changes security settings: leave it on unless you've measured a gain.",
                "View", GameReadyAction.OpenUri, "windowsdefender://coreisolation");
        }

        return checks.OrderBy(c => c.Level).ToList(); // Stable: keeps the order above within a level.
    }

    private static void AddMemory(
        IReadOnlyList<MemoryModule> modules,
        Action<GameReadyLevel, string, string, string, string?, GameReadyAction, string?> add)
    {
        var known = modules.Where(m => m.ConfiguredSpeed > 0).ToList();
        if (known.Count > 0)
        {
            var now = known.Min(m => m.ConfiguredSpeed);
            var rated = known.Min(m => Math.Max(m.RatedSpeed, m.ConfiguredSpeed)); // The slowest module sets the pace.
            const string how = "Turn on XMP or EXPO in your BIOS (a memory profile), usually one switch. Games limited by the processor gain the most.";
            if (rated > now * 1.05)
            {
                add(GameReadyLevel.Improve, "Memory speed", $"Running at {now} MT/s; your memory reports {rated} MT/s.", how, null, GameReadyAction.None, null);
            }
            else if (known.All(m => m.Form == MemoryForm.Dimm)
                     && ((known.All(m => m.Kind == MemoryKind.Ddr4) && now <= 2666) || (known.All(m => m.Kind == MemoryKind.Ddr5) && now <= 4800)))
            {
                add(GameReadyLevel.Optional, "Memory speed", $"Running at {now} MT/s, a default speed.",
                    "If the box says it's faster, it isn't set up yet. " + how, null, GameReadyAction.None, null);
            }
            else
            {
                add(GameReadyLevel.Good, "Memory speed", $"Running at {now} MT/s.", string.Empty, null, GameReadyAction.None, null);
            }
        }

        if (modules.Count == 1 && modules[0].Form is MemoryForm.Dimm or MemoryForm.SoDimm)
        {
            add(GameReadyLevel.Optional, "Memory sticks", "One stick fitted.",
                "Two matching sticks give the processor twice the memory bandwidth, which helps a lot of games.", null, GameReadyAction.None, null);
        }
    }
}

public enum GameReadyLevel
{
    /// <summary>Holding games back; worth doing.</summary>
    Improve,

    /// <summary>Depends on the person, the game or the hardware.</summary>
    Optional,
    Good
}

public enum GameReadyAction
{
    None,

    /// <summary>A Device Optimise option for this user: applied directly, undone with the same undo.</summary>
    ApplyOption,

    /// <summary>The same, but it changes the PC, so it needs administrator rights.</summary>
    ApplyAdminOption,
    OpenUri,
    OpenServices
}

/// <param name="Target">A Device Optimise option id or a Windows Settings address.</param>
public sealed record GameReadyCheck(
    GameReadyLevel Level,
    string Title,
    string Found,
    string Why,
    string? ActionText,
    GameReadyAction Action,
    string? Target);
