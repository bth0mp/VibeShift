using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace VibeShift.Core.Games;

/// <summary>
/// An installed game the Play button can start. Id is "steam:&lt;appid&gt;", "epic:&lt;AppName&gt;" or "exe:&lt;path&gt;".
/// <paramref name="InstallDir"/>: the folder its files are in, so a running program can be traced back to it; null for
/// a My games entry, which is one exe (its LaunchUri).
/// </summary>
public sealed record InstalledGame(string Id, string Name, string LaunchUri, DateTime LastPlayedUtc, string? InstallDir = null)
{
    /// <summary>Store links go to the shell; a My games exe starts in its own folder, as from Explorer (games load files relative to it).</summary>
    public System.Diagnostics.ProcessStartInfo ToStartInfo() => new(LaunchUri)
    {
        UseShellExecute = true,
        WorkingDirectory = Path.IsPathFullyQualified(LaunchUri) ? Path.GetDirectoryName(LaunchUri) ?? "" : "",
    };
}

/// <summary>Folders games get installed into, from the launchers' own records.</summary>
public static partial class GameLibraries
{
    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex SteamPathEntry();

    public static IReadOnlyList<string> ParseSteamLibraryFolders(string vdf) =>
        SteamPathEntry().Matches(vdf).Select(m => m.Groups[1].Value.Replace(@"\\", @"\")).ToList();

    /// <summary>The install folder of an Epic game, or null for engines and tools (AppCategories without "games").</summary>
    public static string? ParseEpicInstallLocation(string itemJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(itemJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("AppCategories", out var cats) && cats.ValueKind == JsonValueKind.Array
                && !cats.EnumerateArray().Any(c => string.Equals(c.GetString(), "games", StringComparison.OrdinalIgnoreCase)))
                return null;
            return root.TryGetProperty("InstallLocation", out var v) ? v.GetString() : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return null; // not JSON, or a value of the wrong kind ("InstallLocation": 5): not a game we can read
        }
    }

    [GeneratedRegex("\"(?<k>[^\"]+)\"\\s+\"(?<v>[^\"]*)\"")]
    private static partial Regex VdfPair();

    /// <summary>A fully installed Steam game from its appmanifest_*.acf, or null for tools and partial installs.</summary>
    public static InstalledGame? ParseSteamAppManifest(string acf)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in VdfPair().Matches(acf)) values.TryAdd(m.Groups["k"].Value, m.Groups["v"].Value); // top level wins
        if (!values.TryGetValue("appid", out var appId) || !values.TryGetValue("name", out var name)) return null;
        if (!uint.TryParse(appId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _)) return null; // it goes into a link
        if (!int.TryParse(values.GetValueOrDefault("StateFlags"), out var flags) || (flags & 4) == 0) return null; // 4 = fully installed
        if (GameRules.IsNonGameFolder(values.GetValueOrDefault("installdir") ?? "") || name.StartsWith("Steamworks", StringComparison.OrdinalIgnoreCase))
            return null;
        var lastPlayed = long.TryParse(values.GetValueOrDefault("LastPlayed"), out var secs) && secs > 0
            ? DateTimeOffset.FromUnixTimeSeconds(secs).UtcDateTime
            : DateTime.MinValue;
        // InstallDir is Steam's folder name here; InstalledGames puts the library's path in front of it.
        return new InstalledGame("steam:" + appId, Format.OneLine(name) is { Length: > 0 } shown ? shown : "Steam app " + appId, "steam://rungameid/" + appId, lastPlayed, values.GetValueOrDefault("installdir"));
    }

    /// <summary>An installed Epic game from its .item manifest, launched through the Epic launcher; null for engines and tools.</summary>
    public static InstalledGame? ParseEpicGame(string itemJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(itemJson);
            var root = doc.RootElement;
            string? Get(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (root.TryGetProperty("AppCategories", out var cats) && cats.ValueKind == JsonValueKind.Array
                && !cats.EnumerateArray().Any(c => string.Equals(c.GetString(), "games", StringComparison.OrdinalIgnoreCase)))
                return null;
            if (Get("AppName") is not { } app) return null;
            string id = Get("CatalogNamespace") is { } ns && Get("CatalogItemId") is { } item ? $"{ns}%3A{item}%3A{app}" : app;
            string shown = Format.OneLine(Get("DisplayName") ?? "");
            if (shown.Length == 0) shown = Format.OneLine(app);
            return new InstalledGame("epic:" + app, shown.Length > 0 ? shown : "Epic game",
                $"com.epicgames.launcher://apps/{id}?action=launch&silent=true", DateTime.MinValue,
                Get("InstallLocation") is { Length: > 0 } dir ? NormalizeDir(dir) : null);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return null; // not JSON, or a value of the wrong kind ("InstallLocation": 5): not a game we can read
        }
    }

    /// <summary>
    /// Riot's games (VALORANT, League of Legends) from the Riot Client's record of where each is installed: the keys
    /// of "associated_client" in RiotClientInstalls.json, as they are. VALORANT's is its "live" folder; GameRules names
    /// the game after the folder above that.
    /// </summary>
    public static IReadOnlyList<string> ParseRiotInstalls(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("associated_client", out var clients) || clients.ValueKind != JsonValueKind.Object) return [];
            return clients.EnumerateObject().Select(game => NormalizeDir(game.Name))
                .Where(dir => dir.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (JsonException)
        {
            return []; // not the record we know: the default folder below still finds the games
        }
    }

    private static IEnumerable<string> Riot()
    {
        var record = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Riot Games", "RiotClientInstalls.json");
        return File.Exists(record) ? ParseRiotInstalls(File.ReadAllText(record)) : [];
    }

    /// <summary>
    /// Which of the Play button's games a running program belongs to: the game whose folder it is in, or the My games
    /// entry that is this very exe. Null when it is none of them.
    /// </summary>
    public static string? Played(IReadOnlyList<InstalledGame> games, string exePath) =>
        // The entry that is this very exe first: a My games exe can sit inside a store game's folder, and which of the
        // two came first in the list used to decide (2026-11-30 review).
        (games.FirstOrDefault(g => g.InstallDir is null && string.Equals(g.LaunchUri, exePath, StringComparison.OrdinalIgnoreCase))
         ?? games.FirstOrDefault(g => g.InstallDir is { Length: > 0 } dir
             && exePath.StartsWith(dir.TrimEnd('\\') + @"\", StringComparison.OrdinalIgnoreCase)))?.Id;

    /// <summary>
    /// Most recently played first, then by name. <paramref name="seen"/>: when VibeShift itself last saw each game
    /// running (by Id). Epic's records carry no play date at all, and Steam's own may be older than what VibeShift saw.
    /// </summary>
    public static IReadOnlyList<InstalledGame> MostRecentFirst(IEnumerable<InstalledGame> games, IReadOnlyDictionary<string, DateTime> seen) =>
        games.DistinctBy(g => g.Id)
            .Select(g => seen.TryGetValue(g.Id, out var at) && at > g.LastPlayedUtc ? g with { LastPlayedUtc = at } : g)
            .OrderByDescending(g => g.LastPlayedUtc).ThenBy(g => g.Name).ToList();

    /// <summary>Games the Play button can start: Steam, Epic and the user's own list, most recently played first.</summary>
    public static IReadOnlyList<InstalledGame> InstalledGames(IReadOnlyList<string> myGames, IReadOnlyDictionary<string, DateTime>? seen = null)
    {
        var games = new List<InstalledGame>();
        Try(() =>
        {
            foreach (var lib in SteamLibraries())
            {
                var apps = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(apps)) continue;
                foreach (var acf in Directory.GetFiles(apps, "appmanifest_*.acf"))
                    Try(() => // one locked file skips one game
                    {
                        if (ParseSteamAppManifest(File.ReadAllText(acf)) is { } g)
                            games.Add(g with { InstallDir = g.InstallDir is { Length: > 0 } folder ? Path.Combine(apps, "common", folder) : null });
                    });
            }
        });
        Try(() =>
        {
            var dir = EpicManifestDir();
            if (!Directory.Exists(dir)) return;
            foreach (var item in Directory.GetFiles(dir, "*.item"))
                Try(() => { if (ParseEpicGame(File.ReadAllText(item)) is { } g) games.Add(g); });
        });
        foreach (var exe in myGames)
            games.Add(new InstalledGame("exe:" + exe.ToLowerInvariant(), Catalog.AppCatalog.Custom(exe).Name, exe, DateTime.MinValue));
        return MostRecentFirst(games, seen ?? new Dictionary<string, DateTime>());
    }

    /// <summary>Every existing library root on this PC. Each source fails independently.</summary>
    public static IReadOnlyList<string> Discover()
    {
        var roots = new List<string>();
        Try(() => roots.AddRange(Steam()));
        Try(() => roots.AddRange(Epic()));
        Try(() => roots.AddRange(Gog()));
        Try(() => roots.AddRange(Ubisoft()));
        Try(() => roots.AddRange(BattleNet()));
        Try(() => roots.AddRange(Riot()));
        Try(() =>
        {
            foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            {
                roots.Add(Path.Combine(d.Name, "Program Files", "EA Games"));
                roots.Add(Path.Combine(d.Name, "EA Games"));
                roots.Add(Path.Combine(d.Name, "XboxGames"));
                roots.Add(Path.Combine(d.Name, "Riot Games")); // where Riot installs unless told otherwise
            }
        });
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string programFiles86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (localAppData.Length > 0)
        {
            roots.Add(Path.Combine(localAppData, "Roblox"));
            // Minecraft (Java) runs as javaw.exe from its launcher's own Java folder, not from the launcher's folder:
            // the Store launcher's, the older installer's, and the oldest's.
            roots.Add(Path.Combine(localAppData, "Packages", "Microsoft.4297127D64EC6_8wekyb3d8bbwe", "LocalCache", "Local", "runtime"));
        }
        if (programFiles86.Length > 0)
        {
            roots.Add(Path.Combine(programFiles86, "Roblox"));
            roots.Add(Path.Combine(programFiles86, "Minecraft Launcher", "runtime"));
        }
        if (Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) is { Length: > 0 } roaming)
            roots.Add(Path.Combine(roaming, ".minecraft", "runtime"));
        string[] system =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            // Where per-user apps live (Cursor, VS Code, Discord, Claude) and where launchers keep their records.
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), localAppData,
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), localAppData.Length > 0 ? Path.Combine(localAppData, "Programs") : "",
        ];
        return roots.Select(NormalizeDir).Where(r => !IsTooBroad(r, system) && Directory.Exists(r))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Launchers record folders with forward slashes, quotes and trailing separators; roots are matched on backslashes.</summary>
    public static string NormalizeDir(string dir) => dir.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');

    /// <summary>
    /// A "library" that is a whole drive, Program Files, Windows or the user's profile (a damaged launcher record)
    /// would make every windowed app in it a game, and Auto mode would close the user's apps for all of them.
    /// So would a folder above one of those: C:\Users holds the profile, and with it every per-user app
    /// (2026-11-25 review).
    /// </summary>
    public static bool IsTooBroad(string root, IReadOnlyList<string> systemDirs)
    {
        root = NormalizeDir(root);
        return root.Length == 0
               || string.Equals(Path.GetPathRoot(root + @"\")?.TrimEnd('\\'), root, StringComparison.OrdinalIgnoreCase)
               || systemDirs.Any(d => d.Length > 0 && (NormalizeDir(d) + @"\").StartsWith(root + @"\", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A Battle.net game's folder from its Windows uninstall entry (they all uninstall through Blizzard Uninstaller.exe),
    /// or null for anything else, the Battle.net app itself included.
    /// </summary>
    public static string? ParseBlizzardInstall(string? uninstallString, string? installLocation)
    {
        if (uninstallString is null || string.IsNullOrWhiteSpace(installLocation)) return null;
        if (!uninstallString.Contains("Blizzard Uninstaller.exe", StringComparison.OrdinalIgnoreCase)) return null;
        if (uninstallString.Contains("--uid=battle.net", StringComparison.OrdinalIgnoreCase)) return null;
        return NormalizeDir(installLocation);
    }

    private static IEnumerable<string> Ubisoft()
    {
        using var installs = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs");
        if (installs is null) return [];
        var paths = new List<string>();
        foreach (var id in installs.GetSubKeyNames())
        {
            using var game = installs.OpenSubKey(id);
            if (game?.GetValue("InstallDir") is string dir) paths.Add(dir);
        }
        return paths;
    }

    private static IEnumerable<string> BattleNet()
    {
        var paths = new List<string>();
        foreach (var view in new[] { @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall" })
        {
            using var uninstall = Registry.LocalMachine.OpenSubKey(view);
            if (uninstall is null) continue;
            foreach (var name in uninstall.GetSubKeyNames())
            {
                using var entry = uninstall.OpenSubKey(name);
                if (ParseBlizzardInstall(entry?.GetValue("UninstallString") as string, entry?.GetValue("InstallLocation") as string) is { } dir)
                    paths.Add(dir);
            }
        }
        return paths;
    }

    private static IEnumerable<string> Steam() => SteamLibraries().Select(l => Path.Combine(l, "steamapps", "common"));

    private static IReadOnlyList<string> SteamLibraries()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        if (key?.GetValue("SteamPath") is not string steam) return [];
        steam = steam.Replace('/', '\\');
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        return File.Exists(vdf) ? ParseSteamLibraryFolders(File.ReadAllText(vdf)) : [steam];
    }

    private static string EpicManifestDir() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");

    private static IEnumerable<string> Epic()
    {
        var dir = EpicManifestDir();
        if (!Directory.Exists(dir)) return [];
        var paths = new List<string>();
        foreach (var item in Directory.GetFiles(dir, "*.item"))
            Try(() => { if (ParseEpicInstallLocation(File.ReadAllText(item)) is { } path) paths.Add(path); });
        return paths;
    }

    private static IEnumerable<string> Gog()
    {
        using var games = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
        if (games is null) return [];
        var paths = new List<string>();
        foreach (var name in games.GetSubKeyNames())
        {
            using var game = games.OpenSubKey(name);
            if (game?.GetValue("path") is string p) paths.Add(p);
        }
        return paths;
    }

    private static void Try(Action source)
    {
        try { source(); }
        // InvalidOperationException: a registry value or manifest field of an unexpected kind. Whatever one launcher's
        // records hold, the other stores' games must still be found.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            State.Log.Write("Game library source skipped: " + e.Message);
        }
    }
}
