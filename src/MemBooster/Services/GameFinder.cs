using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MemBooster.Services;

/// <summary>
/// Finds installed Steam, Epic, Ubisoft and GOG games from the lists those launchers keep
/// on this PC. Read-only, offline, and no launcher has to be running. A launcher that isn't
/// installed or changed its format just finds nothing.
/// </summary>
public static partial class GameFinder
{
    // Things Steam lists as installed apps that nobody plays.
    private static readonly string[] SteamTools =
        ["Steamworks Common Redistributables", "Steam Linux Runtime", "Proton ", "SteamVR", "Steam Controller Configs"];

    public static IReadOnlyList<GameEntry> FindInstalled(Action<string>? trace = null)
    {
        var games = new List<GameEntry>();
        void Try(string source, Func<IEnumerable<GameEntry>> find)
        {
            try
            {
                var found = find().ToList();
                games.AddRange(found);
                trace?.Invoke($"Games: {source}={found.Count}");
            }
            catch (Exception ex)
            {
                trace?.Invoke($"Games: {source} couldn't be read: {ex.Message}");
            }
        }

        Try("Steam", FindSteam);
        Try("Epic", FindEpic);
        Try("Ubisoft", FindUbisoft);
        Try("GOG", FindGog);
        return games
            .Where(g => GameLauncher.IsAllowed(g.Target))
            .DistinctBy(g => g.Id)
            .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static IEnumerable<GameEntry> FindSteam()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        if (key?.GetValue("SteamPath") is not string { Length: > 0 } root)
        {
            return [];
        }

        root = Path.GetFullPath(root);
        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root };
        var list = Path.Combine(root, "steamapps", "libraryfolders.vdf");
        if (File.Exists(list))
        {
            libraries.UnionWith(ParseSteamLibraries(File.ReadAllText(list)));
        }

        return libraries
            .Select(l => Path.Combine(l, "steamapps"))
            .Where(Directory.Exists)
            .SelectMany(l => Directory.EnumerateFiles(l, "appmanifest_*.acf"))
            .Select(f => ReadOrNull(f) is { } text ? ParseSteamManifest(text) : null)
            .OfType<GameEntry>()
            .ToList();
    }

    public static IEnumerable<string> ParseSteamLibraries(string vdf) =>
        SteamValue().Matches(vdf)
            .Where(m => m.Groups[1].Value.Equals("path", StringComparison.OrdinalIgnoreCase))
            .Select(m => m.Groups[2].Value.Replace(@"\\", @"\"));

    public static GameEntry? ParseSteamManifest(string acf)
    {
        // The first match wins: nested sections further down can repeat a name.
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in SteamValue().Matches(acf))
        {
            values.TryAdd(m.Groups[1].Value, m.Groups[2].Value);
        }

        const int fullyInstalled = 4;
        return values.TryGetValue("appid", out var id)
               && uint.TryParse(id, out var appId)
               && values.TryGetValue("name", out var name)
               && int.TryParse(values.GetValueOrDefault("StateFlags"), out var state)
               && (state & fullyInstalled) != 0
               && !SteamTools.Any(t => name.StartsWith(t, StringComparison.OrdinalIgnoreCase))
            ? new GameEntry($"steam-{appId}", CleanName(name), $"steam://rungameid/{appId}", "Steam")
            : null;
    }

    private static IEnumerable<GameEntry> FindEpic()
    {
        var folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            @"Epic\EpicGamesLauncher\Data\Manifests");
        return Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.item")
                .Select(f => ReadOrNull(f) is { } text ? ParseEpicManifest(text) : null)
                .OfType<GameEntry>()
                .ToList()
            : [];
    }

    public static GameEntry? ParseEpicManifest(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            string Text(string name) =>
                root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;

            var app = Text("AppName");
            var name = Text("DisplayName");
            var mainApp = Text("MainGameAppName"); // Add-ons name the game they belong to.
            var unfinished = root.TryGetProperty("bIsIncompleteInstall", out var flag) && flag.ValueKind == JsonValueKind.True;
            var isGame = !root.TryGetProperty("AppCategories", out var categories)
                         || categories.ValueKind != JsonValueKind.Array
                         || categories.EnumerateArray().Any(c => c.ValueKind == JsonValueKind.String && c.GetString() == "games");
            if (app.Length == 0 || name.Length == 0 || unfinished || !isGame || (mainApp.Length > 0 && mainApp != app))
            {
                return null;
            }

            var path = string.Join("%3A", new[] { Text("CatalogNamespace"), Text("CatalogItemId"), app }
                .Where(p => p.Length > 0)
                .Select(Uri.EscapeDataString));
            return new GameEntry(
                "epic-" + GameLibrary.ToIdPart(app),
                CleanName(name),
                $"com.epicgames.launcher://apps/{path}?action=launch&silent=true",
                "Epic Games");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IEnumerable<GameEntry> FindUbisoft()
    {
        using var installs = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs");
        var games = new List<GameEntry>();
        foreach (var id in installs?.GetSubKeyNames() ?? [])
        {
            using var key = installs!.OpenSubKey(id);
            if (uint.TryParse(id, out var gameId)
                && key?.GetValue("InstallDir") is string { Length: > 0 } folder
                && Directory.Exists(folder))
            {
                var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));
                games.Add(new GameEntry($"ubisoft-{gameId}", CleanName(name), $"uplay://launch/{gameId}/0", "Ubisoft Connect"));
            }
        }

        return games;
    }

    private static IEnumerable<GameEntry> FindGog()
    {
        using var installs = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
        var games = new List<GameEntry>();
        foreach (var id in installs?.GetSubKeyNames() ?? [])
        {
            using var key = installs!.OpenSubKey(id);
            if (key?.GetValue("gameName") is string { Length: > 0 } name
                && key.GetValue("exe") is string exe
                && string.IsNullOrEmpty(key.GetValue("dependsOn") as string) // An add-on.
                && GameLauncher.IsUsable(exe))
            {
                games.Add(new GameEntry("gog-" + GameLibrary.ToIdPart(id), CleanName(name), exe, "GOG"));
            }
        }

        return games;
    }

    private static string CleanName(string name) =>
        name.Replace("\u2122", string.Empty).Replace("\u00AE", string.Empty).Trim();

    private static string? ReadOrNull(string path)
    {
        try
        {
            return File.ReadAllText(path, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // Being rewritten by its launcher; the other games still show.
        }
    }

    [GeneratedRegex("\"([^\"]+)\"\\s+\"([^\"]*)\"")]
    private static partial Regex SteamValue();
}
