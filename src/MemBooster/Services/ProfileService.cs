using System.IO;
using System.Xml.Linq;

namespace MemBooster.Services;

public sealed class ProfileService
{
    private static readonly XName RootName = "MemBoosterProfile";
    private static readonly XName ProcessesName = "Processes";
    private static readonly XName ProcessName = "Process";
    private static readonly XName ServicesName = "Services";
    private static readonly XName ServiceName = "Service";

    /// <param name="appDataDirectory">Where files are kept; %APPDATA%\Mem-Booster unless a test says otherwise.</param>
    public ProfileService(string? appDataDirectory = null)
    {
        AppDataDirectory = appDataDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Mem-Booster");
    }

    public string AppDataDirectory { get; }

    public string LocalProfilePath => Path.Combine(AppDataDirectory, "local-profile.xml");

    public string SettingsPath => Path.Combine(AppDataDirectory, "settings.xml");

    public string LastRestoreSessionPath => Path.Combine(AppDataDirectory, "last-restore-session.xml");


    public string LoadThemePreference() => LoadSettings().Theme;

    public void SaveThemePreference(string theme)
    {
        SaveSettings(LoadSettings() with { Theme = IsValidTheme(theme) ? theme : "Dark" });
    }

    public AppSettings LoadSettings()
    {
        if (!File.Exists(SettingsPath))
        {
            return AppSettings.Default;
        }

        try
        {
            var root = XDocument.Load(SettingsPath, LoadOptions.None).Root;
            var theme = (string?)root?.Attribute("theme") ?? "Dark";
            DateTime? lastCheck = DateTime.TryParse(
                (string?)root?.Attribute("lastUpdateCheckUtc"),
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
                out var parsed)
                ? parsed
                : null;

            return new AppSettings(
                IsValidTheme(theme) ? theme : "Dark",
                lastCheck,
                (string?)root?.Attribute("latestRelease"),
                (string?)root?.Attribute("latestReleaseUrl"))
            {
                SmartClose = !string.Equals((string?)root?.Attribute("smartClose"), "false", StringComparison.OrdinalIgnoreCase),
                FastBoost = ReadFlag(root, "fastBoost"),
                ConfirmBoost = !string.Equals((string?)root?.Attribute("confirmBoost"), "false", StringComparison.OrdinalIgnoreCase),
                BoostWarningAccepted = ReadFlag(root, "boostWarningAccepted"),
                GamePath = (string?)root?.Attribute("gamePath"),
                GameTitle = (string?)root?.Attribute("gameTitle"),
                LastGameId = (string?)root?.Attribute("lastGame"),
                Accent = AccentColor.Find((string?)root?.Attribute("accent")).Id,
                AlwaysAdmin = ReadFlag(root, "alwaysAdmin")
            };
        }
        catch
        {
            return AppSettings.Default;
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(AppDataDirectory);
            var root = new XElement("MemBoosterSettings",
                new XAttribute("version", AppInfo.Version),
                new XAttribute("theme", IsValidTheme(settings.Theme) ? settings.Theme : "Dark"),
                new XAttribute("smartClose", settings.SmartClose),
                new XAttribute("fastBoost", settings.FastBoost),
                new XAttribute("confirmBoost", settings.ConfirmBoost),
                new XAttribute("boostWarningAccepted", settings.BoostWarningAccepted),
                new XAttribute("accent", settings.Accent),
                new XAttribute("alwaysAdmin", settings.AlwaysAdmin));

            if (settings.LastGameId is not null)
            {
                root.Add(new XAttribute("lastGame", settings.LastGameId));
            }

            if (!string.IsNullOrWhiteSpace(settings.GamePath))
            {
                root.Add(new XAttribute("gamePath", settings.GamePath));
                if (!string.IsNullOrWhiteSpace(settings.GameTitle))
                {
                    root.Add(new XAttribute("gameTitle", settings.GameTitle));
                }
            }

            if (settings.LastUpdateCheckUtc is { } lastCheck)
            {
                root.Add(new XAttribute("lastUpdateCheckUtc", lastCheck.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture)));
            }

            if (!string.IsNullOrWhiteSpace(settings.LatestReleaseVersion))
            {
                root.Add(new XAttribute("latestRelease", settings.LatestReleaseVersion));
            }

            if (!string.IsNullOrWhiteSpace(settings.LatestReleaseUrl))
            {
                root.Add(new XAttribute("latestReleaseUrl", settings.LatestReleaseUrl));
            }

            new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root).Save(SettingsPath);
        }
        catch
        {
            // Settings are a convenience; never fail the app over them.
        }
    }

    private static bool IsValidTheme(string theme)
    {
        return string.Equals(theme, "Dark", StringComparison.OrdinalIgnoreCase)
            || string.Equals(theme, "Light", StringComparison.OrdinalIgnoreCase);
    }

    public ProfileData LoadLocalProfile()
    {
        if (!File.Exists(LocalProfilePath))
        {
            return new ProfileData("Local", Array.Empty<string>());
        }

        return LoadProfile(LocalProfilePath);
    }

    public void SaveLocalProfile(IEnumerable<string> executableNames, IEnumerable<string>? serviceNames = null, bool autoStopServices = false, bool highPerformancePower = false)
    {
        Directory.CreateDirectory(AppDataDirectory);
        SaveProfile(LocalProfilePath, new ProfileData("Local Gaming Boost", executableNames)
        {
            ServiceNames = (serviceNames ?? Array.Empty<string>()).ToArray(),
            AutoStopServices = autoStopServices,
            HighPerformancePower = highPerformancePower
        });
    }

    public ProfileData LoadProfile(string path)
    {
        var document = XDocument.Load(path, LoadOptions.None);
        var root = document.Root;
        if (root is null || root.Name != RootName)
        {
            throw new InvalidDataException("This does not look like a Mem-Booster XML profile.");
        }

        var profileName = (string?)root.Attribute("name") ?? Path.GetFileNameWithoutExtension(path);
        var names = root.Element(ProcessesName)?
            .Elements(ProcessName)
            .Select(e => (string?)e.Attribute("executable"))
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => SafetyRules.NormaliseProcessName(v!))
            .Where(v => !SafetyRules.IsBlocked(v))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(v => v, StringComparer.OrdinalIgnoreCase)
            .ToArray() ?? Array.Empty<string>();

        // Gaming Mode services (v0.7.0+). Only catalog keys survive, so a hand-edited or
        // shared profile can never smuggle in a service outside the allowlist.
        var servicesElement = root.Element(ServicesName);
        var services = servicesElement?
            .Elements(ServiceName)
            .Select(e => (string?)e.Attribute("name"))
            .Where(v => !string.IsNullOrWhiteSpace(v) && ServiceControlService.IsCatalogKey(v!))
            .Select(v => v!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(v => v, StringComparer.OrdinalIgnoreCase)
            .ToArray() ?? Array.Empty<string>();

        return new ProfileData(profileName, names)
        {
            ServiceNames = services,
            AutoStopServices = ReadFlag(servicesElement, "autoStop"), // With no services: never ask, never stop any.
            HighPerformancePower = ReadFlag(servicesElement, "highPerformancePower")
        };
    }

    // Anything but a clear "true" means off, so a damaged flag can't stop the profile loading.
    private static bool ReadFlag(XElement? element, string name)
    {
        return bool.TryParse((string?)element?.Attribute(name), out var value) && value;
    }

    public void SaveProfile(string path, ProfileData profile)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var names = profile.ExecutableNames
            .Select(SafetyRules.NormaliseProcessName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Where(n => !SafetyRules.IsBlocked(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var document = new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement(RootName,
                new XAttribute("version", AppInfo.Version),
                new XAttribute("name", string.IsNullOrWhiteSpace(profile.Name) ? "Gaming Boost" : profile.Name),
                new XAttribute("createdUtc", DateTime.UtcNow.ToString("O")),
                new XAttribute("author", AppInfo.Author),
                new XAttribute("github", AppInfo.RepositoryUrl),
                new XElement(ProcessesName,
                    names.Select(name => new XElement(ProcessName,
                        new XAttribute("executable", name))))));

        var services = profile.ServiceNames
            .Where(ServiceControlService.IsCatalogKey)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (services.Length > 0 || profile.HighPerformancePower || profile.AutoStopServices)
        {
            document.Root!.Add(new XElement(ServicesName,
                new XAttribute("autoStop", profile.AutoStopServices),
                new XAttribute("highPerformancePower", profile.HighPerformancePower),
                services.Select(name => new XElement(ServiceName, new XAttribute("name", name)))));
        }

        document.Save(path);
    }

    private string HandoverPath => Path.Combine(AppDataDirectory, "handover.xml");

    /// <summary>
    /// Carries the current, possibly unsaved, selection across a relaunch as administrator
    /// without touching the profile you saved.
    /// </summary>
    public void SaveHandover(ProfileData selection) => SaveProfile(HandoverPath, selection);

    /// <summary>Reads the handed-over selection once, then deletes it.</summary>
    public ProfileData? TakeHandover()
    {
        try
        {
            return File.Exists(HandoverPath) ? LoadProfile(HandoverPath) : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            try
            {
                File.Delete(HandoverPath);
            }
            catch
            {
                // Overwritten by the next handover.
            }
        }
    }

    public void ClearRestoreSession()
    {
        if (File.Exists(LastRestoreSessionPath))
        {
            File.Delete(LastRestoreSessionPath);
        }
    }

}

