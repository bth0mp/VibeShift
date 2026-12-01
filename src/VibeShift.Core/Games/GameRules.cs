using System.Text.RegularExpressions;
using VibeShift.Core.Processes;

namespace VibeShift.Core.Games;

public static class GameRules
{
    private static readonly Regex[] ExcludedFiles = Wildcards(
        "steam", "steamwebhelper", "steamservice", "EpicGamesLauncher", "EpicWebHelper", "UnityCrashHandler*",
        "CrashReport*", "*CrashHandler*", "EasyAntiCheat*", "BEService*", "vcredist*", "DXSETUP", "*Setup*",
        "*Installer*", "wallpaper32", "wallpaper64", "RobloxStudio*", "QtWebEngineProcess");

    // ponytail: name list of non-game Steam apps (tools, engines, creative apps, desktop companions that run all
    // day); upgrade path is reading the app type from Steam's appinfo.vdf, or a "Not a game" button
    private static readonly Regex[] ExcludedFolders = Wildcards(
        "wallpaper_engine", "Steamworks Shared", "OBS Studio", "Soundpad", "Lossless Scaling", "Blender", "Godot*",
        "RPG Maker*", "GameMaker*", "Aseprite", "Krita", "Substance 3D*", "Pixel Composer", "Bforartists",
        "Proton*", "Steam Linux Runtime*", "SteamVR", "Bongo*Cat*", "Desktop*Mate*", "Riot Client");

    /// <summary>A Steam install folder that holds a tool or creative app rather than a game.</summary>
    public static bool IsNonGameFolder(string folderName) => ExcludedFolders.Any(rx => rx.IsMatch(folderName));

    internal static Regex[] Wildcards(params string[] patterns) =>
        patterns.Select(p => new Regex("^" + Regex.Escape(p).Replace(@"\*", ".*") + "$", RegexOptions.IgnoreCase)).ToArray();

    private static readonly HashSet<string> Launchers = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam", "steamwebhelper", "steamservice", "EpicGamesLauncher", "EpicWebHelper", "Battle.net", "Agent",
        "EADesktop", "EABackgroundService", "EALocalHostSvc", "GalaxyClient", "GalaxyClient Helper", "RiotClientServices",
        "RiotClientUx", "upc", "UbisoftConnect", "XboxPcApp", "XboxPcAppFT", "gamingservices",
    };

    /// <summary>Game stores and their helpers: closing one can take the running game down with it.</summary>
    public static bool IsGameLauncher(string processName) => Launchers.Contains(processName);

    public static bool IsGame(string imagePath, IReadOnlyList<string> roots, IReadOnlyList<string> myGames, bool hasVisibleWindow) =>
        IsMyGame(imagePath, myGames) || (IsCandidate(imagePath, roots) && hasVisibleWindow);

    public static bool IsMyGame(string imagePath, IReadOnlyList<string> myGames) =>
        myGames.Any(g => string.Equals(g, imagePath, StringComparison.OrdinalIgnoreCase));

    /// <summary>Under a library root (on a folder boundary) and not a launcher, helper or non-game app.</summary>
    public static bool IsCandidate(string imagePath, IReadOnlyList<string> roots)
    {
        if (!roots.Any(r => imagePath.StartsWith(r.TrimEnd('\\') + @"\", StringComparison.OrdinalIgnoreCase))) return false;
        var file = Path.GetFileNameWithoutExtension(imagePath);
        if (Launchers.Contains(file) || ExcludedFiles.Any(rx => rx.IsMatch(file))) return false;
        var folders = Path.GetDirectoryName(imagePath)?.Split('\\') ?? [];
        return !folders.Any(f => ExcludedFolders.Any(rx => rx.IsMatch(f)));
    }

    // Library folders holding many games (Steam's common, EA, Xbox); Epic, GOG, Ubisoft and Battle.net roots are each one game's own folder.
    private static readonly HashSet<string> SharedRoots = new(StringComparer.OrdinalIgnoreCase) { "common", "EA Games", "XboxGames", "Riot Games" };

    // Minecraft (Java) runs as javaw.exe from its launcher's Java folder, whose own name ("runtime") says nothing.
    private static readonly string[] MinecraftJava =
        [@"\Microsoft.4297127D64EC6_8wekyb3d8bbwe\", @"\Minecraft Launcher\runtime\", @"\.minecraft\runtime\"];

    /// <summary>A game's name for "Playing ...": its install folder (Deadlock, Hood Warfare 2), else the exe's name.</summary>
    public static string DisplayName(string imagePath, IReadOnlyList<string> roots) =>
        Format.OneLine(Name(imagePath, roots)) is { Length: > 0 } name ? name : "A game"; // nothing visible in its name

    private static string Name(string imagePath, IReadOnlyList<string> roots)
    {
        if (MinecraftJava.Any(folder => imagePath.Contains(folder, StringComparison.OrdinalIgnoreCase))) return "Minecraft";
        foreach (var r in roots)
        {
            var root = r.TrimEnd('\\');
            if (!imagePath.StartsWith(root + @"\", StringComparison.OrdinalIgnoreCase)) continue;
            if (!SharedRoots.Contains(Path.GetFileName(root)))
            {
                // VALORANT's own folder is "...\VALORANT\live": named after the folder above.
                string folder = Path.GetFileName(root);
                return folder.Equals("live", StringComparison.OrdinalIgnoreCase) && Path.GetFileName(Path.GetDirectoryName(root) ?? "") is { Length: > 0 } above
                    ? above : folder;
            }
            var rest = imagePath[(root.Length + 1)..];
            int slash = rest.IndexOf('\\');
            if (slash > 0) return rest[..slash];
        }
        return Path.GetFileNameWithoutExtension(imagePath);
    }
}

/// <summary>Finds running games each poll. Image paths are cached per process instance; windows are only checked for candidates.</summary>
public sealed class GameWatcher(
    IReadOnlyList<string> roots,
    IReadOnlyList<string> myGames,
    Func<int, string?> imagePath,
    Func<int, bool> hasVisibleWindow,
    int? sessionId = null, // only this logon session's games count; null = any (tests)
    IReadOnlyList<string>? notGames = null)
{
    private readonly Dictionary<(int Pid, long CreateTime), string> paths = [];

    /// <summary>Thread-safe: Auto mode's poll and a manual switch may both scan.</summary>
    public IReadOnlyCollection<int> Scan(IReadOnlyList<ProcInfo> snapshot)
    {
        lock (paths) return ScanLocked(snapshot);
    }

    private List<int> ScanLocked(IReadOnlyList<ProcInfo> snapshot)
    {
        var live = new HashSet<(int, long)>();
        var games = new List<int>();
        foreach (var p in snapshot)
        {
            if (sessionId is { } mine && p.SessionId != mine) continue;
            var key = (p.Pid, p.CreateTime);
            live.Add(key);
            if (!paths.TryGetValue(key, out var path))
            {
                // Only a path that was read is remembered: one failed read (the process just started, anti-cheat holds
                // it) must not hide a game for its whole life. Unreadable processes are simply asked again next poll.
                if (imagePath(p.Pid) is not { } read) continue;
                paths[key] = path = read;
            }
            // My games always count; a found game counts unless the user said it isn't one ("Not a game").
            if (GameRules.IsMyGame(path, myGames)
                || (GameRules.IsCandidate(path, roots) && !GameRules.IsMyGame(path, notGames ?? []) && hasVisibleWindow(p.Pid)))
                games.Add(p.Pid);
        }
        foreach (var gone in paths.Keys.Where(k => !live.Contains(k)).ToList()) paths.Remove(gone);
        return games;
    }
}
