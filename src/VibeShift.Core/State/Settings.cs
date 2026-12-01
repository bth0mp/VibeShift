using System.Text.Json;
using System.Text.Json.Serialization;
using VibeShift.Core.Catalog;

namespace VibeShift.Core.State;

public enum ThemeChoice { System, Dark, Light }

public sealed class Settings
{
    /// <summary>0 = written by 1.0.0 (or new). 2 = 1.0.1+, where Microsoft 365 Copilot got its own row.</summary>
    public int SchemaVersion { get; set; }

    /// <summary>
    /// Whatever settings.json holds that this version doesn't know: a newer version's settings. Kept and written back
    /// as they were, so going back a version for a while doesn't cost them.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? FromANewerVersion { get; set; }

    public ThemeChoice Theme { get; set; } = ThemeChoice.System;

    /// <summary>Entry id -> on/off. Missing ids use the entry's default.</summary>
    public Dictionary<string, bool> Toggles { get; set; } = [];

    /// <summary>Entry ids seen running at least once, so their rows stay listed.</summary>
    public List<string> KnownApps { get; set; } = [];

    public List<string> CustomApps { get; set; } = [];
    public List<string> MyGames { get; set; } = [];

    /// <summary>Exes the user said aren't games ("Not a game"): never detected, even inside a game library.</summary>
    public List<string> NotGames { get; set; } = [];

    /// <summary>
    /// "Was X a game?": exes that ran full screen and looked like games Auto mode didn't know, each waiting for a
    /// yes (My games) or a no (Not games) on Home. Nothing is done with them until then.
    /// </summary>
    public List<string> GameGuesses { get; set; } = [];
    public bool AutoMode { get; set; }

    /// <summary>
    /// "Pause for 1 hour": until this time nothing switches or asks when a game starts, whatever AutoMode and
    /// AskOnGameStart say. Null when not paused. Kept across a restart.
    /// </summary>
    public DateTime? AutoPausedUntilUtc { get; set; }

    /// <summary>
    /// The one-time notice that closing the window leaves VibeShift running by the clock has been shown. Without it,
    /// a first-time user takes the app for closed, and Auto mode later closes their apps "by itself".
    /// </summary>
    public bool ToldAboutTray { get; set; }

    /// <summary>The version that last ran here ("1.11.0"), so the one after it can point to what is new. Null until then.</summary>
    public string? LastRunVersion { get; set; }
    public bool StartWithWindows { get; set; }
    public bool ExtraBoost { get; set; }
    public int ForceCloseSeconds { get; set; } = 5;

    /// <summary>
    /// An app that answers the close request with a question ("Save changes?") is left open, and automatic switches
    /// ask first too. Off = as it was up to 1.10.1: whatever is still open after the wait is ended, and an automatic
    /// switch ends everything at once.
    /// </summary>
    public bool KeepAppsThatAsk { get; set; } = true;

    /// <summary>Switch back to vibe coding once the game closes, even when gaming was started by hand.</summary>
    public bool ReturnWhenGameCloses { get; set; } = true;

    /// <summary>Entry ids opened every time you switch back, whether or not they were closed for gaming.</summary>
    public List<string> VibeApps { get; set; } = [];

    /// <summary>Entry ids opened when you start gaming (Discord, OBS...). Never closed for gaming.</summary>
    public List<string> GameApps { get; set; } = [];

    /// <summary>
    /// Game apps this gaming session opened are closed again on the way back. Off by default: a voice call in
    /// Discord may outlast the game. The ones that were already open are never closed.
    /// </summary>
    public bool CloseGameAppsAfter { get; set; }

    /// <summary>
    /// When VibeShift last saw each of the Play button's games running (InstalledGame.Id). Epic's records carry no
    /// play date, so without this an Epic game was never "the most recently played".
    /// </summary>
    public Dictionary<string, DateTime> GamesPlayed { get; set; } = [];

    /// <summary>The Play button's game (InstalledGame.Id); null = the most recently played.</summary>
    public string? PlayGame { get; set; }

    /// <summary>Ctrl+Alt+G switch, Ctrl+Alt+V open all AI apps, Ctrl+Alt+P play.</summary>
    public bool Hotkeys { get; set; } = true;

    /// <summary>Power plan GUID to switch to while gaming; null leaves the power plan alone.</summary>
    public string? GamingPowerPlan { get; set; }

    /// <summary>Ask GitHub once a day whether a newer VibeShift is out. Off by default: nothing leaves the PC unasked.</summary>
    public bool CheckForUpdates { get; set; }

    /// <summary>How to start each app VibeShift has seen running (exe path or Store AUMID), so vibe apps can be opened.</summary>
    public Dictionary<string, ClosedApp> LaunchTargets { get; set; } = [];
    public List<string> BoostServices { get; set; } = ["SysMain", "WSearch"];

    /// <summary>
    /// Services Extra boost paused that a switch back couldn't restart (the admin prompt was cancelled, or timed out
    /// with nobody at the PC). Kept past the session so the next switch back, or Settings, can try again.
    /// </summary>
    public List<string> PausedServices { get; set; } = [];

    /// <summary>
    /// "Ask me": when a game starts, a notification offers to switch to gaming mode; nothing closes until it's
    /// clicked. Auto mode (switch by itself) wins when both are on.
    /// </summary>
    public bool AskOnGameStart { get; set; }

    public bool IsOn(CatalogEntry e) => Toggles.TryGetValue(e.Id, out var on) ? on : e.DefaultOn;

    /// <summary>
    /// Gets a live switch on the Vibe page and the tray's AI apps menu: an AI app, or one the user added (it may be
    /// their own AI tool), but not one opened for gaming: Discord or OBS isn't an AI app, and "Open all" mustn't start it.
    /// </summary>
    public bool IsVibeApp(CatalogEntry e) =>
        (AppCatalog.IsAiApp(e) || (AppCatalog.IsOptInAiApp(e) && IsOn(e))) && !GameApps.Contains(e.Id);

