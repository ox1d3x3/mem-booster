using System.Diagnostics;

namespace MemBooster.Services;

/// <summary>
/// Runs a boost from start to finish with no UI: the window and the one-click
/// (<c>--boost</c>) mode both use it, so they always behave the same.
///
///   Pass A, in parallel: stop selected apps that run as Windows services, close every
///   other selected app, and trim apps Windows restarts straight away.
///   Pass B: once services are done, close anything left under a service's exe name
///   (e.g. a tray app sharing the name), except services still shutting down cleanly.
/// </summary>
public sealed class BoostEngine
{
    private readonly ProcessService _processService;
    private readonly ServiceControlService _serviceControlService;
    private readonly LoggerService _loggerService;

    public BoostEngine(ProcessService processService, ServiceControlService serviceControlService, LoggerService loggerService)
    {
        _processService = processService;
        _serviceControlService = serviceControlService;
        _loggerService = loggerService;
    }

    /// <summary>
    /// Decides what happens to each selected app. A service-backed app is never trimmed:
    /// stopping its service is what keeps it closed.
    /// </summary>
    public static BoostPlan CreatePlan(
        IEnumerable<string> selectedExeNames,
        IReadOnlyList<AppServiceTarget> appServices,
        IEnumerable<string> respawningExeNames)
    {
        var serviceExes = new HashSet<string>(appServices.Select(t => t.ExeName), StringComparer.OrdinalIgnoreCase);
        var respawners = new HashSet<string>(respawningExeNames, StringComparer.OrdinalIgnoreCase);
        var close = new List<string>();
        var trim = new List<string>();

        foreach (var exe in selectedExeNames.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (serviceExes.Contains(exe))
            {
                continue; // Pass B.
            }

            (respawners.Contains(exe) ? trim : close).Add(exe);
        }

        return new BoostPlan(close, trim, appServices);
    }

    public async Task<BoostOutcome> RunAsync(BoostPlan plan, TerminationOptions options, Action<string, double>? progress = null)
    {
        var watch = Stopwatch.StartNew();
        var trace = new LogBuffer();
        var serviceTrace = new LogBuffer();

        progress?.Invoke(plan.AppServices.Count > 0
            ? $"Closing apps and stopping {plan.AppServices.Count} app service(s)..."
            : "Closing selected apps...", 35);

        var serviceTask = plan.AppServices.Count > 0
            ? Task.Run(() => (ServiceStopResult?)_serviceControlService.StopAppServices(plan.AppServices, serviceTrace.Add))
            : Task.FromResult<ServiceStopResult?>(null);
        var closeTask = plan.CloseExeNames.Count > 0
            ? Task.Run(() => _processService.KillProcessTreesByExecutableNames(plan.CloseExeNames, options, line => trace.Add($"Boost: {line}")))
            : Task.FromResult(BoostResult.Empty);
        var trimTask = plan.TrimExeNames.Count > 0
            ? Task.Run(() => _processService.TrimWorkingSets(plan.TrimExeNames, line => trace.Add($"Boost (trim): {line}")))
            : Task.FromResult(TrimResult.Empty);

        await Task.WhenAll(serviceTask, closeTask, trimTask).ConfigureAwait(false);
        var services = serviceTask.Result;
        var apps = closeTask.Result;

        // A service still shutting down (e.g. Windows Search flushing its index) is left to
        // finish: killing it mid-stop risks its data and can make Windows restart it.
        var stillStopping = new HashSet<string>(
            services?.StillStoppingServiceNames ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var stillStoppingExes = new HashSet<string>(
            plan.AppServices.Where(t => stillStopping.Contains(t.ServiceName)).Select(t => t.ExeName),
            StringComparer.OrdinalIgnoreCase);
        var leftovers = plan.AppServices
            .Select(t => t.ExeName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(exe => !stillStoppingExes.Contains(exe))
            .ToArray();

        foreach (var exe in stillStoppingExes)
        {
            trace.Add($"Boost (pass B): left {exe} alone while its service finishes stopping");
        }

        if (leftovers.Length > 0)
        {
            progress?.Invoke("Closing what's left...", 65);
            var passB = await Task.Run(() => _processService.KillProcessTreesByExecutableNames(
                leftovers, options, line => trace.Add($"Boost (pass B): {line}"))).ConfigureAwait(false);
            apps = BoostResult.Combine(apps, passB);
        }

        // Exes that should now stay closed. A still-stopping service's exe may be running
        // for a few more seconds, so it's left out rather than mistaken for a respawner.
        var stoppedNames = new HashSet<string>(services?.StoppedServiceNames ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var closedExes = apps.ClosedExeNames
            .Concat(plan.AppServices
                .Where(t => stoppedNames.Contains(t.ServiceName) && !stillStopping.Contains(t.ServiceName))
                .Select(t => t.ExeName))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        watch.Stop();
        var result = apps;
        var logs = Task.Run(() => WriteLogs(plan, result, services, trace, serviceTrace));
        return new BoostOutcome(apps, services, trimTask.Result, closedExes, watch.Elapsed) { LogsWritten = logs };
    }

    private void WriteLogs(BoostPlan plan, BoostResult apps, ServiceStopResult? services, LogBuffer trace, LogBuffer serviceTrace)
    {
        _loggerService.WritePerformanceBatch(trace);
        _loggerService.WriteBoost(string.Join(", ", plan.AllExeNames.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)), apps);
        if (services is not null)
        {
            _loggerService.WriteServicesBatch(serviceTrace);
            _loggerService.WriteServicesBatch(services.Messages.Select(m => "  " + m).Prepend("Boost app services: " + services.Summary));
        }
    }
}

/// <param name="CloseExeNames">Apps to close.</param>
/// <param name="TrimExeNames">Apps Windows restarts at once: memory paged out, left running.</param>
/// <param name="AppServices">Apps that run as Windows services: stopped, not killed.</param>
public sealed record BoostPlan(
    IReadOnlyCollection<string> CloseExeNames,
    IReadOnlyCollection<string> TrimExeNames,
    IReadOnlyList<AppServiceTarget> AppServices)
{
    public IEnumerable<string> AllExeNames => CloseExeNames
        .Concat(TrimExeNames)
        .Concat(AppServices.Select(t => t.ExeName))
        .Distinct(StringComparer.OrdinalIgnoreCase);
}

public sealed record BoostOutcome(
    BoostResult Apps,
    ServiceStopResult? AppServices,
    TrimResult Trim,
    IReadOnlyCollection<string> ClosedExeNames,
    TimeSpan Elapsed)
{
    /// <summary>Logs are written in the background; await this only before exiting.</summary>
    public Task LogsWritten { get; init; } = Task.CompletedTask;
}
