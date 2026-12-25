using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace MemBooster.Services;

/// <summary>
/// The player's games and their own profiles. A game's profile is an ordinary Mem-Booster
/// profile file (apps, services, power). What to start is kept apart in games.xml, which is
/// never exported, so a shared profile still can't make Mem-Booster run anything.
/// </summary>
public sealed class GameLibrary
{
    private readonly ProfileService _profiles;

    public GameLibrary(ProfileService profiles)
    {
        _profiles = profiles;
    }

    private string ListPath => Path.Combine(_profiles.AppDataDirectory, "games.xml");

    private string ProfilePath(string id) =>
        IsValidId(id) ? Path.Combine(_profiles.AppDataDirectory, "games", id + ".xml") : throw new ArgumentException("Not a game id.", nameof(id));

    /// <summary>Ids become file names and command-line arguments, so nothing else is accepted.</summary>
    public static bool IsValidId(string? id) =>
        id is { Length: > 0 and <= 80 } && id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    public static string ToIdPart(string text)
    {
        var part = new string(text.ToLowerInvariant().Select(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) ? c : '-').ToArray());
        return part.Length <= 60 ? part : part[..60];
    }

    /// <summary>An entry for a program or shortcut the player picked by hand.</summary>
    public static GameEntry FromFile(string path) => new(
        "file-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant()))).ToLowerInvariant()[..16],
        GameLauncher.DisplayName(path),
        path,
        GameEntry.AddedByHand);

    /// <summary>Games added by hand, and installed ones that were given a profile or a shortcut.</summary>
    public IReadOnlyList<GameEntry> LoadSaved()
    {
        try
        {
            return File.Exists(ListPath)
                ? XDocument.Load(ListPath).Root?.Elements("Game")
                    .Select(e => new GameEntry(
                        (string?)e.Attribute("id") ?? string.Empty,
                        (string?)e.Attribute("name") ?? string.Empty,
                        (string?)e.Attribute("target") ?? string.Empty,
                        (string?)e.Attribute("source") ?? string.Empty))
                    .Where(g => IsValidId(g.Id) && g.Name.Length > 0 && GameLauncher.IsAllowed(g.Target))
                    .DistinctBy(g => g.Id)
                    .ToList() ?? []
                : [];
        }
        catch
        {
            return []; // Damaged by hand. Installed games are found again anyway.
        }
    }

    public GameEntry? Find(string id) => LoadSaved().FirstOrDefault(g => g.Id == id);

    public void Remember(GameEntry game) => Save(LoadSaved().Where(g => g.Id != game.Id).Append(game));

    /// <summary>Takes a game out of the list, with its profile. The game itself isn't touched.</summary>
    public void Forget(string id)
    {
        Save(LoadSaved().Where(g => g.Id != id));
        DeleteProfile(id);
    }

    /// <summary>
    /// Installed games plus the ones added by hand. A remembered store game that isn't
    /// installed any more is left out, but its profile is kept for when it comes back.
    /// </summary>
    public IReadOnlyList<GameEntry> Merge(IReadOnlyList<GameEntry> installed) =>
        installed
            .Concat(LoadSaved().Where(g => g.IsAddedByHand))
            .DistinctBy(g => g.Id)
            .OrderByDescending(g => HasProfile(g.Id)) // The ones you've set up come first.
            .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    public bool HasProfile(string id) => File.Exists(ProfilePath(id));

    /// <summary>The game's own profile, or null when it has none and uses the normal one.</summary>
    public ProfileData? LoadProfile(string id) => HasProfile(id) ? _profiles.LoadProfile(ProfilePath(id)) : null;

    public void SaveProfile(GameEntry game, ProfileData profile)
    {
        _profiles.SaveProfile(ProfilePath(game.Id), profile with { Name = game.Name });
        Remember(game);
    }

    public void DeleteProfile(string id) => File.Delete(ProfilePath(id));

    private void Save(IEnumerable<GameEntry> games)
    {
        Directory.CreateDirectory(_profiles.AppDataDirectory);
        new XDocument(new XElement("MemBoosterGames",
            new XAttribute("version", AppInfo.Version),
            games.Select(g => new XElement("Game",
                new XAttribute("id", g.Id),
                new XAttribute("name", g.Name),
                new XAttribute("target", g.Target),
                new XAttribute("source", g.Source))))).Save(ListPath);
    }
}

/// <param name="Target">A program, a shortcut or a store's own start link (see <see cref="GameLauncher.IsAllowed"/>).</param>
public sealed record GameEntry(string Id, string Name, string Target, string Source)
{
    public const string AddedByHand = "Added by you";

    public bool IsAddedByHand => Source == AddedByHand;
}
