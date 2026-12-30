using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using System.Text.Json;

namespace MemBooster.Services;

/// <summary>
/// Stops and restores a curated allowlist of Windows services that interfere with
/// gaming (Gaming Mode).
///
/// Safety model ("nothing breaks"):
///   * Allowlist only — a service that is not in <see cref="Catalog"/> can never be
///     stopped, even if its name is passed in directly.
///   * Stop only, never reconfigure — start types are never changed, so a reboot
///     always returns every service to normal on its own.
///   * Never cascade — a service with any running dependent is skipped instead of
///     letting the SCM stop the dependents too.
///   * Every service Mem-Booster stops is recorded on disk, so Back to normal works
///     even after the app is closed and reopened.
/// </summary>
public sealed class ServiceControlService
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);

    // During a boost, don't hold everything up for one slow service (Windows Search can
    // take 10 s+ to flush its index). It keeps stopping on its own after this.
    private static readonly TimeSpan AppServiceStopWait = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(15);

    // Gaming Mode catalog. Only services that cost a game something while it runs:
    // background disk, CPU or network activity, or things that wake up at random.
    // Built from Microsoft's own list of services that can be turned off
    // (learn.microsoft.com/windows/iot/iot-enterprise/optimize/services) plus the
    // background updaters and telemetry that gaming guides consistently flag.
    // Names ending in "_" or "*" are prefixes: per-user services carry a random suffix
    // (cbdhsvc_1a2b3c), Google's updater carries its version (GoogleUpdaterService147.0...).
    private static readonly IReadOnlyList<ServiceCandidate> Catalog = new List<ServiceCandidate>
    {
        // ── Biggest gaming impact: ticked by default ─────────────────────────────
        new("SysMain", "SysMain (Superfetch)", "Preloads apps into RAM in the background, competing with your game for memory and disk.", ServiceTier.Recommended),
        new("WSearch", "Windows Search indexing", "Indexes files in bursts of disk activity that cause frame-time spikes. Start-menu search still finds apps.", ServiceTier.Recommended),
        new("DiagTrack", "Connected User Experiences and Telemetry", "Telemetry: wakes at random, writes to disk and uploads to Microsoft.", ServiceTier.Recommended),
        new("dmwappushservice", "Device Management WAP Push", "Routes telemetry and device-management messages.", ServiceTier.Recommended),
        new("DoSvc", "Delivery Optimization", "Uploads and downloads update data peer-to-peer in the background. Pauses Store and Xbox app downloads. Windows may refuse this one.", ServiceTier.Recommended),
        new("wuauserv", "Windows Update", "Update scans and downloads mid-match. Also pauses Store and Xbox app installs.", ServiceTier.Recommended),
        new("BITS", "Background Intelligent Transfer", "Background downloads for Windows Update and apps.", ServiceTier.Recommended),
        new("WerSvc", "Windows Error Reporting", "Collects crash dumps: heavy disk use when it triggers.", ServiceTier.Recommended),
        new("wercplsupport", "Problem Reports Control Panel Support", "Manages queued crash reports.", ServiceTier.Recommended),
        new("PcaSvc", "Program Compatibility Assistant", "Watches every app launch for compatibility problems.", ServiceTier.Recommended),
        new("MapsBroker", "Downloaded Maps Manager", "Background offline-map updates.", ServiceTier.Recommended),
        new("TrkWks", "Distributed Link Tracking Client", "Tracks moved files for shortcuts in the background.", ServiceTier.Recommended),
        new("defragsvc", "Optimize Drives", "Scheduled defrag and TRIM runs. Never mid-match, please.", ServiceTier.Recommended),
        new("RetailDemo", "Retail Demo", "Store demo mode. Never needed at home.", ServiceTier.Recommended),
        new("WMPNetworkSvc", "Windows Media Player Network Sharing", "Shares media libraries over the network.", ServiceTier.Recommended),
        new("NvTelemetryContainer", "NVIDIA Telemetry Container", "NVIDIA usage telemetry. Doesn't affect the driver or games.", ServiceTier.Recommended),
        new("edgeupdate", "Microsoft Edge Update", "Edge background updater.", ServiceTier.Recommended),
        new("edgeupdatem", "Microsoft Edge Update (on-demand)", "Edge background updater.", ServiceTier.Recommended),
        new("gupdate", "Google Update", "Chrome background updater.", ServiceTier.Recommended),
        new("gupdatem", "Google Update (on-demand)", "Chrome background updater.", ServiceTier.Recommended),
        new("GoogleUpdaterService*", "Google Updater", "Chrome background updater (newer versions).", ServiceTier.Recommended),
        new("GoogleUpdaterInternalService*", "Google Updater (internal)", "Chrome background updater (newer versions).", ServiceTier.Recommended),
        new("brave", "Brave Update", "Brave background updater.", ServiceTier.Recommended),
        new("bravem", "Brave Update (on-demand)", "Brave background updater.", ServiceTier.Recommended),
        new("MozillaMaintenance", "Mozilla Maintenance", "Firefox background updater.", ServiceTier.Recommended),
        new("AdobeARMservice", "Adobe Acrobat Update", "Adobe background updater.", ServiceTier.Recommended),
        new("InventorySvc", "Inventory and Compatibility Appraisal", "Scans installed apps and drivers for Windows upgrade checks.", ServiceTier.Recommended),
        new("whesvc", "Windows Health and Optimized Experiences", "Background health monitoring and recommendations.", ServiceTier.Recommended),
        new("WSAIFabricSvc", "Windows AI Fabric", "Background host for Copilot+ and other Windows AI features.", ServiceTier.Recommended),
        new("diagsvc", "Diagnostic Execution", "Runs troubleshooting tasks in the background.", ServiceTier.Recommended),
        new("OneDrive Updater Service", "OneDrive Updater", "OneDrive background updater.", ServiceTier.Recommended),
        new("dbupdate", "Dropbox Update", "Dropbox background updater.", ServiceTier.Recommended),
        new("dbupdatem", "Dropbox Update (on-demand)", "Dropbox background updater.", ServiceTier.Recommended),
        new("AdobeUpdateService", "Adobe Update", "Creative Cloud background updater.", ServiceTier.Recommended),
        new("AGSService", "Adobe Genuine Software Integrity", "Adobe licence checks in the background.", ServiceTier.Recommended),
        new("AGMService", "Adobe Genuine Monitor", "Adobe licence checks in the background.", ServiceTier.Recommended),
        new("FoxitReaderUpdateService", "Foxit Reader Update", "Foxit background updater.", ServiceTier.Recommended),
        new("SystemUsageReportSvc_QUEENCREEK", "Intel System Usage Report", "Intel usage telemetry.", ServiceTier.Recommended),
        new("ESRV_SVC_QUEENCREEK", "Intel Energy Server", "Intel usage telemetry.", ServiceTier.Recommended),
        new("AUEPLauncher", "AMD User Experience Program", "Uploads AMD usage data.", ServiceTier.Recommended),
        new("HpTouchpointAnalyticsService", "HP Insights Analytics", "HP telemetry.", ServiceTier.Recommended),
        new("DDVDataCollector", "Dell Data Vault Collector", "Dell telemetry.", ServiceTier.Recommended),
        new("DDVRulesProcessor", "Dell Data Vault Processor", "Dell telemetry.", ServiceTier.Recommended),
        new("DDVCollectorSvcApi", "Dell Data Vault API", "Dell telemetry.", ServiceTier.Recommended),
        new("SupportAssistAgent", "Dell SupportAssist", "Dell scans and support prompts.", ServiceTier.Recommended),
        new("ImControllerService", "Lenovo System Interface Foundation", "Lenovo Vantage background tasks.", ServiceTier.Recommended),
        new("ASUSSystemAnalysis", "ASUS System Analysis", "ASUS telemetry.", ServiceTier.Recommended),
        new("ASUSSystemDiagnosis", "ASUS System Diagnosis", "ASUS diagnostics.", ServiceTier.Recommended),
        new("VSStandardCollectorService150", "Visual Studio Standard Collector", "Visual Studio diagnostics.", ServiceTier.Recommended),

        // ── Situational: shown unticked; each costs you a feature until restored ──
        new("Spooler", "Print Spooler", "You can't print until it's restored.", ServiceTier.Optional),
        new("PrintNotify", "Printer Extensions and Notifications", "Printer pop-ups and notifications.", ServiceTier.Optional),
        new("Fax", "Fax", "Fax sending and receiving.", ServiceTier.Optional),
        new("stisvc", "Windows Image Acquisition", "Scanners and some cameras.", ServiceTier.Optional),
        new("WiaRpc", "Still Image Acquisition Events", "Opens apps when a scanner or camera is connected.", ServiceTier.Optional),
        new("SSDPSRV", "SSDP Discovery", "Finds network devices (smart TVs, casting). Can't cast until restored.", ServiceTier.Optional),
        new("upnphost", "UPnP Device Host", "Lets this PC act as a UPnP device.", ServiceTier.Optional),
        new("FDResPub", "Function Discovery Resource Publication", "Makes this PC visible on the local network.", ServiceTier.Optional),
        new("fdPHost", "Function Discovery Provider Host", "Network device discovery.", ServiceTier.Optional),
        new("lfsvc", "Geolocation", "Location for apps.", ServiceTier.Optional),
        new("PhoneSvc", "Phone Service", "Calls through Phone Link.", ServiceTier.Optional),
        new("CDPSvc", "Connected Devices Platform", "Phone Link and cross-device features.", ServiceTier.Optional),
        new("OneSyncSvc_", "Sync Host", "Mail, calendar and contacts sync.", ServiceTier.Optional),
        new("PimIndexMaintenanceSvc_", "Contact Data", "Contact indexing for search.", ServiceTier.Optional),
        new("cbdhsvc_", "Clipboard User Service", "Win+V clipboard history stops until restored.", ServiceTier.Optional),
        new("BcastDVRUserService_", "Game Bar recording", "Game Bar clips and broadcasts. Leave running if you record with Win+Alt+G.", ServiceTier.Optional),
        new("TabletInputService", "Touch Keyboard and Handwriting", "Touch keyboard and pen input.", ServiceTier.Optional),
        new("LanmanServer", "Server (file sharing)", "Other PCs can't open shared folders on this one.", ServiceTier.Optional),
        new("vmcompute", "Hyper-V Host Compute", "Docker, WSL 2 and Windows Sandbox stop working until restored.", ServiceTier.Optional),
        new("HvHost", "Hyper-V Host", "Hyper-V virtual machines.", ServiceTier.Optional),
        new("DPS", "Diagnostic Policy Service", "Windows troubleshooters and problem detection.", ServiceTier.Optional),
        new("WdiServiceHost", "Diagnostic Service Host", "Windows troubleshooters.", ServiceTier.Optional),
        new("ClickToRunSvc", "Microsoft Office Click-to-Run", "Office updates. Office apps may not open properly until restored.", ServiceTier.Optional),
        new("UnistoreSvc_", "User Data Storage", "Contacts and calendar storage for Microsoft apps.", ServiceTier.Optional),
        new("UserDataSvc_", "User Data Access", "Contacts and calendar access for Microsoft apps.", ServiceTier.Optional),
        new("MessagingService_", "Messaging", "Text messages through Windows.", ServiceTier.Optional),
        new("icssvc", "Mobile Hotspot", "Sharing this PC's internet as a hotspot.", ServiceTier.Optional),
        new("SEMgrSvc", "Payments and NFC", "Contactless payments.", ServiceTier.Optional),
        new("WalletService", "Wallet", "Windows Wallet.", ServiceTier.Optional),
        new("TermService", "Remote Desktop", "Nobody can connect to this PC with Remote Desktop.", ServiceTier.Optional),
        new("RemoteRegistry", "Remote Registry", "Remote registry administration.", ServiceTier.Optional),
        new("SQLWriter", "SQL Server VSS Writer", "Database backups.", ServiceTier.Optional),
        new("MSSQL$*", "SQL Server instance", "Local databases stop until restored.", ServiceTier.Optional),
        new("MSSQLSERVER", "SQL Server", "Local databases stop until restored.", ServiceTier.Optional),
        new("MySQL*", "MySQL", "Local databases stop until restored.", ServiceTier.Optional),
        new("postgresql*", "PostgreSQL", "Local databases stop until restored.", ServiceTier.Optional),
        new("com.docker.service", "Docker Desktop", "Docker can't start containers until restored.", ServiceTier.Optional),
        new("VMAuthdService", "VMware Authorization", "VMware virtual machines.", ServiceTier.Optional),
        new("IpOverUsbSvc", "Windows Phone IP over USB", "Leftover Windows Phone developer tool.", ServiceTier.Optional),
        new("Apple Mobile Device Service", "Apple Mobile Device", "iTunes can't see an iPhone until restored.", ServiceTier.Optional),
        new("Bonjour Service", "Bonjour", "AirPrint and Apple device discovery.", ServiceTier.Optional),
    };

    // Hard stop list. Even if one of these were ever added to the catalog by mistake, it
    // is never offered or stopped: audio, networking, security, Bluetooth, Xbox (Game Pass,
    // CoD and Xbox-app games need it), anti-cheat, launchers, GPU drivers and input.
    private static readonly string[] NeverStopPrefixes =
    {
        "Audiosrv", "AudioEndpointBuilder", "Dhcp", "Dnscache", "NlaSvc", "netprofm", "Wcmsvc", "WlanSvc", "iphlpsvc",
        "mpssvc", "BFE", "WinDefend", "WdNisSvc", "SecurityHealthService", "wscsvc", "Sense", "mpsdrv", "MDCoreSvc", "webthreatdef", "AVP", "KSDE",
        "bthserv", "BthAvctpSvc", "BTAGService", "BluetoothUserService", "DevicesFlowUserSvc",
        "Xbl", "XboxGipSvc", "XboxNetApiSvc", "GamingServices",
        "vgc", "vgk", "EasyAntiCheat", "BEService", "FACEIT", "Steam Client Service", "EABackgroundService", "UbisoftGameLauncher",
        "NVDisplay", "AMD External Events", "AMD Crash Defender", "igfx", "hidserv",
        "Themes", "EventLog", "RpcSs", "UsoSvc", "WaaSMedicSvc", "TokenBroker", "wlidsvc",
    };

    private static readonly Dictionary<string, ServiceCandidate> CatalogByName =
        Catalog.Where(c => !c.IsPrefix).ToDictionary(c => c.ServiceName, StringComparer.OrdinalIgnoreCase);

    private static readonly ServiceCandidate[] PrefixCandidates = Catalog.Where(c => c.IsPrefix).ToArray();

    /// <summary>
    /// The catalog entry for an installed service name, matching per-user and versioned
    /// services by prefix. Anything on the never-stop list is refused outright.
    /// </summary>
    public static bool TryMatchCatalog(string serviceName, out ServiceCandidate candidate)
    {
        candidate = null!;
        if (string.IsNullOrWhiteSpace(serviceName) || IsNeverStop(serviceName))
        {
            return false;
        }

        if (CatalogByName.TryGetValue(serviceName, out var exact))
        {
            candidate = exact;
            return true;
        }

        foreach (var prefixed in PrefixCandidates)
        {
            if (serviceName.StartsWith(prefixed.MatchPrefix, StringComparison.OrdinalIgnoreCase))
            {
                candidate = prefixed;
                return true;
            }
        }

        return false;
    }

    /// <summary>True for a catalog key (as saved in profiles), e.g. "SysMain" or "cbdhsvc_".</summary>
    public static bool IsCatalogKey(string key)
    {
        return Catalog.Any(c => string.Equals(c.ServiceName, key, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsNeverStop(string serviceName)
    {
        foreach (var prefix in NeverStopPrefixes)
        {
            if (serviceName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private readonly string _statePath;
    private readonly object _stateSync = new();

    public ServiceControlService(string appDataDirectory)
    {
        _statePath = Path.Combine(appDataDirectory, "stopped-services.json");
    }

    public bool HasStoppedServices()
    {
        lock (_stateSync)
        {
            return LoadState().Count > 0;
        }
    }

    /// <summary>
    /// Drops recorded services that Windows has already brought back (usually after a
    /// restart), or that no longer exist. Returns how many were dropped. Services still
    /// stopped are kept, so Back to normal only lights up when it has work to do.
    /// </summary>
    public int PruneRestartedServices(Action<string>? trace = null)
    {
        lock (_stateSync)
        {
            var recorded = LoadState();
            if (recorded.Count == 0)
            {
                return 0;
            }

            var stillStopped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in recorded)
            {
                try
                {
                    using var service = new ServiceController(name);
                    service.Refresh();
                    if (service.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending)
                    {
                        continue; // Back already.
                    }

                    stillStopped.Add(name);
                }
                catch (InvalidOperationException ex) when (IsServiceMissing(ex))
                {
                    // Uninstalled: nothing to restore.
                }
                catch
                {
                    stillStopped.Add(name); // Unsure: keep it so the user can still restore.
                }
            }

            var dropped = recorded.Count - stillStopped.Count;
            if (dropped > 0)
            {
                SaveState(stillStopped);
                trace?.Invoke($"Pruned {dropped} recorded service(s) already running again; {stillStopped.Count} still stopped.");
            }

            return dropped;
        }
    }

    /// <summary>
    /// Allowlisted services that are running right now and can be stopped safely.
    /// One SCM enumeration — fast, no per-service process spawns.
    /// </summary>
    public IReadOnlyList<RunningServiceInfo> GetStoppableRunningServices(Action<string>? trace = null)
    {
        var result = new List<RunningServiceInfo>();
        ServiceController[] all;
        try
        {
            all = ServiceController.GetServices();
        }
        catch (Exception ex)
        {
            trace?.Invoke($"Service enumeration failed: {ex.Message}");
            return result;
        }

        foreach (var service in all)
        {
            try
            {
                if (!TryMatchCatalog(service.ServiceName, out var candidate))
                {
                    continue;
                }

                if (service.Status != ServiceControllerStatus.Running || !service.CanStop)
                {
                    continue;
                }

                if (HasActiveDependents(service, out var blocker))
                {
                    trace?.Invoke($"Service not offered (running dependent {blocker}): {service.ServiceName}");
                    continue;
                }

                result.Add(new RunningServiceInfo(candidate, service.DisplayName, service.ServiceName));
            }
            catch (Exception ex)
            {
                trace?.Invoke($"Service inspect failed: {service.ServiceName}; {ex.Message}");
            }
            finally
            {
                service.Dispose();
            }
        }

        return result
            .OrderBy(s => s.Candidate.Tier)
            .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public ServiceStopResult StopServices(IReadOnlyCollection<string> serviceNames, Action<string>? trace = null)
    {
        // Defence in depth: re-check every name against the allowlist, whatever the caller sent.
        var targets = serviceNames
            .Where(n => TryMatchCatalog(n, out _))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var refused = serviceNames.Count - targets.Count;
        return StopCore(
            targets,
            refused,
            refused > 0 ? $"Refused {refused} service name(s) not on the allowlist." : null,
            StopTimeout,
            trace);
    }

    /// <summary>Every running service and how Gaming Mode treats it, for diagnostics.</summary>
    public static string DescribeRunningServicesCsv()
    {
        static string Q(string v) => "\"" + v.Replace("\"", "\"\"") + "\"";
        var csv = new System.Text.StringBuilder("ServiceName,DisplayName,Executable,CanStop,GamingMode\r\n");
        foreach (var service in ServiceController.GetServices().OrderBy(s => s.ServiceName, StringComparer.OrdinalIgnoreCase))
        {
            using (service)
            {
                try
                {
                    if (service.Status != ServiceControllerStatus.Running)
                    {
                        continue;
                    }

                    var mode = IsNeverStop(service.ServiceName) ? "never" : TryMatchCatalog(service.ServiceName, out var c) ? c.Tier.ToString() : "not listed";
                    csv.AppendLine(string.Join(",", Q(service.ServiceName), Q(service.DisplayName), Q(GetServiceExecutableName(service.ServiceName) ?? ""), service.CanStop, mode));
                }
                catch
                {
                    // Uninstalled or unreadable: leave it out.
                }
            }
        }

        return csv.ToString();
    }

    /// <summary>
    /// Finds running Windows services whose own executable is one of the selected apps
    /// (e.g. tailscaled.exe, pia-service.exe). Killing such a process is pointless:
    /// Windows' service recovery restarts it within seconds. Stopping the service is the
    /// only way to keep it closed.
    ///
    /// Only services that are safe to stop are returned: own-process services (never a
    /// shared svchost host), not protected by SafetyRules, accepting stop requests, and
    /// with no running dependents.
    /// </summary>
    public IReadOnlyList<AppServiceTarget> FindServicesForApps(IEnumerable<string> exeNames, Action<string>? trace = null)
    {
        var wanted = new HashSet<string>(
            exeNames.Select(SafetyRules.NormaliseProcessName).Where(n => !string.IsNullOrWhiteSpace(n)),
            StringComparer.OrdinalIgnoreCase);
        var result = new List<AppServiceTarget>();
        if (wanted.Count == 0)
        {
            return result;
        }

        ServiceController[] all;
        try
        {
            all = ServiceController.GetServices();
        }
        catch (Exception ex)
        {
            trace?.Invoke($"App service lookup failed: {ex.Message}");
            return result;
        }

        foreach (var service in all)
        {
            try
            {
                if (service.Status != ServiceControllerStatus.Running || !service.CanStop)
                {
                    continue;
                }

                if (!IsOwnProcessService(service))
                {
                    continue;
                }

                var exe = GetServiceExecutableName(service.ServiceName);
                if (exe is null || !wanted.Contains(exe) || SafetyRules.IsBlocked(exe))
                {
                    continue;
                }

                if (HasActiveDependents(service, out var blocker))
                {
                    trace?.Invoke($"App service not stopped (running dependent {blocker}): {service.ServiceName} [{exe}]");
                    continue;
                }

                result.Add(new AppServiceTarget(service.ServiceName, service.DisplayName, exe));
            }
            catch (Exception ex)
            {
                trace?.Invoke($"App service inspect failed: {service.ServiceName}; {ex.Message}");
            }
            finally
            {
                service.Dispose();
            }
        }

        return result;
    }

    /// <summary>
    /// Stops services found by <see cref="FindServicesForApps"/>. Each one is re-verified
    /// at stop time (still own-process, still the same executable, still not protected),
    /// then recorded so Back to normal brings it back.
    /// </summary>
    public ServiceStopResult StopAppServices(IReadOnlyCollection<AppServiceTarget> targets, Action<string>? trace = null)
    {
        var verified = new List<string>();
        var refused = 0;
        foreach (var target in targets)
        {
            try
            {
                using var service = new ServiceController(target.ServiceName);
                var exe = GetServiceExecutableName(target.ServiceName);
                if (IsOwnProcessService(service)
                    && exe is not null
                    && string.Equals(exe, target.ExeName, StringComparison.OrdinalIgnoreCase)
                    && !SafetyRules.IsBlocked(exe))
                {
                    verified.Add(target.ServiceName);
                    continue;
                }
            }
            catch
            {
                // Missing or unreadable: refuse.
            }

            refused++;
        }

        return StopCore(
            verified.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            refused,
            refused > 0 ? $"Refused {refused} app service(s) that changed since they were checked." : null,
            AppServiceStopWait,
            trace);
    }

    private ServiceStopResult StopCore(IReadOnlyList<string> targets, int refused, string? refusedMessage, TimeSpan waitTimeout, Action<string>? trace)
    {
        var watch = Stopwatch.StartNew();
        var stopped = new ConcurrentBag<string>();
        var stillStopping = new ConcurrentBag<string>();
        var messages = new ConcurrentQueue<string>();
        var alreadyStopped = 0;
        var skipped = refused;
        var failed = 0;
        if (refusedMessage is not null)
        {
            messages.Enqueue(refusedMessage);
        }

        // Each stop is an independent SCM call that mostly waits, so run them side by side.
        Parallel.ForEach(targets, new ParallelOptions { MaxDegreeOfParallelism = 8 }, name =>
        {
            try
            {
                using var service = new ServiceController(name);
                service.Refresh();

                if (service.Status is ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending)
                {
                    if (service.Status == ServiceControllerStatus.StopPending)
                    {
                        stillStopping.Add(name);
                    }

                    Interlocked.Increment(ref alreadyStopped);
                    return;
                }

                if (!service.CanStop)
                {
                    Interlocked.Increment(ref skipped);
                    messages.Enqueue($"Skipped {name}: service does not accept stop requests.");
                    return;
                }

                // Re-checked at stop time: dependents may have started since the dialog opened.
                if (HasActiveDependents(service, out var blocker))
                {
                    Interlocked.Increment(ref skipped);
                    messages.Enqueue($"Skipped {name}: dependent service {blocker} is running.");
                    return;
                }

                // Ask Windows directly. Unlike ServiceController.Stop(), this never stops
                // dependent services: if one started since the check above, Windows refuses
                // with ERROR_DEPENDENT_SERVICES_RUNNING and we skip instead of cascading.
                var stopError = SendStopControl(name);
                if (stopError == ErrorServiceNotActive)
                {
                    Interlocked.Increment(ref alreadyStopped);
                    return;
                }

                if (stopError == ErrorDependentServicesRunning)
                {
                    Interlocked.Increment(ref skipped);
                    messages.Enqueue($"Skipped {name}: a dependent service started.");
                    return;
                }

                if (stopError != 0)
                {
                    throw new System.ComponentModel.Win32Exception(stopError);
                }

                try
                {
                    service.WaitForStatus(ServiceControllerStatus.Stopped, waitTimeout);
                    stopped.Add(name);
                    trace?.Invoke($"Service stopped: {name}");
                }
                catch (System.ServiceProcess.TimeoutException)
                {
                    service.Refresh();
                    if (service.Status == ServiceControllerStatus.StopPending)
                    {
                        // Still winding down; it will stop, so it must be restorable. Callers
                        // must leave its process alone until it finishes.
                        stopped.Add(name);
                        stillStopping.Add(name);
                        messages.Enqueue($"{name} is still stopping (slow shutdown); it will finish on its own.");
                    }
                    else
                    {
                        Interlocked.Increment(ref failed);
                        messages.Enqueue($"Timed out stopping {name}.");
                    }
                }
            }
            catch (InvalidOperationException ex)
            {
                // Missing service, access denied (e.g. protected DoSvc) or already transitioning.
                Interlocked.Increment(ref failed);
                messages.Enqueue($"Could not stop {name}: {ex.InnerException?.Message ?? ex.Message}");
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref failed);
                messages.Enqueue($"Could not stop {name}: {ex.Message}");
            }
        });

        var stoppedList = stopped.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        if (stoppedList.Count > 0)
        {
            lock (_stateSync)
            {
                var state = LoadState();
                state.UnionWith(stoppedList);
                SaveState(state);
            }
        }

        watch.Stop();
        trace?.Invoke($"Service stop complete stopped={stoppedList.Count}; alreadyStopped={alreadyStopped}; skipped={skipped}; failed={failed}; elapsedMs={watch.ElapsedMilliseconds}");
        return new ServiceStopResult(stoppedList.Count, alreadyStopped, skipped, failed, stoppedList, messages.ToList())
        {
            StillStoppingServiceNames = stillStopping.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
        };
    }

    public ServiceRestoreResult RestoreServices(Action<string>? trace = null)
    {
        var watch = Stopwatch.StartNew();
        HashSet<string> recorded;
        lock (_stateSync)
        {
            recorded = LoadState();
        }

        var started = 0;
        var skipped = 0;
        var failed = 0;
        var messages = new ConcurrentQueue<string>();
        var stillPending = new ConcurrentBag<string>();

        Parallel.ForEach(recorded, new ParallelOptions { MaxDegreeOfParallelism = 8 }, name =>
        {
            try
            {
                using var service = new ServiceController(name);
                service.Refresh();

                if (service.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending)
                {
                    Interlocked.Increment(ref skipped); // Windows already brought it back.
                    return;
                }

                if (service.StartType == ServiceStartMode.Disabled)
                {
                    // Something else disabled it after we stopped it; respect that.
                    Interlocked.Increment(ref skipped);
                    messages.Enqueue($"Left {name} stopped: it is now disabled.");
                    return;
                }

                service.Start();
                service.WaitForStatus(ServiceControllerStatus.Running, StartTimeout);
                Interlocked.Increment(ref started);
                trace?.Invoke($"Service restored: {name}");
            }
            catch (InvalidOperationException ex) when (IsServiceMissing(ex))
            {
                // Uninstalled since it was stopped; nothing to restore.
                Interlocked.Increment(ref skipped);
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref failed);
                stillPending.Add(name); // Keep it so the user can retry.
                messages.Enqueue($"Could not restore {name}: {ex.InnerException?.Message ?? ex.Message}");
            }
        });

        lock (_stateSync)
        {
            SaveState(new HashSet<string>(stillPending, StringComparer.OrdinalIgnoreCase));
        }

        watch.Stop();
        trace?.Invoke($"Service restore complete started={started}; skipped={skipped}; failed={failed}; elapsedMs={watch.ElapsedMilliseconds}");
        return new ServiceRestoreResult(started, skipped, failed, messages.ToList());
    }

    private static bool HasActiveDependents(ServiceController service, out string blocker)
    {
        blocker = string.Empty;
        ServiceController[] dependents;
        try
        {
            dependents = service.DependentServices;
        }
        catch
        {
            blocker = "(unreadable)";
            return true; // Can't prove it's safe, so treat as unsafe.
        }

        // The array is cached and owned by `service` — do NOT dispose its entries.
        // (v0.6.17-0.6.19 disposed them, which broke any later call on `service` that
        // walks DependentServices, e.g. stopping Windows Search.)
        foreach (var dependent in dependents)
        {
            try
            {
                dependent.Refresh();
                if (dependent.Status != ServiceControllerStatus.Stopped)
                {
                    blocker = dependent.ServiceName;
                    return true;
                }
            }
            catch
            {
                blocker = $"{SafeName(dependent)} (unreadable)";
                return true; // Can't prove it's stopped, so treat as unsafe.
            }
        }

        return false;
    }

    private const int ErrorDependentServicesRunning = 1051;
    private const int ErrorServiceNotActive = 1062;

    // Returns 0 on success, otherwise the Win32 error code.
    private static int SendStopControl(string serviceName)
    {
        const uint ScManagerConnect = 0x0001;
        const uint ServiceStop = 0x0020;
        const uint ServiceQueryStatus = 0x0004;
        const uint ServiceControlStop = 0x00000001;

        var scm = OpenSCManagerW(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero)
        {
            return System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        }

        try
        {
            var handle = OpenServiceW(scm, serviceName, ServiceStop | ServiceQueryStatus);
            if (handle == IntPtr.Zero)
            {
                return System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            }

            try
            {
                return ControlService(handle, ServiceControlStop, out _)
                    ? 0
                    : System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            }
            finally
            {
                CloseServiceHandle(handle);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    private static string SafeName(ServiceController controller)
    {
        try
        {
            return controller.ServiceName;
        }
        catch
        {
            return "dependent service";
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public int dwServiceType;
        public int dwCurrentState;
        public int dwControlsAccepted;
        public int dwWin32ExitCode;
        public int dwServiceSpecificExitCode;
        public int dwCheckPoint;
        public int dwWaitHint;
    }

    [System.Runtime.InteropServices.DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr OpenSCManagerW(string? machineName, string? databaseName, uint desiredAccess);

    [System.Runtime.InteropServices.DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr OpenServiceW(IntPtr scManager, string serviceName, uint desiredAccess);

    [System.Runtime.InteropServices.DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool ControlService(IntPtr service, uint control, out SERVICE_STATUS status);

    [System.Runtime.InteropServices.DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    private static bool IsOwnProcessService(ServiceController service)
    {
        var type = service.ServiceType;
        return (type & ServiceType.Win32OwnProcess) != 0 && (type & ServiceType.Win32ShareProcess) == 0;
    }

    // Executable file name from the service's ImagePath, e.g.
    //   "C:\Program Files\Tailscale\tailscaled.exe"            -> tailscaled.exe
    //   C:\Program Files\PIA\pia-service.exe --flag             -> pia-service.exe
    //   %SystemRoot%\System32\svchost.exe -k netsvcs             -> svchost.exe
    private static string? GetServiceExecutableName(string serviceName)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}");
            if (key?.GetValue("ImagePath") is not string raw || string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            var value = Environment.ExpandEnvironmentVariables(raw.Trim());
            string path;
            if (value.StartsWith('"'))
            {
                var end = value.IndexOf('"', 1);
                path = end > 1 ? value[1..end] : value.Trim('"');
            }
            else
            {
                var exeAt = value.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                path = exeAt >= 0 ? value[..(exeAt + 4)] : value.Split(' ')[0];
            }

            var file = Path.GetFileName(path);
            return string.IsNullOrWhiteSpace(file) ? null : SafetyRules.NormaliseProcessName(file);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsPlausibleServiceName(string name)
    {
        return !string.IsNullOrWhiteSpace(name)
            && name.Length <= 256
            && name.IndexOfAny(new[] { '\\', '/' }) < 0;
    }

    private static bool IsServiceMissing(InvalidOperationException ex)
    {
        // ERROR_SERVICE_DOES_NOT_EXIST = 1060
        return ex.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 1060 };
    }

    private HashSet<string> LoadState()
    {
        try
        {
            if (!File.Exists(_statePath))
            {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            var names = JsonSerializer.Deserialize(File.ReadAllText(_statePath), AppJsonContext.Default.ListString) ?? new List<string>();
            // Holds both catalog services and app services stopped during a boost. Restore
            // only ever *starts* names Mem-Booster itself stopped, so no allowlist filter here.
            return new HashSet<string>(names.Where(IsPlausibleServiceName), StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SaveState(HashSet<string> names)
    {
        try
        {
            if (names.Count == 0)
            {
                if (File.Exists(_statePath))
                {
                    File.Delete(_statePath);
                }

                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            var json = JsonSerializer.Serialize(names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(), AppJsonContext.Default.ListString);
            File.WriteAllText(_statePath, json);
        }
        catch
        {
            // State is best-effort; a failed write must not break the stop/restore itself.
        }
    }
}

public enum ServiceTier
{
    Recommended = 0,
    Optional = 1
}

/// <param name="ServiceName">Catalog key: an exact service name, or a prefix ending in "_" or "*".</param>
public sealed record ServiceCandidate(string ServiceName, string FriendlyName, string Description, ServiceTier Tier)
{
    public bool DefaultSelected => Tier == ServiceTier.Recommended;

    public bool IsPrefix => ServiceName.EndsWith('_') || ServiceName.EndsWith('*');

    public string MatchPrefix => ServiceName.TrimEnd('*');
}

/// <param name="ServiceName">The installed service's real name (e.g. cbdhsvc_1a2b3c).</param>
public sealed record RunningServiceInfo(ServiceCandidate Candidate, string DisplayName, string ServiceName);

public sealed record AppServiceTarget(string ServiceName, string DisplayName, string ExeName);

public sealed record ServiceStopResult(int Stopped, int AlreadyStopped, int Skipped, int Failed, IReadOnlyList<string> StoppedServiceNames, IReadOnlyList<string> Messages)
{
    /// <summary>Services still shutting down when the wait ended. Their processes must not be killed.</summary>
    public IReadOnlyList<string> StillStoppingServiceNames { get; init; } = Array.Empty<string>();

    public string Summary => $"Services stopped: {Stopped}, already stopped: {AlreadyStopped}, skipped: {Skipped}, failed: {Failed}";
}

public sealed record ServiceRestoreResult(int Started, int Skipped, int Failed, IReadOnlyList<string> Messages)
{
    public string Summary => $"Services restored: {Started}, skipped: {Skipped}, failed: {Failed}";
}