public sealed record ProfileData(string Name, IEnumerable<string> ExecutableNames)
{
    /// <summary>Gaming Mode service catalog keys chosen for this profile.</summary>
    public IReadOnlyCollection<string> ServiceNames { get; init; } = Array.Empty<string>();

    /// <summary>Stop the saved services after every boost without asking.</summary>
    public bool AutoStopServices { get; init; }

    /// <summary>Use the High performance power plan for the session (see PowerPlanService).</summary>
    public bool HighPerformancePower { get; init; }
}

/// <param name="LastUpdateCheckUtc">When GitHub was last asked for the latest release.</param>
/// <param name="LatestReleaseVersion">What it said, reused until the next check.</param>
public sealed record AppSettings(string Theme, DateTime? LastUpdateCheckUtc, string? LatestReleaseVersion, string? LatestReleaseUrl)
{
    /// <summary>Ask apps to close normally before forcing them.</summary>
    public bool SmartClose { get; init; } = true;

    /// <summary>Skip the polite close and shorten every wait.</summary>
    public bool FastBoost { get; init; }

    /// <summary>Show a short confirmation before each boost.</summary>
    public bool ConfirmBoost { get; init; } = true;

    /// <summary>The full first-time warning has been read and accepted.</summary>
    public bool BoostWarningAccepted { get; init; }

    /// <summary>Set by older versions: a game the normal one-click boost starts. Null for none.</summary>
    public string? GamePath { get; init; }

    /// <summary>Its name. Store links don't contain one.</summary>
    public string? GameTitle { get; init; }

    /// <summary>The game last picked on the Boost page: empty for "Any game", null before the first pick.</summary>
    public string? LastGameId { get; init; }

    /// <summary>See AccentColor.</summary>
    public string Accent { get; init; } = AccentColor.All[0].Id;

    /// <summary>Ask Windows for administrator rights at every start.</summary>
    public bool AlwaysAdmin { get; init; }

    public static AppSettings Default { get; } = new("Dark", null, null, null);
}
