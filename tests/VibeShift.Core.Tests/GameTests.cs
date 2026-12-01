using VibeShift.Core.Games;
using VibeShift.Core.Processes;

namespace VibeShift.Core.Tests;

public class GameTests
{
    private const string Root = @"D:\SteamLibrary\steamapps\common";

    [Fact]
    public void Steam_vdf_paths_are_unescaped() =>
        Assert.Equal(new[] { @"C:\Program Files (x86)\Steam", @"D:\SteamLibrary" },
            GameLibraries.ParseSteamLibraryFolders("\"libraryfolders\"\n{\n\"0\"\n{\n\"path\"\t\t\"C:\\\\Program Files (x86)\\\\Steam\"\n}\n\"1\"\n{\n\"path\"\t\t\"D:\\\\SteamLibrary\"\n}\n}"));

    [Fact]
    public void Epic_manifest_install_location() =>
        Assert.Equal(@"E:\Epic\Fortnite", GameLibraries.ParseEpicInstallLocation("{\"InstallLocation\": \"E:\\\\Epic\\\\Fortnite\"}"));

    private const string DeadlockAcf = "\"AppState\"\n{\n\t\"appid\"\t\t\"1422450\"\n\t\"name\"\t\t\"Deadlock\"\n\t\"StateFlags\"\t\t\"4\"\n" +
                                       "\t\"installdir\"\t\t\"Deadlock\"\n\t\"LastPlayed\"\t\t\"1761500000\"\n\t\"UserConfig\"\n\t{\n\t\t\"name\"\t\t\"ignored\"\n\t}\n}";

