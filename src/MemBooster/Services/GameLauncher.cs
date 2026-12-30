using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace MemBooster.Services;

/// <summary>
/// Starts the player's chosen game after a boost.
///
/// The game is opened through Explorer, not directly: Mem-Booster often runs as
/// administrator, and a game started from it would inherit those rights. Explorer opens
/// it the way a double-click does. The choice lives in this PC's settings and is never
/// written to a profile, so a shared XML file can't make Mem-Booster run a program.
/// </summary>
public static partial class GameLauncher
{
    private static readonly string[] AllowedExtensions = { ".exe", ".lnk", ".url" };

    // The exact links the stores use for their own desktop shortcuts, and nothing else.
    [GeneratedRegex(@"^(steam://rungameid/\d{1,10}|uplay://launch/\d{1,10}/0|com\.epicgames\.launcher://apps/[A-Za-z0-9._~%-]{1,300}\?action=launch&silent=true)$")]
    private static partial Regex StoreLink();

    public static bool IsStoreLink(string? target) => target is not null && !target.EndsWith('\n') && StoreLink().IsMatch(target);

    /// <summary>The kind of thing Mem-Booster may start: a store link, or a program or shortcut by full path.</summary>
    public static bool IsAllowed(string? target) =>
        IsStoreLink(target)
        || (!string.IsNullOrWhiteSpace(target)
            && Path.IsPathFullyQualified(target)
            && !target.Contains('"')
            && AllowedExtensions.Contains(Path.GetExtension(target), StringComparer.OrdinalIgnoreCase));

    /// <summary>Allowed, and still there.</summary>
    public static bool IsUsable(string? path) =>
        IsAllowed(path) && (IsStoreLink(path) || File.Exists(path));

    /// <summary>Name for buttons: the file name without its extension.</summary>
    public static string DisplayName(string path) => Path.GetFileNameWithoutExtension(path);

    /// <summary>Returns null when started, otherwise a message for the user.</summary>
    public static string? Launch(string? path)
    {
        if (!IsUsable(path))
        {
            return "The game or shortcut has moved or been deleted. Add it again in the game menu on the Boost page.";
        }

        try
        {
            // Quoted by hand: Explorer reads its own command line, where commas separate
            // arguments. Windows file names can't contain quotes.
            var start = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                Arguments = $"\"{path}\"",
                UseShellExecute = false
            };
            using var process = Process.Start(start);
            return process is null ? "Windows couldn't start the game." : null;
        }
        catch (Exception ex)
        {
            return "Windows couldn't start the game: " + ex.Message;
        }
    }
}