    /// <summary>Drops null list entries from a hand-edited file and upgrades older files' choices.</summary>
    internal void Normalize()
    {
        foreach (var list in new[] { KnownApps, CustomApps, MyGames, NotGames, GameGuesses, BoostServices, PausedServices, VibeApps, GameApps }) list.RemoveAll(x => x is null);
        foreach (var bad in LaunchTargets.Where(kv => kv.Value is null).Select(kv => kv.Key).ToList()) LaunchTargets.Remove(bad);
        // With no wait at all, every app still answers when it's looked at, and all of them would be "left open".
        if (ForceCloseSeconds < 1) ForceCloseSeconds = 1;
        // 1.0.0 covered the Microsoft 365 Copilot app under the Copilot toggle; keep the user's choice for it.
        if (SchemaVersion < 2 && Toggles.TryGetValue("copilot", out var on) && !Toggles.ContainsKey("m365copilot"))
            Toggles["m365copilot"] = on;
        SchemaVersion = 2;
        DropOrphans(); // 1.6.0 and earlier left a removed app's choices behind
    }

    /// <summary>Removes a custom app and every choice made for it: close toggle, vibe app, game app, how to start it.</summary>
    public void RemoveCustomApp(string id)
    {
        CustomApps.RemoveAll(p => AppCatalog.Custom(p).Id == id);
        Toggles.Remove(id);
        DropOrphans();
    }

    // A vibe or game app with no row left to untick would be launched on every switch, even when already open.
    private void DropOrphans()
    {
        var custom = CustomApps.Select(p => AppCatalog.Custom(p).Id).ToHashSet();
        bool Orphan(string id) => id.StartsWith("custom:", StringComparison.Ordinal) && !custom.Contains(id);
        VibeApps.RemoveAll(Orphan);
        GameApps.RemoveAll(Orphan);
        foreach (var id in LaunchTargets.Keys.Where(Orphan).ToList()) LaunchTargets.Remove(id);
    }

    /// <summary>
    /// A copy that switches on exactly <paramref name="ids"/> for closing, and nothing else: no MCP, no WSL, no
    /// Extra boost. Used to close apps from the Vibe page without touching the user's gaming choices.
    /// </summary>
    public Settings ForClosing(IEnumerable<string> ids)
    {
        var copy = Clone();
        copy.ExtraBoost = false;
        copy.Toggles.Clear();
        foreach (var e in AppCatalog.BuiltIn) copy.Toggles[e.Id] = false;
        foreach (var path in CustomApps) copy.Toggles[AppCatalog.Custom(path).Id] = false;
        foreach (var id in ids) copy.Toggles[id] = true;
        return copy;
    }

    /// <summary>An independent copy, so background work never reads a list the UI is editing.</summary>
    public Settings Clone() => JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(this))!;
}

public sealed record ClosedApp(string EntryId, string Name, string? ExePath, string? Aumid);

/// <summary>Exists on disk only while in gaming mode, so a crash or reboot can still switch back.</summary>
public sealed class SessionState
{
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public bool Automatic { get; set; }
    public long AvailBefore { get; set; }
    public long AvailAfter { get; set; }

    /// <summary>Apps to reopen, in the order they were closed.</summary>
    public List<ClosedApp> Closed { get; set; } = [];

    public List<string> StoppedServices { get; set; } = [];
    public bool WslShutDown { get; set; }

    /// <summary>The power plan that was active before gaming (null if VibeShift didn't change it), restored on the way back.</summary>
    public string? PowerPlanBefore { get; set; }

    /// <summary>Every entry closed, including MCP and CLI rows that never reopen; drives row tags.</summary>
    public List<string> ClosedEntryIds { get; set; } = [];

    /// <summary>
    /// Rows with an app that asked a question instead of closing, and so was left open. It stays in
    /// <see cref="Closed"/>: answered and gone, it is reopened on the way back; still running, it is skipped.
    /// </summary>
    public List<string> LeftOpen { get; set; } = [];

    /// <summary>
    /// Game apps (Settings.GameApps) this session started, by row. One that was already running isn't listed, so a
    /// switch back never closes an app the user opened themselves.
    /// </summary>
    public List<string> OpenedForGame { get; set; } = [];

    /// <summary>The games seen running this session, by name, for the welcome back ("You played Deadlock for 1 h 12 m").</summary>
    public List<string> Played { get; set; } = [];

    /// <summary>Private RAM of the processes actually killed.</summary>
    public long KilledBytes { get; set; }

    /// <summary>Graphics memory those processes held just before they were closed (0 where Windows doesn't count it).</summary>
    public long KilledGpuBytes { get; set; }

    /// <summary>
    /// What the FREED tile shows: the measured gain in free RAM, or what was killed if that's larger
    /// (a game loading during the measurement can eat the measured gain).
    /// </summary>
    [JsonIgnore]
    public long Freed => Math.Max(Math.Max(0, AvailAfter - AvailBefore), KilledBytes);

    /// <summary>Drops null list entries from a hand-edited file (they'd throw on every switch back).</summary>
    internal void Normalize()
    {
        // A hand-edited entry missing its id or name loads with a null one, and every switch back then threw.
        Closed.RemoveAll(c => c is null || c.EntryId is null || c.Name is null);
        StoppedServices.RemoveAll(x => x is null);
        ClosedEntryIds.RemoveAll(x => x is null);
        LeftOpen.RemoveAll(x => x is null);
        Played.RemoveAll(x => x is null);
        OpenedForGame.RemoveAll(x => x is null);
    }
}