    [Fact] // 1.4 Play button: Steam's app manifests list installed games and when they were last played
    public void Steam_app_manifest_is_parsed()
    {
        var g = GameLibraries.ParseSteamAppManifest(DeadlockAcf)!;
        Assert.Equal("steam:1422450", g.Id);
        Assert.Equal("Deadlock", g.Name);
        Assert.Equal("steam://rungameid/1422450", g.LaunchUri);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1761500000).UtcDateTime, g.LastPlayedUtc);
    }

    [Theory] // 1.4: Steam tools and half-installed games aren't offered to play
    [InlineData("\"AppState\"\n{\n\"appid\" \"228980\"\n\"name\" \"Steamworks Common Redistributables\"\n\"StateFlags\" \"4\"\n\"installdir\" \"Steamworks Shared\"\n}")]
    [InlineData("\"AppState\"\n{\n\"appid\" \"431960\"\n\"name\" \"Wallpaper Engine\"\n\"StateFlags\" \"4\"\n\"installdir\" \"wallpaper_engine\"\n}")]
    [InlineData("\"AppState\"\n{\n\"appid\" \"1493710\"\n\"name\" \"Proton Experimental\"\n\"StateFlags\" \"4\"\n\"installdir\" \"Proton - Experimental\"\n}")]
    [InlineData("\"AppState\"\n{\n\"appid\" \"1422450\"\n\"name\" \"Deadlock\"\n\"StateFlags\" \"1026\"\n\"installdir\" \"Deadlock\"\n}")]
    public void Steam_tools_and_partial_installs_are_skipped(string acf) => Assert.Null(GameLibraries.ParseSteamAppManifest(acf));

    [Fact] // the id goes into the link that starts the game (steam://rungameid/...) and into a name: digits or nothing
    public void A_Steam_manifest_whose_id_is_not_a_number_is_skipped() =>
        Assert.Null(GameLibraries.ParseSteamAppManifest("\"AppState\"\n{\n\"appid\" \"730/../x\"\n\"name\" \"Counter-Strike 2\"\n\"StateFlags\" \"4\"\n\"installdir\" \"cs2\"\n}"));

    [Fact] // 1.4: Epic games launch through the Epic launcher's own link
    public void Epic_game_is_parsed()
    {
        var g = GameLibraries.ParseEpicGame("{\"DisplayName\": \"Fortnite\", \"AppName\": \"Fortnite\", \"CatalogNamespace\": \"fn\", " +
                                            "\"CatalogItemId\": \"4fe75bbc\", \"AppCategories\": [\"games\"]}")!;
        Assert.Equal("epic:Fortnite", g.Id);
        Assert.Equal("com.epicgames.launcher://apps/fn%3A4fe75bbc%3AFortnite?action=launch&silent=true", g.LaunchUri);
        Assert.Null(GameLibraries.ParseEpicGame("{\"DisplayName\": \"Unreal\", \"AppName\": \"UE_5\", \"AppCategories\": [\"engines\"]}"));
    }

    private static readonly InstalledGame[] Library =
    [
        new("steam:1422450", "Deadlock", "steam://rungameid/1422450", new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc), @"D:\SteamLibrary\steamapps\common\Deadlock"),
        new("epic:Fortnite", "Fortnite", "com.epicgames.launcher://apps/Fortnite?action=launch&silent=true", DateTime.MinValue, @"D:\Epic Games\Fortnite"),
        new("exe:c:\\games\\emu\\emu.exe", "Emu", @"C:\Games\Emu\emu.exe", DateTime.MinValue),
    ];

    [Fact] // 2026-11-30: a game's records say where it is installed, so a running exe can be traced back to its game
    public void A_games_records_say_where_it_is_installed()
    {
        Assert.Equal("Deadlock", GameLibraries.ParseSteamAppManifest(DeadlockAcf)!.InstallDir); // Steam's folder name; its library is added by the caller
        Assert.Equal(@"D:\Epic Games\Fortnite", GameLibraries.ParseEpicGame(
            "{\"DisplayName\": \"Fortnite\", \"AppName\": \"Fortnite\", \"InstallLocation\": \"D:/Epic Games/Fortnite/\", \"AppCategories\": [\"games\"]}")!.InstallDir);
    }

    [Theory] // which of the Play button's games a running program is
    [InlineData(@"D:\SteamLibrary\steamapps\common\Deadlock\game\bin\win64\deadlock.exe", "steam:1422450")]
    [InlineData(@"d:\epic games\fortnite\FortniteGame\Binaries\Win64\FortniteClient-Win64-Shipping.exe", "epic:Fortnite")]
    [InlineData(@"C:\GAMES\EMU\EMU.EXE", "exe:c:\\games\\emu\\emu.exe")] // a My games entry is its own exe, and only that
    [InlineData(@"C:\Games\Emu\tools\helper.exe", null)]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Deadlock 2\deadlock.exe", null)] // another game whose folder merely starts the same
    [InlineData(@"C:\Windows\System32\charmap.exe", null)]
    public void A_running_program_is_traced_to_its_game(string exe, string? id) => Assert.Equal(id, GameLibraries.Played(Library, exe));

    [Fact] // 2026-11-30 review: a My games exe inside a Steam game's folder went to whichever entry was listed first
    public void A_my_games_exe_inside_a_store_games_folder_is_its_own_entry()
    {
        const string modded = @"D:\SteamLibrary\steamapps\common\Deadlock\mods\launcher.exe";
        var mine = new InstalledGame("exe:" + modded.ToLowerInvariant(), "Modded", modded, DateTime.MinValue);
        Assert.Equal(mine.Id, GameLibraries.Played([.. Library, mine], modded));
        Assert.Equal(mine.Id, GameLibraries.Played([mine, .. Library], modded));
        // the game's own exe is still the game's
        Assert.Equal("steam:1422450", GameLibraries.Played([mine, .. Library], @"D:\SteamLibrary\steamapps\common\Deadlock\game\bin\win64\deadlock.exe"));
    }

    [Fact] // Epic's records carry no play date, so an Epic game was never "the game you played last" (README)
    public void A_game_seen_running_counts_as_played_then()
    {
        var yesterday = new DateTime(2026, 11, 29, 21, 0, 0, DateTimeKind.Utc);
        var ordered = GameLibraries.MostRecentFirst(Library, new Dictionary<string, DateTime> { ["epic:Fortnite"] = yesterday });
        Assert.Equal(new[] { "epic:Fortnite", "steam:1422450", "exe:c:\\games\\emu\\emu.exe" }, ordered.Select(g => g.Id));
        Assert.Equal(yesterday, ordered[0].LastPlayedUtc);

        // Steam's own date wins when it is the later one; with nothing seen, the order is Steam's, then by name
        var older = new Dictionary<string, DateTime> { ["steam:1422450"] = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc) };
        Assert.Equal(new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc), GameLibraries.MostRecentFirst(Library, older)[0].LastPlayedUtc);
        Assert.Equal(new[] { "steam:1422450", "exe:c:\\games\\emu\\emu.exe", "epic:Fortnite" },
            GameLibraries.MostRecentFirst(Library, new Dictionary<string, DateTime>()).Select(g => g.Id));
    }

    [Fact] // review I3: engines and tools from Epic aren't games
    public void Epic_manifest_without_games_category_is_skipped()
    {
        Assert.Null(GameLibraries.ParseEpicInstallLocation("{\"InstallLocation\": \"E:\\\\UE_5.4\", \"AppCategories\": [\"engines\"]}"));
        Assert.Equal(@"D:\Epic Games\Fortnite",
            GameLibraries.ParseEpicInstallLocation("{\"InstallLocation\": \"D:\\\\Epic Games\\\\Fortnite\", \"AppCategories\": [\"games\", \"applications\"]}"));
    }

    [Theory] // Battle.net games are listed under Windows' uninstall entries; the Battle.net app itself is not a game
    [InlineData("\"C:\\ProgramData\\Battle.net\\Agent\\Blizzard Uninstaller.exe\" --lang=enUS --uid=fenris --displayname=\"Diablo IV\"", @"D:\games\Diablo IV", @"D:\games\Diablo IV")]
    [InlineData("\"C:\\ProgramData\\Battle.net\\Agent\\Blizzard Uninstaller.exe\" --lang=enUS --uid=prometheus --displayname=\"Overwatch\"", @"D:\games\Overwatch\", @"D:\games\Overwatch")]
    [InlineData("\"C:\\ProgramData\\Battle.net\\Agent\\Blizzard Uninstaller.exe\" --lang=enUS --uid=battle.net --displayname=\"Battle.net\"", @"D:\Battlenet\Battle.net", null)]
    [InlineData("MsiExec.exe /X{1234}", @"C:\Program Files\Something", null)]
    [InlineData("\"C:\\ProgramData\\Battle.net\\Agent\\Blizzard Uninstaller.exe\" --uid=fenris", "", null)]
    [InlineData(null, @"D:\games\Diablo IV", null)]
    public void Blizzard_game_folder_comes_from_its_uninstall_entry(string? uninstall, string? location, string? expected) =>
        Assert.Equal(expected, GameLibraries.ParseBlizzardInstall(uninstall, location));

    [Fact] // Ubisoft Connect writes "C:/.../games/XDefiant/"; roots are matched on backslashes with no trailing one
    public void Launcher_folders_are_normalized() =>
        Assert.Equal(@"C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher\games\XDefiant",
            GameLibraries.NormalizeDir("C:/Program Files (x86)/Ubisoft/Ubisoft Game Launcher/games/XDefiant/"));

    [Theory] // a launcher record pointing at a whole drive or Program Files would make every windowed app there "a game"
    [InlineData(@"D:\", true)]
    [InlineData(@"D:", true)]
    [InlineData(@"C:\Program Files", true)]
    [InlineData(@"C:\Program Files (x86)\", true)]
    [InlineData(@"C:\Windows", true)]
    [InlineData("", true)]
    [InlineData(@"D:\games\Overwatch", false)]
    [InlineData(@"C:\Program Files (x86)\Steam\steamapps\common", false)]
    // 2026-11-25 review: only an exact match was refused, so a record saying C:\Users made Cursor and VS Code "games"
    [InlineData(@"C:\Users", true)]
    [InlineData(@"C:\Users\bob\AppData", true)]
    [InlineData(@"C:\Users\bob\AppData\Local\Programs", true)]
    [InlineData(@"C:\ProgramData", true)]
    [InlineData(@"C:\Users\bob\Games\Hades", false)]
    [InlineData(@"C:\Users\bob\AppData\Local\Roblox\Versions", false)]
    [InlineData(@"C:\Program", false)] // a name that merely starts the same isn't a folder above
    public void Folders_too_broad_to_be_a_game_library_are_refused(string root, bool tooBroad) =>
        Assert.Equal(tooBroad, GameLibraries.IsTooBroad(root,
        [
            @"C:\Program Files", @"C:\Program Files (x86)", @"C:\Windows", @"C:\Users\bob", @"C:\ProgramData",
            @"C:\Users\bob\AppData\Local", @"C:\Users\bob\AppData\Local\Programs",
        ]));

    [Fact] // 2026-11-30: the Riot Client keeps one record of where each of its games is installed
    public void Riot_game_folders_come_from_the_Riot_Clients_own_record()
    {
        const string record = "{\"associated_client\": {" +
                              "\"C:/Riot Games/League of Legends/\": \"C:/Riot Games/Riot Client/RiotClientServices.exe\", " +
                              "\"D:/Games/VALORANT/live/\": \"C:/Riot Games/Riot Client/RiotClientServices.exe\"}, " +
                              "\"rc_default\": \"C:/Riot Games/Riot Client/RiotClientServices.exe\"}";
        // VALORANT's files sit in a "live" folder. It stays the folder that is searched (2026-11-30 review: the folder
        // above a "live" folder can be anything, Documents included); only the game's name comes from the one above it.
        Assert.Equal(new[] { @"C:\Riot Games\League of Legends", @"D:\Games\VALORANT\live" }, GameLibraries.ParseRiotInstalls(record));
        Assert.Empty(GameLibraries.ParseRiotInstalls("{\"rc_default\": \"x\"}"));
        Assert.Empty(GameLibraries.ParseRiotInstalls("{\"associated_client\": 5}"));
        Assert.Empty(GameLibraries.ParseRiotInstalls("not json"));
    }

    [Theory] // 2026-11-30: Riot, Roblox and Minecraft games are found, and named after the game
    [InlineData(@"D:\Games\VALORANT\live\ShooterGame\Binaries\Win64\VALORANT-Win64-Shipping.exe", @"D:\Games\VALORANT\live", "VALORANT")]
    [InlineData(@"C:\Riot Games\League of Legends\Game\League of Legends.exe", @"C:\Riot Games", "League of Legends")] // the default folder, on any drive
    [InlineData(@"C:\Users\bob\AppData\Local\Roblox\Versions\version-1a2b\RobloxPlayerBeta.exe", @"C:\Users\bob\AppData\Local\Roblox", "Roblox")]
    [InlineData(@"C:\Users\bob\AppData\Local\Packages\Microsoft.4297127D64EC6_8wekyb3d8bbwe\LocalCache\Local\runtime\java-runtime-delta\windows-x64\java-runtime-delta\bin\javaw.exe",
        @"C:\Users\bob\AppData\Local\Packages\Microsoft.4297127D64EC6_8wekyb3d8bbwe\LocalCache\Local\runtime", "Minecraft")]
    [InlineData(@"C:\Program Files (x86)\Minecraft Launcher\runtime\jre-legacy\windows-x64\jre-legacy\bin\javaw.exe",
        @"C:\Program Files (x86)\Minecraft Launcher\runtime", "Minecraft")]
    public void Riot_Roblox_and_Minecraft_games_are_found_and_named(string path, string root, string name)
    {
        Assert.True(GameRules.IsCandidate(path, [root]));
        Assert.Equal(name, GameRules.DisplayName(path, [root]));
    }

    [Theory] // ...but not the things beside them: Roblox Studio makes games, and the Riot Client is a store
    [InlineData(@"C:\Users\bob\AppData\Local\Roblox\Versions\version-1a2b\RobloxStudioBeta.exe", @"C:\Users\bob\AppData\Local\Roblox")]
    [InlineData(@"C:\Riot Games\Riot Client\UX\RiotClientUxRender.exe", @"C:\Riot Games")]
    // Roblox Studio's built-in browser lives in the same folders as the player (2026-11-30 review)
    [InlineData(@"C:\Users\bob\AppData\Local\Roblox\Versions\version-9z8y\QtWebEngineProcess.exe", @"C:\Users\bob\AppData\Local\Roblox")]
    [InlineData(@"C:\Riot Games\Riot Client\RiotClientServices.exe", @"C:\Riot Games")]
    public void What_sits_beside_those_games_is_not_a_game(string path, string root) => Assert.False(GameRules.IsCandidate(path, [root]));

    [Theory] // a store's own window under a library root is not a game
    [InlineData(@"D:\games\Battle.net\Battle.net.exe")]
    [InlineData(@"D:\games\Ubisoft\UbisoftConnect.exe")]
    public void Game_store_apps_are_not_games(string path) => Assert.False(GameRules.IsCandidate(path, [@"D:\games"]));

    [Theory] // review I3: creative tools sold on Steam aren't games
    [InlineData(@"D:\SteamLibrary\steamapps\common\Blender\blender.exe")]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Godot Engine\godot.exe")]
    [InlineData(@"D:\SteamLibrary\steamapps\common\RPG Maker MZ\RPGMZ.exe")]
    public void Steam_creative_tools_are_not_games(string path) =>
        Assert.False(GameRules.IsGame(path, new[] { Root }, Array.Empty<string>(), true));

    [Theory] // audit A8: desktop companions run all day next to work; Auto mode mustn't close AI apps for them
    [InlineData(@"D:\SteamLibrary\steamapps\common\BongoCat\BongoCat.exe")]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Bongo Cat\Bongo Cat.exe")]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Desktop Mate\DesktopMate.exe")]
    public void Steam_desktop_companions_are_not_games(string path) =>
        Assert.False(GameRules.IsGame(path, new[] { Root }, Array.Empty<string>(), true));

    [Fact] // audit A5: a My games exe starts in its own folder, as from Explorer, not in VibeShift's (System32 at login)
    public void Play_starts_an_exe_game_in_its_own_folder()
    {
        var exe = new InstalledGame("exe:c:\\games\\emu\\emu.exe", "Emu", @"C:\Games\Emu\emu.exe", DateTime.MinValue).ToStartInfo();
        Assert.Equal(@"C:\Games\Emu\emu.exe", exe.FileName);
        Assert.Equal(@"C:\Games\Emu", exe.WorkingDirectory);
        Assert.True(exe.UseShellExecute);
        var steam = new InstalledGame("steam:1422450", "Deadlock", "steam://rungameid/1422450", DateTime.MinValue).ToStartInfo();
        Assert.Equal("steam://rungameid/1422450", steam.FileName);
        Assert.Equal("", steam.WorkingDirectory);
        Assert.True(steam.UseShellExecute);
    }

    [Theory] // Review Focus 4
    [InlineData(@"D:\SteamLibrary\steamapps\common\Deadlock\game\bin\win64\deadlock.exe", true, true)]
    [InlineData(@"d:\steamlibrary\STEAMAPPS\common\Deadlock\deadlock.exe", true, true)]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Deadlock\deadlock.exe", false, false)]
    [InlineData(@"D:\SteamLibrary\steamapps\common2\Other\other.exe", true, false)]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Deadlock\UnityCrashHandler64.exe", true, false)]
    [InlineData(@"D:\SteamLibrary\steamapps\common\wallpaper_engine\wallpaper32.exe", true, false)]
    public void IsGame(string path, bool window, bool expected)
    {
        Assert.Equal(expected, GameRules.IsGame(path, new[] { Root }, Array.Empty<string>(), window));
        Assert.Equal(expected, GameRules.IsGame(path, new[] { Root + @"\" }, Array.Empty<string>(), window));
    }

    [Fact]
    public void My_games_count_anywhere_without_window() =>
        Assert.True(GameRules.IsGame(@"C:\Riot Games\VALORANT\live\VALORANT.exe", new[] { Root },
            new[] { @"c:\riot games\valorant\live\valorant.exe" }, false));

    [Fact] // 1.0.1 review #12: another signed-in user's game doesn't switch this user's apps
    public void Watcher_ignores_other_sessions()
    {
        var w = new GameWatcher(new[] { Root }, Array.Empty<string>(), _ => Root + @"\G\g.exe", _ => true, sessionId: 1);
        Assert.Empty(w.Scan(new[] { new ProcInfo(50, 1, "g", 10, 100, SessionId: 2) }));
        Assert.Equal(new[] { 51 }, w.Scan(new[] { new ProcInfo(51, 1, "g", 10, 100, SessionId: 1) }));
    }

    [Fact] // "Not a game": an idle game or companion left running would otherwise hold gaming mode (and Auto mode) forever
    public void Watcher_skips_what_the_user_said_is_not_a_game()
    {
        var paths = new Dictionary<int, string> { [50] = Root + @"\Rusty's Retirement\Rusty.exe", [51] = Root + @"\Deadlock\deadlock.exe" };
        var w = new GameWatcher(new[] { Root }, Array.Empty<string>(), pid => paths[pid], _ => true,
            notGames: new[] { (Root + @"\Rusty's Retirement\Rusty.exe").ToUpperInvariant() });
        Assert.Equal(new[] { 51 }, w.Scan(new[] { new ProcInfo(50, 1, "Rusty", 10, 100), new ProcInfo(51, 1, "deadlock", 10, 100) }));
    }

    [Fact] // an exe the user added to My games is a game, whatever else they said
    public void My_games_win_over_not_games()
    {
        const string exe = @"C:\Emu\emu.exe";
        var w = new GameWatcher(new[] { Root }, new[] { exe }, _ => exe, _ => false, notGames: new[] { exe });
        Assert.Equal(new[] { 7 }, w.Scan(new[] { new ProcInfo(7, 1, "emu", 10, 100) }));
    }

    [Theory] // Home says "Playing <name>": the install folder reads better than the exe ("deadlock", "r5apex_dx12")
    [InlineData(@"D:\SteamLibrary\steamapps\common\Deadlock\game\bin\win64\deadlock.exe", "Deadlock")]
    [InlineData(@"d:\steamlibrary\steamapps\common\Hood Warfare 2\HW2.exe", "Hood Warfare 2")]
    [InlineData(@"C:\XboxGames\Forza Horizon 5\Content\ForzaHorizon5.exe", "Forza Horizon 5")]
    [InlineData(@"D:\Epic Games\Fortnite\FortniteGame\Binaries\Win64\FortniteClient-Win64-Shipping.exe", "Fortnite")] // Epic's root is the game
    [InlineData(@"C:\Emu\emu.exe", "emu")]
    public void Game_display_name(string path, string expected) =>
        Assert.Equal(expected, GameRules.DisplayName(path, new[] { Root, @"C:\XboxGames", @"D:\Epic Games\Fortnite" }));

    [Fact]
    public void Watcher_detects_game_once_its_window_appears_and_caches_paths()
    {
        int pathCalls = 0;
        bool window = false;
        var w = new GameWatcher(new[] { Root }, Array.Empty<string>(), _ => { pathCalls++; return Root + @"\G\g.exe"; }, _ => window);
        var snap = new[] { new ProcInfo(50, 1, "g", 10, 100) };
        Assert.Empty(w.Scan(snap));
        window = true;
        Assert.Equal(new[] { 50 }, w.Scan(snap));
        Assert.Equal(1, pathCalls);
    }

    [Fact] // 2026-11 audit: one failed read (the process just started, anti-cheat holds it) hid that game for its whole life
    public void Watcher_retries_a_path_it_could_not_read()
    {
        string? path = null;
        var w = new GameWatcher(new[] { Root }, Array.Empty<string>(), _ => path, _ => true);
        var snap = new[] { new ProcInfo(50, 1, "g", 10, 100) };
        Assert.Empty(w.Scan(snap));
        path = Root + @"\G\g.exe";
        Assert.Equal(new[] { 50 }, w.Scan(snap));
    }

    [Theory] // 2026-11 audit: these threw InvalidOperationException, which stopped every store's detection, not just Epic's
    [InlineData("[]")]
    [InlineData("5")]
    [InlineData("{\"InstallLocation\": 5}")]
    [InlineData("{\"InstallLocation\": \"D:\\\\Epic\\\\X\", \"AppCategories\": [1]}")]
    [InlineData("{\"AppName\": 7, \"AppCategories\": {}}")]
    public void Odd_epic_manifests_are_skipped_without_throwing(string json)
    {
        _ = GameLibraries.ParseEpicInstallLocation(json); // must not throw
        Assert.Null(GameLibraries.ParseEpicGame(json));
    }
}
