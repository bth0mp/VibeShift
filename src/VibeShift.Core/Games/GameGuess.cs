namespace VibeShift.Core.Games;

/// <summary>
/// "Was X a game?": a program Auto mode didn't know that has been in front, filling the screen and holding real
/// graphics memory, for a minute. It is offered once and never acted on: the user says yes (My games) or no (Not games).
/// </summary>
public sealed class GameGuess
{
    // ponytail: one number for "holds real graphics memory". A light 2D game stays under it (add it by hand); a video
    // editor in full screen goes over it (asked about once, and "No" ends it). Upgrade path: frame rate, or the
    // Game Bar's own list of games.
    public const long MinGpuBytes = 500L << 20;

    private static readonly TimeSpan InFrontFor = TimeSpan.FromMinutes(1);

    /// <summary>
    /// True for a program nothing has been decided about: not in a game library (found there, or left out on
    /// purpose), not on My games or Not games, not an app VibeShift has a row for, not a game store, not part of Windows.
    /// </summary>
    public static bool CouldBeUnknownGame(string exePath, IReadOnlyList<string> roots, IReadOnlyList<string> myGames,
        IReadOnlyList<string> notGames, IReadOnlySet<string> appNames, string windowsDir)
    {
        string name = Path.GetFileNameWithoutExtension(exePath);
        return !Under(exePath, windowsDir) && !roots.Any(r => Under(exePath, r))
            && !GameRules.IsMyGame(exePath, myGames) && !GameRules.IsMyGame(exePath, notGames)
            && !appNames.Contains(name) && !GameRules.IsGameLauncher(name);
    }

    private static bool Under(string path, string dir) => path.StartsWith(dir.TrimEnd('\\') + @"\", StringComparison.OrdinalIgnoreCase);

    private string? inFront;
    private DateTime since;
    private readonly HashSet<string> offered = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Takes, every poll, the program that looks like a game right now (null for none). Gives it back once: when it
    /// has looked like one for a whole minute without a break.
    /// </summary>
    public string? Saw(string? exePath, DateTime nowUtc)
    {
        if (!string.Equals(exePath, inFront, StringComparison.OrdinalIgnoreCase)) { inFront = exePath; since = nowUtc; }
        return exePath is not null && nowUtc - since >= InFrontFor && offered.Add(exePath) ? exePath : null;
    }
}
