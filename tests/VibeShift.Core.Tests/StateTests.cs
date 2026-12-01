using VibeShift.Core.Catalog;
using VibeShift.Core.State;

namespace VibeShift.Core.Tests;

public sealed class StateTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "vibeshift-test-" + Guid.NewGuid().ToString("N"));

    private JsonStore Store() => new(dir);

    public StateTests() => Directory.CreateDirectory(dir);

    public void Dispose() => Directory.Delete(dir, recursive: true);

    [Fact]
    public void Missing_files_give_defaults()
    {
        var s = Store().LoadSettings();
        Assert.Equal(ThemeChoice.System, s.Theme);
        Assert.Equal(5, s.ForceCloseSeconds);
        Assert.Equal(new[] { "SysMain", "WSearch" }, s.BoostServices);
        Assert.False(s.AutoMode || s.ExtraBoost || s.StartWithWindows);
        Assert.Null(Store().LoadSession());
    }

    [Fact] // files written by 1.10.1 and earlier have neither property: protect unsaved work by default, nothing left open
    public void Files_from_before_apps_were_left_open_load_with_the_defaults()
    {
        File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"ForceCloseSeconds\": 10}");
        File.WriteAllText(Path.Combine(dir, "session.json"), "{\"Automatic\": true}");
        Assert.True(Store().LoadSettings().KeepAppsThatAsk);
        Assert.Empty(Store().LoadSession()!.LeftOpen);
        Assert.False(Store().LoadSettings().CloseGameAppsAfter); // 2026-11-30: off, so an update closes nothing new
        Assert.Equal(0, Store().LoadSession()!.KilledGpuBytes);
        Assert.Empty(Store().LoadSettings().GamesPlayed);
        Assert.False(Store().LoadSettings().ToldAboutTray); // said once, the first time the window is closed
        Assert.Null(Store().LoadSettings().LastRunVersion); // nothing written down yet: not the same as "an older version"
        Assert.Null(Store().LoadSettings().AutoPausedUntilUtc); // "Pause for 1 hour" was never clicked
        Assert.Empty(Store().LoadSession()!.OpenedForGame);
        Assert.Empty(Store().LoadSession()!.Played); // the games seen this session, for the welcome back

        File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"KeepAppsThatAsk\": false}");
        File.WriteAllText(Path.Combine(dir, "session.json"), "{\"LeftOpen\": [null, \"vscode\"], \"OpenedForGame\": [null, \"custom:c:\\\\obs\\\\obs64.exe\"], \"Played\": [null, \"Deadlock\"]}");
        Assert.Equal(new[] { "Deadlock" }, Store().LoadSession()!.Played);
        Assert.False(Store().LoadSettings().KeepAppsThatAsk);
        Assert.Equal(new[] { "vscode" }, Store().LoadSession()!.LeftOpen);
        Assert.Equal(new[] { @"custom:c:\obs\obs64.exe" }, Store().LoadSession()!.OpenedForGame);
    }

    [Fact] // an older copy put back over a newer one saves what it knows. What it doesn't know (the newer one's settings)
           // must come through that save untouched, or going back a version costs them (2026-11-30 review).
    public void Settings_from_a_newer_version_survive_a_save_by_this_one()
    {
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, "{\"ForceCloseSeconds\": 10, \"SomethingNewer\": {\"On\": true}, \"AnotherNewOne\": 7}");
        var store = Store();
        var s = store.LoadSettings();
        s.ForceCloseSeconds = 15;
        store.SaveSettings(s.Clone()); // through a copy too, as background work takes one
        string saved = File.ReadAllText(path);
        Assert.Contains("\"SomethingNewer\"", saved, StringComparison.Ordinal);
        Assert.Contains("\"AnotherNewOne\": 7", saved, StringComparison.Ordinal);
        Assert.Equal(15, Store().LoadSettings().ForceCloseSeconds);
    }

    [Fact] // "Was X a game?": what waits for an answer survives a restart; a hand-edited null does not
    public void Game_guesses_are_saved_and_a_null_is_dropped()
    {
        Assert.Empty(Store().LoadSettings().GameGuesses);
        File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"GameGuesses\": [null, \"D:\\\\Games\\\\Hades\\\\Hades.exe\"]}");
        Assert.Equal(new[] { @"D:\Games\Hades\Hades.exe" }, Store().LoadSettings().GameGuesses);
    }

    [Fact] // 2026-11-27 review: with no wait at all, every app still answers when it is looked at, and all were "left open"
    public void A_hand_edited_wait_of_nothing_becomes_one_second()
    {
        File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"ForceCloseSeconds\": 0}");
        Assert.Equal(1, Store().LoadSettings().ForceCloseSeconds);
        File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"ForceCloseSeconds\": -5}");
        Assert.Equal(1, Store().LoadSettings().ForceCloseSeconds);
        File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"ForceCloseSeconds\": 30}");
        Assert.Equal(30, Store().LoadSettings().ForceCloseSeconds);
    }

    [Fact]
    public void Settings_and_session_round_trip()
    {
        var s = new Settings { Theme = ThemeChoice.Light, ForceCloseSeconds = 10 };
        s.Toggles["mcp"] = false;
        s.CustomApps.Add(@"C:\Tools\thing.exe");
        Store().SaveSettings(s);

        var session = new SessionState { Automatic = true, AvailBefore = 1, AvailAfter = 3, WslShutDown = true };
        session.Closed.Add(new ClosedApp("chatgpt", "ChatGPT", null, "OpenAI.ChatGPT!App"));
        session.ClosedEntryIds.Add("mcp");
        Store().SaveSession(session);

        var s2 = Store().LoadSettings();
        Assert.Equal(ThemeChoice.Light, s2.Theme);
        Assert.Equal(10, s2.ForceCloseSeconds);
        Assert.False(s2.Toggles["mcp"]);
        Assert.Equal(new[] { @"C:\Tools\thing.exe" }, s2.CustomApps);
        Assert.Contains("\"Light\"", File.ReadAllText(Path.Combine(dir, "settings.json"))); // enums as strings

        var r = Store().LoadSession()!;
        Assert.True(r.Automatic && r.WslShutDown);
        Assert.Equal(3, r.AvailAfter);
        Assert.Equal(session.Closed, r.Closed);
        Assert.Equal(new[] { "mcp" }, r.ClosedEntryIds);

        Store().ClearSession();
        Assert.Null(Store().LoadSession());
    }

    [Fact] // Review Focus 2
    public void Corrupt_files_are_set_aside_and_defaults_used()
    {
        File.WriteAllText(Path.Combine(dir, "settings.json"), "{ \"Theme\": ");
        File.WriteAllText(Path.Combine(dir, "session.json"), "garbage");
        Assert.Equal(5, Store().LoadSettings().ForceCloseSeconds);
        Assert.Null(Store().LoadSession());
        Assert.True(File.Exists(Path.Combine(dir, "settings.json.bad")));
        Assert.True(File.Exists(Path.Combine(dir, "session.json.bad")));
    }

    [Fact] // M2: a locked file isn't corrupt, and must not crash startup
    public void Locked_settings_file_gives_defaults_without_crashing()
    {
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, "{}");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(5, Store().LoadSettings().ForceCloseSeconds);
        Assert.False(File.Exists(path + ".bad"));
    }

    [Fact] // 2026-11 audit: defaults loaded because the file was locked get saved within seconds (the first refresh
           // records a launch target), which silently replaced every toggle, custom app and game the user had
    public void A_file_that_could_not_be_read_is_kept_when_defaults_are_saved_over_it()
    {
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, "{\"ForceCloseSeconds\": 30}");
        var store = Store();
        Settings loaded;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) loaded = store.LoadSettings();
        Assert.Equal(5, loaded.ForceCloseSeconds); // defaults: the real file was locked
        Assert.True(store.SettingsUnread); // a save nobody asked for (the version, written down at startup) holds off

        store.SaveSettings(loaded);
        Assert.False(store.SettingsUnread);
        Assert.Contains("30", File.ReadAllText(path + ".unread"));
        store.SaveSettings(loaded); // later saves leave the kept copy alone
        Assert.Contains("30", File.ReadAllText(path + ".unread"));
    }

    [Fact] // 2026-11-23 review: still locked at the first save, no copy could be made, the mark was dropped anyway,
           // and the next save replaced the user's settings with defaults
    public void A_file_still_locked_at_the_first_save_is_not_replaced()
    {
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, "{\"ForceCloseSeconds\": 30}");
        var store = Store();
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var loaded = store.LoadSettings();
            Assert.ThrowsAny<IOException>(() => store.SaveSettings(loaded));
        }
        Assert.Contains("30", File.ReadAllText(path));
        store.SaveSettings(new Settings());
        Assert.Contains("30", File.ReadAllText(path + ".unread"));
    }

    [Fact] // a hand-edited entry without an id loaded as null, and every switch back threw
    public void A_closed_app_missing_its_id_is_dropped_on_load()
    {
        File.WriteAllText(Path.Combine(dir, "session.json"),
            "{\"Closed\": [{\"Name\": \"X\", \"ExePath\": \"C:\\\\x.exe\"}, {\"EntryId\": \"cursor\", \"Name\": \"Cursor\"}]}");
        var closed = Store().LoadSession()!.Closed;
        Assert.Equal("cursor", Assert.Single(closed).EntryId);
    }

    [Fact] // a file read fine is never copied aside
    public void A_file_that_was_read_leaves_no_unread_copy()
    {
        var store = Store();
        store.SaveSettings(new Settings());
        store.SaveSettings(store.LoadSettings());
        Assert.False(File.Exists(Path.Combine(dir, "settings.json.unread")));
    }

    [Fact] // antivirus or a backup tool holding session.json for a moment must not leave gaming mode stuck on disk
    public void Clearing_the_session_waits_out_a_brief_lock()
    {
        var store = Store();
        store.SaveSession(new SessionState());
        var path = Path.Combine(dir, "session.json");
        var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        // Released from its own thread, not the pool: on CI's two cores a pool task started too late, after the
        // 800 ms of retries had run out (the first version of this test failed there).
        var release = new Thread(() =>
        {
            Thread.Sleep(100);
            locked.Dispose();
        });
        release.Start();
        try
        {
            store.ClearSession();
        }
        finally
        {
            release.Join(); // so the folder can be deleted whatever happened
        }
        Assert.False(File.Exists(path));
    }

    [Fact] // M2: valid JSON with a null list would otherwise throw later on every click
    public void Null_collections_are_treated_as_corrupt()
    {
        File.WriteAllText(Path.Combine(dir, "session.json"), "{\"Closed\": null}");
        Assert.Null(Store().LoadSession());
        Assert.True(File.Exists(Path.Combine(dir, "session.json.bad")));
    }

    [Fact] // audit A2: a removed app kept launching as a vibe/game app, with no row left to untick
    public void Removing_a_custom_app_forgets_every_choice_for_it()
    {
        const string obs = @"C:\x\obs64.exe", keep = @"C:\x\keep.exe";
        string id = AppCatalog.Custom(obs).Id, keepId = AppCatalog.Custom(keep).Id;
        var s = new Settings();
        s.CustomApps.AddRange([obs, keep]);
        s.Toggles[id] = true;
        s.VibeApps.AddRange([id, keepId, "claude-desktop"]);
        s.GameApps.Add(id);
        s.LaunchTargets[id] = new ClosedApp(id, "OBS", obs, null);

        s.RemoveCustomApp(id);

        Assert.Equal(new[] { keep }, s.CustomApps);
        Assert.Equal(new[] { keepId, "claude-desktop" }, s.VibeApps);
        Assert.Empty(s.GameApps);
        Assert.Empty(s.LaunchTargets);
        Assert.False(s.Toggles.ContainsKey(id));
    }

    [Fact] // audit A9: Discord/OBS opened for gaming aren't AI apps: "Open all" mustn't launch them, the Vibe page can't close them
    public void An_app_opened_for_gaming_is_not_a_vibe_app()
    {
        var s = new Settings();
        var obs = AppCatalog.Custom(@"C:\x\obs64.exe");
        var claude = AppCatalog.BuiltIn.Single(e => e.Id == "claude-desktop");
        Assert.True(s.IsVibeApp(obs)); // an app the user added may be their own AI tool
        s.GameApps.Add(obs.Id);
        Assert.False(s.IsVibeApp(obs));
        Assert.True(s.IsVibeApp(claude));
        Assert.False(s.IsVibeApp(AppCatalog.BuiltIn.Single(e => e.Id == "browsers")));
    }

    [Fact] // 2026-11-30 review: an editor added in an update is off, and "Close all" on the Vibe page closed it anyway
    public void An_editor_added_in_an_update_is_a_vibe_app_only_once_switched_on()
    {
        var s = new Settings();
        var zed = AppCatalog.BuiltIn.Single(e => e.Id == "zed");
        Assert.False(s.IsVibeApp(zed));
        s.Toggles["zed"] = true;
        Assert.True(s.IsVibeApp(zed));
        s.Toggles["zed"] = false;
        Assert.False(s.IsVibeApp(zed));
        Assert.All(new[] { "antigravity", "kiro" }, id => Assert.False(s.IsVibeApp(AppCatalog.BuiltIn.Single(e => e.Id == id))));
        Assert.True(s.IsVibeApp(AppCatalog.BuiltIn.Single(e => e.Id == "cursor"))); // the older rows: as before, whatever their switch says
    }

    [Fact] // audit A2: settings an older version left behind are repaired on load
    public void Leftovers_of_a_removed_custom_app_are_dropped_on_load()
    {
        File.WriteAllText(Path.Combine(dir, "settings.json"), """
            {"VibeApps": ["custom:c:\\x\\obs64.exe", "claude-desktop"], "GameApps": ["custom:c:\\x\\obs64.exe"],
             "LaunchTargets": {"custom:c:\\x\\obs64.exe": {"EntryId": "custom:c:\\x\\obs64.exe", "Name": "OBS", "ExePath": "C:\\x\\obs64.exe", "Aumid": null}}}
            """);
        var s = Store().LoadSettings();
        Assert.Equal(new[] { "claude-desktop" }, s.VibeApps);
        Assert.Empty(s.GameApps);
        Assert.Empty(s.LaunchTargets);
    }

    [Fact] // 1.0.1 review #1: 1.0.0 covered M365 Copilot under the Copilot toggle; an upgrade keeps that choice
    public void Upgraded_copilot_choice_carries_over_to_m365_copilot()
    {
        var m365 = AppCatalog.BuiltIn.Single(e => e.Id == "m365copilot");
        File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"Toggles\": {\"copilot\": false}}");
        Assert.False(Store().LoadSettings().IsOn(m365));

        // A 1.0.1 user who switched Copilot off later keeps M365 Copilot's own default.
        File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"SchemaVersion\": 2, \"Toggles\": {\"copilot\": false}}");
        Assert.True(Store().LoadSettings().IsOn(m365));
    }

    [Fact] // 1.0.1 review #10: null list elements load fine and then throw on every switch
    public void Null_list_elements_are_dropped()
    {
        File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"CustomApps\": [null, \"C:\\\\a.exe\"]}");
        File.WriteAllText(Path.Combine(dir, "session.json"), "{\"Closed\": [null], \"ClosedEntryIds\": [null, \"mcp\"]}");
        Assert.Equal(new[] { @"C:\a.exe" }, Store().LoadSettings().CustomApps);
        var session = Store().LoadSession()!;
        Assert.Empty(session.Closed);
        Assert.Equal(new[] { "mcp" }, session.ClosedEntryIds);
    }

    [Fact] // 1.2: new settings default sensibly and survive a save
    public void Vibe_settings_default_and_round_trip()
    {
        var s = Store().LoadSettings();
        Assert.True(s.ReturnWhenGameCloses);
        Assert.Empty(s.VibeApps);
        Assert.Empty(s.LaunchTargets);
        s.VibeApps.Add("chatgpt");
        s.LaunchTargets["chatgpt"] = new ClosedApp("chatgpt", "ChatGPT", null, "OpenAI.ChatGPT_x!App");
        Store().SaveSettings(s);
        var r = Store().LoadSettings();
        Assert.Equal(new[] { "chatgpt" }, r.VibeApps);
        Assert.Equal("OpenAI.ChatGPT_x!App", r.LaunchTargets["chatgpt"].Aumid);
    }

    [Fact] // 1.4: game-time apps, the Play button's game and hotkeys default sensibly and survive a save
    public void Play_settings_default_and_round_trip()
    {
        var s = Store().LoadSettings();
        Assert.Empty(s.GameApps);
        Assert.Null(s.PlayGame);
        Assert.True(s.Hotkeys);
        s.CustomApps.Add("C:\\discord\\discord.exe"); // a game app is a row the user has
        s.GameApps.Add("custom:c:\\discord\\discord.exe");
        s.PlayGame = "steam:1422450";
        s.Hotkeys = false;
        Store().SaveSettings(s);
        var r = Store().LoadSettings();
        Assert.Equal(new[] { "custom:c:\\discord\\discord.exe" }, r.GameApps);
        Assert.Equal("steam:1422450", r.PlayGame);
        Assert.False(r.Hotkeys);
    }

    [Fact] // a test or portable copy can keep its data apart, so it never touches the user's session
    public void Data_folder_can_be_redirected()
    {
        Assert.Equal(@"C:\Users\u\AppData\Roaming\VibeShift", JsonStore.ResolveDir(null, @"C:\Users\u\AppData\Roaming"));
        Assert.Equal(@"D:\temp\vs-test", JsonStore.ResolveDir(@"D:\temp\vs-test", @"C:\Users\u\AppData\Roaming"));
        Assert.Equal(@"C:\Users\u\AppData\Roaming\VibeShift", JsonStore.ResolveDir("  ", @"C:\Users\u\AppData\Roaming"));
    }

    [Fact] // M3: background work reads a snapshot, not the live object the UI edits
    public void Clone_is_independent()
    {
        var s = new Settings();
        s.Toggles["mcp"] = false;
        s.CustomApps.Add("a");
        var c = s.Clone();
        c.Toggles["mcp"] = true;
        c.CustomApps.Add("b");
        Assert.False(s.Toggles["mcp"]);
        Assert.Equal(new[] { "a" }, s.CustomApps);
        Assert.Equal(new[] { "a", "b" }, c.CustomApps);
    }

    [Fact] // M15: the game loading during the measurement can hide what was freed
    public void Freed_is_the_larger_of_measured_and_killed()
    {
        Assert.Equal(30, new SessionState { AvailBefore = 100, AvailAfter = 50, KilledBytes = 30 }.Freed);
        Assert.Equal(80, new SessionState { AvailBefore = 100, AvailAfter = 180, KilledBytes = 30 }.Freed);
    }

    [Fact]
    public void Save_leaves_no_temp_file()
    {
        Store().SaveSettings(new Settings());
        Assert.True(File.Exists(Path.Combine(dir, "settings.json")));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Fact]
    public void IsOn_falls_back_to_entry_default()
    {
        var s = new Settings();
        var mcp = AppCatalog.BuiltIn.Single(e => e.Id == "mcp");
        var vscode = AppCatalog.BuiltIn.Single(e => e.Id == "vscode");
        Assert.True(s.IsOn(mcp));
        Assert.False(s.IsOn(vscode));
        s.Toggles["vscode"] = true;
        Assert.True(s.IsOn(vscode));
    }

    [Fact]
    public void Log_rolls_over_at_1MB()
    {
        Log.Init(dir);
        var line = new string('x', 1000);
        for (int i = 0; i < 1100; i++) Log.Write(line);
        Assert.True(File.Exists(Path.Combine(dir, "vibeshift.log.old")));
        Assert.True(new FileInfo(Path.Combine(dir, "vibeshift.log")).Length < 1024 * 1024);
    }

    [Fact] // the time was written the region's own way: dots for colons in some, another calendar's year in others
           // (Saudi Arabia's 1448 for 2026). A log is read by other people and by BugReport: one way, everywhere.
    public void Log_writes_the_time_the_same_way_in_every_region()
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("ar-SA");
            Log.Init(dir);
            Log.Write("hello");
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
        }
        string line = File.ReadAllLines(Path.Combine(dir, "vibeshift.log")).Last(l => l.EndsWith("  hello", StringComparison.Ordinal)); // the log is shared
        Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}  hello$", line);
        Assert.StartsWith(DateTime.Now.Year.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-", line, StringComparison.Ordinal);
    }

    [Fact] // text with line breaks in it (an error's message, a product name) can't pass for further log entries
    public void Log_indents_the_later_lines_of_one_entry()
    {
        Log.Init(dir);
        Log.Write("Update failed: boom\r\n2026-11-30 20:00:00  Gaming mode (manual): forged\nand more");
        Log.Write("A message that ends in a line break\r\n");
        Log.Write("next");
        // From this test's first entry on: Log is shared, and another test class may write a line of its own.
        var lines = File.ReadAllLines(Path.Combine(dir, "vibeshift.log")).SkipWhile(l => !l.EndsWith("  Update failed: boom", StringComparison.Ordinal)).ToArray();
        Assert.Equal("    2026-11-30 20:00:00  Gaming mode (manual): forged", lines[1]);
        Assert.Equal("    and more", lines[2]);
        // ...and a line break at the very end of a message adds no line of nothing but spaces
        Assert.EndsWith("  A message that ends in a line break", lines[3]);
        Assert.EndsWith("  next", lines[4]);
    }

    [Fact] // the same for the log: a program's name is written as its letters, without the marks that reorder them
    public void Log_leaves_out_invisible_marks()
    {
        Log.Init(dir);
        Log.Write("Looked like a game: D:\\Games\\photo\u202Egpj.exe");
        Assert.Contains("Looked like a game: D:\\Games\\photogpj.exe", File.ReadAllText(Path.Combine(dir, "vibeshift.log")), StringComparison.Ordinal); // Ordinal: the default comparison ignores these very marks
    }
}
