using System.Text.RegularExpressions;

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

    // Longer than this between two looks (the looking stopped, or the PC slept), and what was in front before says
    // nothing about the time between.
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(15);

    // ponytail: a name list of programs that run other people's programs. The game is what they run, not they: with
    // python.exe on My games, every script, test run and MCP server would count as a game starting. Upgrade path:
    // ask about the script or project instead of the host. (Emulators are not here: running one is gaming.)
    private static readonly Regex[] Hosts = GameRules.Wildcards(
        "python*", "py", "java", "javaw", "node", "electron", "dotnet", "love", "lovec", "godot*", "Unity", "UnrealEditor*", "UE4Editor*");

    /// <summary>
    /// True for a program nothing has been decided about: not in a game library (found there, or left out on
    /// purpose), not on My games or Not games, not an app VibeShift has a row for, not a game store, not part of
    /// Windows, and not a program whose job is running other programs (an interpreter, a game engine's editor).
    /// </summary>
    public static bool CouldBeUnknownGame(string exePath, IReadOnlyList<string> roots, IReadOnlyList<string> myGames,
        IReadOnlyList<string> notGames, IReadOnlySet<string> appNames, string windowsDir)
    {
        string name = Path.GetFileNameWithoutExtension(exePath);
        return !Under(exePath, windowsDir) && !roots.Any(r => Under(exePath, r))
            && !GameRules.IsMyGame(exePath, myGames) && !GameRules.IsMyGame(exePath, notGames)
            && !appNames.Contains(name) && !GameRules.IsGameLauncher(name) && !Hosts.Any(host => host.IsMatch(name));
    }

    /// <summary>
    /// The program in front, if it looks like a game nobody has named: it is not VibeShift, it fills its screen,
    /// nothing has been decided about it (<paramref name="unknown"/>, i.e. <see cref="CouldBeUnknownGame"/>), and it
    /// holds real graphics memory. Asked in that order: the memory is read last, and only for a program that got that far.
    /// </summary>
    public static string? Candidate(int frontPid, int ownPid, bool fillsScreen, Func<int, string?> imagePath, Func<string, bool> unknown, Func<int, long> gpuBytes) =>
        frontPid != 0 && frontPid != ownPid && fillsScreen && imagePath(frontPid) is { } exe && unknown(exe) && gpuBytes(frontPid) >= MinGpuBytes
            ? exe : null;

    private static bool Under(string path, string dir) => path.StartsWith(dir.TrimEnd('\\') + @"\", StringComparison.OrdinalIgnoreCase);

    private string? inFront;
    private DateTime since, lastLooked;
    private readonly HashSet<string> offered = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Takes, every poll, the program that looks like a game right now (null for none). Gives it back once: when it
    /// has looked like one for a whole minute without a break.
    /// </summary>
    public string? Saw(string? exePath, DateTime nowUtc)
    {
        if (!string.Equals(exePath, inFront, StringComparison.OrdinalIgnoreCase) || nowUtc - lastLooked > Gap) { inFront = exePath; since = nowUtc; }
        lastLooked = nowUtc;
        return exePath is not null && nowUtc - since >= InFrontFor && offered.Add(exePath) ? exePath : null;
    }
}
