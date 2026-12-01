using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Input;
using VibeShift.Core;
using VibeShift.Core.Catalog;
using VibeShift.Core.Games;
using VibeShift.Core.Processes;
using VibeShift.Core.State;
using VibeShift.Core.Switching;
using VibeShift.Core.Updates;

namespace VibeShift;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly JsonStore store;
    private readonly Switcher switcher;
    private readonly Dictionary<string, AppRow> rows = [];
    private readonly Dictionary<string, VibeAppRow> vibeRows = [];
    private bool vibeBusy;
    private readonly HashSet<string> failedReopen = [];
    private readonly bool demo;
    private SessionState? session;
    private Mode mode;
    private bool isBusy;
    private string freeRamText = "", appsText = "", thirdValue = "", thirdDetail = "", freeRamDetail = "", appsDetail = "", busyText = "", appsMessage = "", announcement = "";

    public MainViewModel(JsonStore store, Settings settings, bool demo = false)
    {
        this.store = store;
        this.demo = demo;
        Settings = settings;
        switcher = new Switcher(store);
        session = demo ? null : store.LoadSession();
        mode = session is null ? Mode.Coding : Mode.Gaming;
        PrimaryCommand = new RelayCommand(() => ToggleModeAsync(automatic: false));
        OpenAllCommand = new RelayCommand(OpenAllAsync);
        CloseAllCommand = new RelayCommand(CloseAllAsync);
        PlayCommand = new RelayCommand(PlayAsync);
        CheckUpdatesCommand = new RelayCommand(() => CheckUpdatesAsync(quiet: false));
        UpdateCommand = new RelayCommand(UpdateAsync);
        RestartServicesCommand = new RelayCommand(RestartServicesAsync);
        MyGames = new ObservableCollection<string>(settings.MyGames);
        NotGames = new ObservableCollection<string>(settings.NotGames);
        NotAGameCommand = new RelayCommand(() =>
        {
            MarkNotAGame();
            return Task.CompletedTask;
        });
        PauseAutoCommand = new RelayCommand(() => { PauseAuto(TimeSpan.FromHours(1)); return Task.CompletedTask; });
        ResumeAutoCommand = new RelayCommand(() => { ResumeAuto(); return Task.CompletedTask; });
        GuessIsGameCommand = new RelayCommand(() => AnswerGuess(isGame: true));
        GuessIsNotGameCommand = new RelayCommand(() => AnswerGuess(isGame: false));
        if (!demo) stats = store.LoadStats();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after every completed switch with the new mode and whether Auto mode did it.</summary>
    public event Action<Mode, bool>? Switched;

    public Settings Settings { get; }
    public ICommand PrimaryCommand { get; }

    /// <summary>Game PIDs seen by Auto mode; kept out of reach of the switch.</summary>
    public IReadOnlyCollection<int> CurrentGamePids { get; set; } = [];

    /// <summary>Finds running games right now, so every switch (not just Auto mode's) protects the game.</summary>
    public Func<IReadOnlyCollection<int>>? FindGames { get; set; }

    public ObservableCollection<AppRow> HomeRows { get; } = [];
    public ObservableCollection<AppRow> AllRows { get; } = [];
    public ObservableCollection<string> MyGames { get; }

    // ----- Now playing / Not a game -----

    public ObservableCollection<string> NotGames { get; }
    public bool HasNotGames => NotGames.Count > 0;

    private IReadOnlyList<string> playingPaths = [];
    private IReadOnlyList<string> playingNames = [];

    /// <summary>"Playing Deadlock" on Home while gaming: proof VibeShift sees the game it will switch back after.</summary>
    public string PlayingText { get; private set; } = "";
    public bool IsPlaying => playingPaths.Count > 0;
    public ICommand NotAGameCommand { get; }

    /// <summary>Raised after "Not a game", so the App can stop counting it as the game that kept gaming mode on.</summary>
    public event Action? NotAGameMarked;

    public void SetPlaying(IReadOnlyList<(string Name, string Path)> games)
    {
        var paths = games.Select(g => g.Path).ToList();
        if (paths.SequenceEqual(playingPaths, StringComparer.OrdinalIgnoreCase)) return;
        playingPaths = paths;
        playingNames = games.Select(g => g.Name).Distinct().ToList();
        PlayingText = games.Count == 0 ? "" : "Playing " + string.Join(" and ", playingNames);
        // For the welcome back. In memory only: nothing saves the session again once the switch is done, so a restart
        // mid-session costs the names (the time is still said).
        if (session is { } gaming)
            foreach (var name in playingNames.Where(n => !gaming.Played.Contains(n)).Take(Math.Max(0, 3 - gaming.Played.Count)).ToList())
                gaming.Played.Add(name);
        Raise(nameof(PlayingText));
        Raise(nameof(IsPlaying));
    }

    private void MarkNotAGame()
    {
        foreach (var path in playingPaths.Where(p => !Settings.NotGames.Contains(p, StringComparer.OrdinalIgnoreCase)))
        {
            Settings.NotGames.Add(path);
            NotGames.Add(path);
            Log.Write("Not a game: " + path);
        }
        Raise(nameof(HasNotGames));
        session?.Played.RemoveAll(playingNames.Contains); // not a game: not something "played" either, in the welcome back
        SetPlaying([]);
        SaveSettings(); // rebuilds the game watcher without it
        NotAGameMarked?.Invoke();
    }

    public void RemoveNotGame(string path)
    {
        Settings.NotGames.Remove(path);
        NotGames.Remove(path);
        Raise(nameof(HasNotGames));
        SaveSettings();
    }

    // ----- Pause for 1 hour -----

    /// <summary>
    /// "When a game starts" is paused: until the time is up nothing switches or asks, and a game that starts meanwhile
    /// is left alone afterwards too. For an evening when the apps should stay open whatever is started.
    /// </summary>
    public bool IsAutoPaused => AutoPause.Active(Settings.AutoPausedUntilUtc, DateTime.UtcNow) && GameStartChoice != GameStart.Off;
    public bool CanPauseAuto => GameStartChoice != GameStart.Off && !IsAutoPaused;
    public bool HasAutoPausedLine => IsCoding && IsAutoPaused;
    private string PausedUntil => Settings.AutoPausedUntilUtc is { } until ? until.ToLocalTime().ToString("t") : "";
    public string AutoPausedText => IsAutoPaused ? $"Paused until {PausedUntil}: nothing switches when a game starts." : "";
    /// <summary>The tray's item: what a click on it would do now, or null when there is nothing to pause.</summary>
    public string? PauseMenuText => IsAutoPaused ? $"Resume now (paused until {PausedUntil})" : CanPauseAuto ? "Pause for 1 hour" : null;
    public ICommand PauseAutoCommand { get; }
    public ICommand ResumeAutoCommand { get; }

    private void RaiseAutoPause()
    {
        foreach (var n in new[] { nameof(IsAutoPaused), nameof(CanPauseAuto), nameof(HasAutoPausedLine), nameof(AutoPausedText) }) Raise(n);
    }

    public void PauseAuto(TimeSpan time)
    {
        if (GameStartChoice == GameStart.Off) return;
        Settings.AutoPausedUntilUtc = DateTime.UtcNow + (time < AutoPause.Length ? time : AutoPause.Length);
        Log.Write("When a game starts: paused until " + Settings.AutoPausedUntilUtc.Value.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));
        SaveSettings();
        RaiseAutoPause();
    }

    public void ResumeAuto()
    {
        if (Settings.AutoPausedUntilUtc is null) return;
        Settings.AutoPausedUntilUtc = null;
        Log.Write("When a game starts: no longer paused");
        SaveSettings();
        RaiseAutoPause();
    }

    /// <summary>Every poll: once the pause has run out, forget it and say so (once). True on the poll that finds it over.</summary>
    public bool RefreshAutoPause()
    {
        if (demo || Settings.AutoPausedUntilUtc is null || AutoPause.Active(Settings.AutoPausedUntilUtc, DateTime.UtcNow)) return false;
        Settings.AutoPausedUntilUtc = null;
        Log.Write("When a game starts: the pause is over");
        RaiseAutoPause();
        try
        {
            store.SaveSettings(Settings); // not SaveSettings(): nothing the game watcher or hotkeys care about changed
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Write("Couldn't save the end of the pause: " + e.Message); // on the poll that runs Auto mode: it goes out with the next save
        }
        return true;
    }

    // ----- Games Auto mode is leaving alone -----

    private IReadOnlyList<string> gamesLeftAlone = [];

    /// <summary>
    /// Home, in vibe coding mode with Auto mode on: "Deadlock is running. Auto mode is leaving it alone until it
    /// closes." Without it, a game running next to every app still open looks like Auto mode has failed.
    /// </summary>
    public string GamesLeftAloneText => gamesLeftAlone.Count switch
    {
        0 => "",
        1 => $"{gamesLeftAlone[0]} is running. Auto mode is leaving it alone until it closes.",
        _ => $"{string.Join(" and ", gamesLeftAlone)} are running. Auto mode is leaving them alone until they close.",
    };

    public bool HasGamesLeftAlone => IsCoding && gamesLeftAlone.Count > 0;

    /// <summary>Returns true when this is news worth a line in the log: games are being left alone, and not the same ones as before.</summary>
    public bool SetGamesLeftAlone(IReadOnlyList<string> names)
    {
        if (names.SequenceEqual(gamesLeftAlone)) return false;
        gamesLeftAlone = names;
        Raise(nameof(GamesLeftAloneText));
        Raise(nameof(HasGamesLeftAlone));
        return names.Count > 0;
    }

    // ----- Was X a game? -----

    /// <summary>
    /// Home, while vibe coding: one question about a full-screen program Auto mode didn't know (the first of those
    /// waiting). Yes puts it on My games, No on Not games; either way it is never asked about again.
    /// </summary>
    public bool HasGameGuess => IsCoding && Settings.GameGuesses.Count > 0;
    public string GameGuessPath => Settings.GameGuesses.FirstOrDefault() ?? "";
    public string GameGuessName => GameGuessPath.Length > 0 ? Format.FileLabel(GameGuessPath) : "";
    public string GameGuessText => GameGuessPath.Length > 0 ? $"Was {GameGuessName} a game?" : "";
    public string GameGuessTip => GameGuessPath.Length > 0 ? $"{Format.Plain(GameGuessPath)} ran full screen, and VibeShift didn't know it. Say yes and Auto mode switches when it starts." : "";
    public ICommand GuessIsGameCommand { get; }
    public ICommand GuessIsNotGameCommand { get; }

    private void RaiseGameGuess()
    {
        foreach (var n in new[] { nameof(HasGameGuess), nameof(GameGuessPath), nameof(GameGuessName), nameof(GameGuessText), nameof(GameGuessTip) }) Raise(n);
    }

    public const int MaxGameGuesses = 5;

    /// <summary>Notes a program that looked like a game, to be asked about on Home. A few at most wait at once.</summary>
    public void OfferGame(string path)
    {
        // My games and Not games are looked at again here: one may have been added since the poll took its copies.
        if (demo || Settings.GameGuesses.Count >= MaxGameGuesses
            || Settings.GameGuesses.Concat(Settings.MyGames).Concat(Settings.NotGames).Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        Settings.GameGuesses.Add(path);
        Log.Write("Looked like a game (full screen, in front for a minute): " + path);
        RaiseGameGuess();
        try
        {
            store.SaveSettings(Settings); // not SaveSettings(): nothing the game watcher or hotkeys care about changed
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Called from the poll that also runs Auto mode, like NotePlaying: it goes out with the next save.
            Log.Write("Couldn't save the question about it: " + e.Message);
        }
    }

    private Task AnswerGuess(bool isGame)
    {
        if (Settings.GameGuesses.FirstOrDefault() is not { } path) return Task.CompletedTask;
        Settings.GameGuesses.RemoveAt(0);
        Log.Write($"Was it a game? {(isGame ? "Yes" : "No")}: {path}");
        var (saved, shown) = isGame ? (Settings.MyGames, MyGames) : (Settings.NotGames, NotGames);
        if (!saved.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            saved.Add(path);
            shown.Add(path);
        }
        Raise(nameof(HasNotGames));
        RaiseGameGuess();
        SaveSettings(); // rebuilds the game watcher with the answer
        return Task.CompletedTask;
    }

    // ----- Play button -----

    /// <summary>Installed games (Steam, Epic, My games), most recently played first.</summary>
    public IReadOnlyList<InstalledGame> Games { get; private set; } = [];

    public ICommand PlayCommand { get; }

    /// <summary>The Play button's game: the one picked in Settings, else the most recently played.</summary>
    public InstalledGame? PlayTarget => Games.FirstOrDefault(g => g.Id == Settings.PlayGame) ?? Games.FirstOrDefault();

    public bool CanPlay => PlayTarget is not null && IsCoding;
    public string PlayText => PlayTarget is { } g ? "▶  Play " + g.Name : "";

    /// <summary>Settings page selection; null clears it back to "most recently played".</summary>
    public string? PlayGameId
    {
        get => PlayTarget?.Id;
        set
        {
            if (value is null || value == PlayTarget?.Id) return;
            Settings.PlayGame = value;
            SaveSettings();
            RaisePlay();
        }
    }

    private int gamesLoad;

    public async Task LoadGamesAsync()
    {
        if (demo) return;
        // Every settings save reloads the list: only the latest load may land, or a slow first one overwrites it.
        int load = ++gamesLoad;
        var mine = Settings.MyGames.ToList();
        var seen = new Dictionary<string, DateTime>(Settings.GamesPlayed);
        try
        {
            var games = await Task.Run(() => GameLibraries.InstalledGames(mine, seen));
            if (load != gamesLoad) return;
            Games = games;
            GamesLoaded = true;
            Raise(nameof(Games));
            RaisePlay();
        }
        catch (Exception e)
        {
            GamesLoaded = true; // nothing more is coming: don't keep --play waiting for it
            Log.Write("Couldn't list installed games: " + e.Message);
        }
    }

    /// <summary>The list of installed games has been read at least once (it is empty until then).</summary>
    public bool GamesLoaded { get; private set; }

    /// <summary>
    /// Remembers that these programs are running games, for the Play button's "most recently played". Called on every
    /// poll that finds a game; a game is written down again at most every five minutes.
    /// </summary>
    public void NotePlaying(IReadOnlyList<string> exePaths)
    {
        if (demo || exePaths.Count == 0 || Games.Count == 0) return;
        var now = DateTime.UtcNow;
        bool changed = false;
        foreach (var id in exePaths.Select(path => GameLibraries.Played(Games, path)).OfType<string>().Distinct())
        {
            if (Settings.GamesPlayed.TryGetValue(id, out var last) && now - last < TimeSpan.FromMinutes(5)) continue;
            Settings.GamesPlayed[id] = now;
            changed = true;
        }
        if (!changed) return;
        try
        {
            store.SaveSettings(Settings); // not SaveSettings(): nothing the game watcher or hotkeys care about changed
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Called from the poll that also runs Auto mode: a file that can't be written just now must not cost that
            // poll its switching (2026-11-30 review). The date stays in memory and goes out with the next save.
            Log.Write("Couldn't note the game played: " + e.Message);
        }
    }

    /// <summary>One click from coding to in-game: switch to gaming mode (freeing the RAM first), then launch the game.</summary>
    /// <summary>The tray's "Play another game": the next few after the Play button's own, most recently played first.</summary>
    public IReadOnlyList<InstalledGame> OtherGames => CanPlay ? Games.Where(g => g.Id != PlayTarget!.Id).Take(8).ToList() : [];

    public Task PlayAsync() => PlayTarget is { } game ? PlayGameAsync(game) : Task.CompletedTask;

    /// <summary>Plays a game by its id; nothing happens if it is no longer on the list.</summary>
    public Task PlayGameAsync(string id) => Games.FirstOrDefault(g => g.Id == id) is { } game ? PlayGameAsync(game) : Task.CompletedTask;

    private async Task PlayGameAsync(InstalledGame game)
    {
        // One at a time: a second press (or a second --play) while the first is still switching started the game twice.
        if (demo || playing) return;
        playing = true;
        try
        {
            // A Vibe page action or a switch may still be finishing: wait for it (up to 20 s) rather than launch the
            // game without freeing the RAM first.
            for (int i = 0; i < 100 && (IsBusy || vibeBusy); i++) await Task.Delay(200);
            if (Mode == Mode.Coding) await ToggleModeAsync(automatic: false);
            if (Mode == Mode.Coding) Log.Write("Play: couldn't switch to gaming mode first; launching anyway");
            try
            {
                System.Diagnostics.Process.Start(game.ToStartInfo())?.Dispose();
                Log.Write($"Play: launched {game.Name}");
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Log.Write($"Play: couldn't launch {game.Name}: {e.Message}");
            }
        }
        finally
        {
            playing = false;
        }
    }

    private bool playing;

    private void RaisePlay()
    {
        Raise(nameof(PlayTarget));
        Raise(nameof(PlayText));
        Raise(nameof(CanPlay));
        Raise(nameof(PlayGameId));
    }

    // ----- Hotkeys -----

    public bool Hotkeys
    {
        get => Settings.Hotkeys;
        set { Settings.Hotkeys = value; SaveSettings(); Raise(); }
    }

    private string hotkeyStatus = "";

    /// <summary>Set by the App after registering: empty when all three shortcuts work.</summary>
    public string HotkeyStatus
    {
        get => hotkeyStatus;
        set { if (Set(ref hotkeyStatus, value)) Raise(nameof(HasHotkeyStatus)); }
    }

    public bool HasHotkeyStatus => HotkeyStatus.Length > 0;

    // ----- Stats -----

    private List<GamingRecord> stats = [];
    private string statsText = "";

    /// <summary>Home: "Last 7 days: ..." while vibe coding, "In gaming mode for ..." while gaming.</summary>
    public string StatsText
    {
        get => statsText;
        private set { if (Set(ref statsText, value)) Raise(nameof(HasStats)); }
    }

    public bool HasStats => StatsText.Length > 0;

    private void UpdateStats() =>
        StatsText = IsGaming
            ? session is { } s ? "In gaming mode for " + Format.Duration(DateTime.UtcNow - s.StartedUtc) : ""
            : Stats.Week(stats, DateTime.UtcNow);

    // ----- Gaming power plan -----

    public sealed record PowerPlanOption(string Id, string Name);

    /// <summary>"Don't change" plus this PC's own power plans (OEM ones included).</summary>
    public IReadOnlyList<PowerPlanOption> PowerPlanOptions { get; private set; } = [new("", "Don't change")];

    /// <summary>The plan to use while gaming; "" leaves the power plan alone.</summary>
    public string GamingPowerPlan
    {
        get => Settings.GamingPowerPlan ?? "";
        set
        {
            // null is the list letting go of its selection while its items reload, not a choice.
            if (value is null || value == GamingPowerPlan) return;
            Settings.GamingPowerPlan = value.Length == 0 ? null : value;
            SaveSettings();
            Raise();
        }
    }

    public async Task LoadPowerPlansAsync()
    {
        if (demo) return;
        try
        {
            var plans = await Task.Run(PowerPlans.List);
            PowerPlanOptions = [new("", "Don't change"), .. plans.Select(p => new PowerPlanOption(p.Guid, p.Name))];
            Raise(nameof(PowerPlanOptions));
            Raise(nameof(GamingPowerPlan));
        }
        catch (Exception e)
        {
            Log.Write("Couldn't list power plans: " + e.Message);
        }
    }

    // ----- Updates -----

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(30) };
    private string updateStatus = "";
    private bool updating;

    /// <summary>Raised once an update is swapped in: the App restarts into the exe at this path.</summary>
    public event Func<string, bool>? RestartRequested;

    public ICommand CheckUpdatesCommand { get; }
    public ICommand UpdateCommand { get; }

    public Release? AvailableUpdate { get; private set; }
    public bool HasUpdate => AvailableUpdate is not null;
    public bool CanCheckUpdates => !updating;

    /// <summary>The Home page's update link: "Update to 1.5.0", or how the update is going.</summary>
    public string UpdateText => updating && HasUpdate ? UpdateStatus : AvailableUpdate is { } r ? $"Update to {r.Version.ToString(3)}" : "";

    public string UpdateStatus
    {
        get => updateStatus;
        private set { if (Set(ref updateStatus, value)) { Raise(nameof(HasUpdateStatus)); Raise(nameof(UpdateText)); } }
    }

    public bool HasUpdateStatus => UpdateStatus.Length > 0;

    // ----- Bug report -----

    /// <summary>The About link's own text: what it does, then how it went.</summary>
    public string CopyReportText { get; private set; } = "Copy details for a bug report";

    /// <summary>What the bug report form asks for (build, Windows, mode, settings, the log since the last start), to paste.</summary>
    public string BugReportText()
    {
        string[] log = [];
        try
        {
            // Shared: the log may be written at this very moment.
            using var file = new FileStream(Path.Combine(store.Dir, "vibeshift.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            log = reader.ReadToEnd().Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // no log yet, or it can't be read just now: the rest is still worth having
        }
        return BugReport.Text(Build, $"Windows {Environment.OSVersion.Version}, {(Environment.Is64BitOperatingSystem ? "64" : "32")}-bit",
            Mode, Settings, log, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName);
    }

    public void ReportCopied(bool ok)
    {
        CopyReportText = ok ? "Copied. Paste it into your report" : "The clipboard is busy. Try again";
        Raise(nameof(CopyReportText));
    }

    // ----- What's new -----

    private static readonly Version Current = typeof(MainViewModel).Assembly.GetName().Version!;

    /// <summary>After an update: this version's release notes, for Home's link. Gone once clicked, or at the next start.</summary>
    public string? WhatsNewUrl { get; private set; }
    public bool HasWhatsNew => WhatsNewUrl is not null && !HasUpdate; // an update still newer than this one comes first
    public string WhatsNewText => $"What's new in {Current.ToString(3)}";

    /// <summary>Once, at startup: offers the release notes after an update, and writes down which version ran.</summary>
    public void NoteVersion(bool justUpdated)
    {
        string now = Current.ToString(3);
        // Settings that couldn't be read are defaults: nothing to compare with, and not to be saved over the real ones.
        if (demo || store.SettingsUnread || Settings.LastRunVersion == now) return;
        // An older copy put back over a newer one: nothing is new to it, and the newer one's version stays written
        // down for when it comes back. (The newer one's own settings survive this copy's saves: see Settings.FromANewerVersion.)
        if (System.Version.TryParse(Settings.LastRunVersion, out var last) && last > System.Version.Parse(now)) return;
        WhatsNewUrl = Updater.WhatsNewUrl(Settings.LastRunVersion, Current, justUpdated);
        if (WhatsNewUrl is not null) Log.Write($"Updated from {Settings.LastRunVersion ?? "an earlier version"} to {now}: Home offers what's new");
        Settings.LastRunVersion = now;
        try
        {
            store.SaveSettings(Settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Write("Couldn't write the version down: " + e.Message); // it goes out with the next save
        }
    }

    public void DismissWhatsNew()
    {
        WhatsNewUrl = null;
        Raise(nameof(HasWhatsNew));
    }

    /// <summary>Off by default: nothing leaves the PC unless the user asks.</summary>
    public bool CheckForUpdates
    {
        get => Settings.CheckForUpdates;
        set
        {
            Settings.CheckForUpdates = value;
            SaveSettings();
            Raise();
            if (value) _ = CheckUpdatesAsync(quiet: false);
        }
    }

    /// <summary>Asks GitHub for the latest release. The quiet daily check only speaks up when there's an update.</summary>
    public async Task CheckUpdatesAsync(bool quiet)
    {
        if (demo || updating || (quiet && !Settings.CheckForUpdates)) return;
        SetUpdating(true);
        if (!quiet) UpdateStatus = "Checking...";
        try
        {
            using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(20));
            var latest = await Updater.CheckAsync(Http, timeout.Token);
            AvailableUpdate = latest is not null && Updater.IsNewer(latest, typeof(MainViewModel).Assembly.GetName().Version!) ? latest : null;
            Raise(nameof(AvailableUpdate));
            Raise(nameof(HasUpdate));
            Raise(nameof(HasWhatsNew));
            if (AvailableUpdate is { } r) UpdateStatus = $"VibeShift {r.Version.ToString(3)} is out.";
            else if (!quiet) UpdateStatus = "You have the latest version.";
        }
        catch (Exception e)
        {
            Log.Write("Update check failed: " + e.Message);
            if (!quiet) UpdateStatus = "Couldn't reach GitHub. Try again later.";
        }
        finally
        {
            SetUpdating(false);
        }
    }

    /// <summary>Downloads the update, checks its SHA-256, swaps it in and has the App restart into it.</summary>
    public async Task UpdateAsync()
    {
        if (AvailableUpdate is not { } r || updating || IsBusy || demo || Environment.ProcessPath is not { } exe) return;
        SetUpdating(true);
        UpdateStatus = $"Downloading {r.Version.ToString(3)}...";
        try
        {
            await Updater.InstallAsync(Http, r, exe);
            // A switch or Vibe page action may have started during the download: restarting now would cut it in half
            // (services stopped but not recorded). The new exe is already in place, so just restart once it's done.
            UpdateStatus = "Restarting after the switch...";
            while (IsBusy || vibeBusy) await Task.Delay(200);
            Log.Write($"Updated to {r.Version.ToString(3)}, restarting");
            UpdateStatus = "Restarting...";
            // False: the new exe wouldn't start (antivirus, SmartScreen). This copy stays, so the tray icon and any
            // gaming session aren't lost; the new version is on disk and runs next time.
            if (RestartRequested?.Invoke(exe) != true) UpdateStatus = $"Updated to {r.Version.ToString(3)}. Quit and reopen VibeShift to finish.";
        }
        catch (Exception e)
        {
            Log.Write("Update failed: " + e.Message);
            UpdateStatus = e is InvalidDataException ? e.Message : "Couldn't update this copy. Download the new version from GitHub instead.";
        }
        finally
        {
            SetUpdating(false);
        }
    }

    private void SetUpdating(bool on)
    {
        updating = on;
        Raise(nameof(CanCheckUpdates));
        Raise(nameof(UpdateText));
    }

    // ----- Vibe page: live on/off for AI apps -----

    public ObservableCollection<VibeAppRow> VibeRows { get; } = [];
    public bool HasVibeRows => VibeRows.Count > 0;
    public ICommand OpenAllCommand { get; }
    public ICommand CloseAllCommand { get; }

    /// <summary>Open all / Close all are available (not mid-action, not mid-switch).</summary>
    public bool CanVibeAct => !vibeBusy && !IsBusy;

    public async Task OpenAllAsync()
    {
        await RefreshAsync();
        await RunVibeAsync(VibeRows.Where(r => !r.IsOpen && !r.IsBusy).ToList(), open: true);
    }

    public async Task CloseAllAsync()
    {
        await RefreshAsync();
        await RunVibeAsync(VibeRows.Where(r => r.IsOpen && !r.IsBusy).ToList(), open: false);
    }

    /// <summary>For the tray's AI apps menu: the apps and whether each is running, checked right now.</summary>
    public IReadOnlyList<(string Id, string Name, bool Running)> VibeAppsNow()
    {
        var entries = Switcher.Entries(Settings);
        var detected = SwitchPlanner.Detect(ProcessSnapshot.Take(), entries, ProcessQuery.GetImagePath, ProcessQuery.GetCommandLine,
            p => p.SessionId != MySessionId);
        var running = detected.Where(d => d.Roots.Count > 0).Select(d => d.Entry.Id).ToHashSet();
        var launchable = Switcher.LaunchTargets(Settings);
        return entries.Where(e => Settings.IsVibeApp(e) && (running.Contains(e.Id) || launchable.ContainsKey(e.Id)))
            .Select(e => (e.Id, e.Name, running.Contains(e.Id)))
            .ToList();
    }

    public async Task SetVibeAppAsync(string id, bool open)
    {
        await RefreshAsync();
        if (VibeRows.FirstOrDefault(r => r.Id == id) is { IsBusy: false } row) await RunVibeAsync([row], open);
    }

    private async void OnVibeSwitch(VibeAppRow row, bool open)
    {
        if (vibeBusy || IsBusy)
        {
            row.SetIsOpenSilently(!open); // one thing at a time
            return;
        }
        await RunVibeAsync([row], open);
    }

    private async Task RunVibeAsync(IReadOnlyList<VibeAppRow> targets, bool open)
    {
        if (targets.Count == 0 || vibeBusy || IsBusy || demo) return;
        SetVibeBusy(true);
        foreach (var r in targets)
        {
            r.IsBusy = true;
            r.Status = open ? "opening..." : "closing...";
            r.SetIsOpenSilently(open);
        }
        // For a screen reader: the rows' own text changes without a word. Emptied first, so the same words twice in a
        // row are still a change.
        Announcement = "";
        Announcement = (open ? "Opening " : "Closing ") + string.Join(", ", targets.Select(r => r.Name)) + "...";
        IReadOnlyCollection<string> failedToOpen = [];
        try
        {
            var ids = targets.Select(r => r.Id).ToList();
            if (open)
            {
                var result = await switcher.OpenAppsAsync(Settings.Clone(), ids);
                failedToOpen = result.Failed;
                foreach (var r in targets.Where(r => result.Failed.Contains(r.Name)))
                {
                    r.Status = "couldn't open";
                    r.SetIsOpenSilently(false);
                }
            }
            else
            {
                // Scan now: with Auto mode off, nothing has looked for games while coding.
                var games = FindGames is { } find ? await Task.Run(find) : CurrentGamePids;
                await switcher.CloseAppsAsync(Settings.Clone(), ids, games);
            }
        }
        catch (Exception e)
        {
            Log.Write("Vibe page action failed: " + e.Message);
            if (open) failedToOpen = targets.Select(r => r.Name).ToList(); // nothing is known to have opened: don't announce that it did
        }
        finally
        {
            foreach (var r in targets) r.IsBusy = false;
            SetVibeBusy(false);
        }
        await RefreshAsync();
        // By how it went, not by what was asked. Closing: by what is still running (an app that asked a question is).
        // Opening: by what failed to start, as the rows say it; an app that has only just been started may not be
        // seen running yet, and "couldn't open" would be the wrong last word.
        bool Done(VibeAppRow r) => open ? !failedToOpen.Contains(r.Name) : !r.IsOpen;
        Announcement = Format.AppsOutcome(open, targets.Where(Done).Select(r => r.Name).ToList(), targets.Where(r => !Done(r)).Select(r => r.Name).ToList());
    }

    private void SetVibeBusy(bool busy)
    {
        vibeBusy = busy;
        Raise(nameof(CanVibeAct));
    }

    private void ApplyVibe(IReadOnlyList<CatalogEntry> entries, IReadOnlyList<Detected> detected)
    {
        var running = detected.Where(d => d.Roots.Count > 0).ToDictionary(d => d.Entry.Id);
        var launchable = Switcher.LaunchTargets(Settings);
        var wanted = new List<VibeAppRow>();
        foreach (var e in entries.Where(Settings.IsVibeApp))
        {
            bool isRunning = running.TryGetValue(e.Id, out var d);
            if (!isRunning && !launchable.ContainsKey(e.Id)) continue; // can't be opened until seen running once
            if (!vibeRows.TryGetValue(e.Id, out var row)) vibeRows[e.Id] = row = new VibeAppRow(e, OnVibeSwitch);
            row.Icon = IconOf(e);
            if (!row.IsBusy)
            {
                row.SetIsOpenSilently(isRunning);
                row.Status = isRunning ? "running · " + Format.Bytes(d!.Bytes) + GpuText(gpuByRow.GetValueOrDefault(e.Id), " · {0} GPU")
                    : row.Status == "couldn't open" ? row.Status : "closed";
            }
            wanted.Add(row);
        }
        Sync(VibeRows, wanted);
        Raise(nameof(HasVibeRows));
    }

    /// <summary>Apps page: other apps using the most RAM right now, one click from the close list.</summary>
    public ObservableCollection<SuggestionRow> Suggestions { get; } = [];

    public bool HasSuggestions => Suggestions.Count > 0;

    /// <summary>Game library folders (from the App's game watcher), so games are never suggested.</summary>
    public IReadOnlyList<string> GameRoots { get; set; } = [];

    /// <summary>Raised after any settings save (the game watcher rebuilds on it).</summary>
    public event Action? SettingsChanged;

    // ----- Settings page -----

    public IReadOnlyList<ThemeOption> ThemeOptions { get; } =
        [new(ThemeChoice.System, "Follow Windows"), new(ThemeChoice.Dark, "Dark"), new(ThemeChoice.Light, "Light")];

    public IReadOnlyList<int> ForceCloseOptions { get; } = [3, 5, 10, 15, 30];

    public ThemeChoice Theme
    {
        get => Settings.Theme;
        set
        {
            if (Settings.Theme == value) return;
            Settings.Theme = value;
            ThemeManager.Apply(value);
            SaveSettings();
            Raise();
        }
    }

    /// <summary>What happens when a game starts: nothing, a notification to click, or the switch itself (Auto mode).</summary>
    public enum GameStart { Off, Ask, Auto }

    public sealed record GameStartOption(GameStart Value, string Label);

    public IReadOnlyList<GameStartOption> GameStartOptions { get; } =
        [new(GameStart.Off, "Off"), new(GameStart.Ask, "Ask me"), new(GameStart.Auto, "Automatic")];

    public GameStart GameStartChoice
    {
        get => Settings.AutoMode ? GameStart.Auto : Settings.AskOnGameStart ? GameStart.Ask : GameStart.Off;
        set
        {
            if (value == GameStartChoice)
            {
                ResumeAuto(); // the choice already made, chosen again (the tray's ticked item): that is "turn it back on"
                return;
            }
            Settings.AutoMode = value == GameStart.Auto;
            Settings.AskOnGameStart = value == GameStart.Ask;
            Settings.AutoPausedUntilUtc = null; // choosing again is the end of a pause
            SaveSettings();
            Raise();
            Raise(nameof(GameStartHint));
            RaiseAutoPause();
        }
    }

    public string GameStartHint => GameStartChoice switch
    {
        GameStart.Auto => "Auto mode: switch to gaming 10 seconds after a game starts (click the notification to keep your apps open), and back 10 seconds after it closes.",
        GameStart.Ask => "When a game starts, a notification asks. Click it and VibeShift switches to gaming mode; ignore it and nothing closes.",
        _ => "VibeShift only switches when you click Start gaming or Play, or use a shortcut.",
    };

    public bool StartWithWindows
    {
        get => Settings.StartWithWindows;
        set
        {
            Settings.StartWithWindows = value;
            if (!demo) StartupRegistration.Set(value);
            SaveSettings();
            Raise();
        }
    }

    public bool ExtraBoost
    {
        get => Settings.ExtraBoost;
        set { Settings.ExtraBoost = value; SaveSettings(); Raise(); }
    }

    // ----- Extra boost services a switch back couldn't restart -----

    public ICommand RestartServicesCommand { get; }

    /// <summary>Extra boost paused these and the switch back couldn't restart them (the admin prompt was cancelled or timed out).</summary>
    public bool HasPausedServices => Settings.PausedServices.Count > 0;

    public string PausedServicesText =>
        $"{string.Join(" and ", Settings.PausedServices)} {(Settings.PausedServices.Count == 1 ? "is" : "are")} still paused: Windows asked for admin permission and didn't get it.";

    private void SetPausedServices(IReadOnlyList<string> paused)
    {
        if (paused.SequenceEqual(Settings.PausedServices, StringComparer.OrdinalIgnoreCase)) return;
        Settings.PausedServices = paused.ToList();
        if (!demo) store.SaveSettings(Settings); // not SaveSettings(): nothing the game watcher or hotkeys care about changed
        Raise(nameof(HasPausedServices));
        Raise(nameof(PausedServicesText));
    }

    /// <summary>Settings: one admin prompt to restart the services still paused.</summary>
    public async Task RestartServicesAsync()
    {
        if (!HasPausedServices || vibeBusy || IsBusy || demo) return;
        SetVibeBusy(true);
        try
        {
            SetPausedServices(await switcher.RestartServicesAsync(Settings.PausedServices.ToList()));
        }
        catch (Exception e)
        {
            Log.Write("Restarting services failed: " + e.Message);
        }
        finally
        {
            SetVibeBusy(false);
        }
    }

    public bool ReturnWhenGameCloses
    {
        get => Settings.ReturnWhenGameCloses;
        set { Settings.ReturnWhenGameCloses = value; SaveSettings(); Raise(); }
    }

    /// <summary>A gaming session is in progress (session.json exists).</summary>
    public bool HasSession => session is not null;

    /// <summary>What Back to vibe coding would reopen, by name.</summary>
    public IReadOnlyList<string> ReopenNames =>
        session?.Closed.Where(c => !(rows.TryGetValue(c.EntryId, out var row) && row.IsRunning)).Select(c => c.Name).Distinct().ToList() ?? [];

    public DateTime? SessionStartedUtc => session?.StartedUtc;

    /// <summary>This session paused Windows services (Extra boost): switching back will ask for admin permission.</summary>
    public bool SessionPausedServices => session?.StoppedServices.Count > 0;

    /// <summary>For the tray tooltip while gaming: "Playing Deadlock · freed 2.4 GB + 1.4 GB GPU".</summary>
    public string TrayDetail => session is null ? ""
        : string.Join(" \u00b7 ", new[]
        {
            PlayingText,
            session.Freed > 0 ? "freed " + Format.Bytes(session.Freed) + GpuText(session.KilledGpuBytes, " + {0} GPU") : "",
        }.Where(t => t.Length > 0));

    /// <summary>Where settings, the session and vibeshift.log live.</summary>
    public string DataFolder => store.Dir;

    /// <summary>
    /// Switch from outside the window (the command line, a notification click): waits out whatever is running, then
    /// switches unless already there. Null toggles.
    /// </summary>
    public async Task SwitchToAsync(Mode? target)
    {
        // A toggle means "the other mode" as things stand now. Decided after the wait, it undid a switch already
        // under way (2026-11-23 review): the automatic switch back running, a toggle pressed, gaming mode again.
        target ??= Mode == Mode.Coding ? Mode.Gaming : Mode.Coding;
        for (int i = 0; i < 100 && (IsBusy || vibeBusy); i++) await Task.Delay(200);
        if (Mode != target) await ToggleModeAsync(automatic: false);
    }

    /// <summary>What the last switch back opened, for the tray's welcome-back notification.</summary>
    public string LastReturnMessage { get; private set; } = "";

    public int ForceCloseSeconds
    {
        get => Settings.ForceCloseSeconds;
        set { Settings.ForceCloseSeconds = value; SaveSettings(); Raise(); }
    }

    public bool KeepAppsThatAsk
    {
        get => Settings.KeepAppsThatAsk;
        set { Settings.KeepAppsThatAsk = value; SaveSettings(); Raise(); }
    }

    public bool CloseGameAppsAfter
    {
        get => Settings.CloseGameAppsAfter;
        set { Settings.CloseGameAppsAfter = value; SaveSettings(); Raise(); }
    }

    /// <summary>
    /// Apps this gaming session left open because they asked a question instead of closing, by name.
    /// <paramref name="stillRunning"/> drops the ones that have closed since (answered, or closed by hand).
    /// </summary>
    private IReadOnlyList<string> LeftOpen(bool stillRunning) => session is not { LeftOpen.Count: > 0 } s ? []
        : Switcher.Entries(Settings)
            .Where(e => s.LeftOpen.Contains(e.Id) && (!stillRunning || (rows.TryGetValue(e.Id, out var row) && row.IsRunning)))
            .Select(e => e.Name).ToList();

    public bool HasLeftOpen => LeftOpen(stillRunning: true).Count > 0;

    /// <summary>Home, while gaming: "Still open: Visual Studio. It asked a question instead of closing."</summary>
    public string LeftOpenText => LeftOpen(stillRunning: true) is { Count: > 0 } names
        ? $"Still open: {string.Join(", ", names)}. {(names.Count == 1 ? "It" : "They")} asked a question instead of closing."
        : "";

    /// <summary>
    /// The same as a notification, for a switch made with the window out of sight: its title and text, or null when
    /// nothing was left open. Not filtered by what is running: the rows haven't been refreshed since the switch.
    /// </summary>
    public (string Title, string Text)? LeftOpenNotice => LeftOpen(stillRunning: false) is { Count: > 0 } names
        ? ($"{string.Join(" and ", names)} {(names.Count == 1 ? "is" : "are")} still open",
           $"{(names.Count == 1 ? "It" : "They")} asked a question instead of closing, so VibeShift left {(names.Count == 1 ? "it" : "them")} alone.")
        : null;

    /// <summary>What Extra boost pauses, in plain words; a service VibeShift has no words for keeps its Windows name.</summary>
    public string BoostServicesText => string.Join(", ", Settings.BoostServices.Select(name => name switch
    {
        "SysMain" => "app preloading",
        "WSearch" => "search indexing",
        _ => name,
    }));

    /// <summary>The same services by the names Windows lists them under, for anyone who wants to look them up.</summary>
    public string BoostServiceNames => "Windows services: " + string.Join(", ", Settings.BoostServices);

    public string Version => "VibeShift " + typeof(MainViewModel).Assembly.GetName().Version!.ToString(3);

    /// <summary>True once, the first time the window is closed to the tray: that is when to say it is still running.</summary>
    public bool FirstTimeInTray()
    {
        if (demo || Settings.ToldAboutTray) return false;
        Settings.ToldAboutTray = true;
        store.SaveSettings(Settings); // not SaveSettings(): nothing the game watcher or hotkeys care about changed
        return true;
    }

    /// <summary>"1.10.1+07e86b4": the version and the commit this exe was built from.</summary>
    public static string Build { get; } = Format.Build(
        (Attribute.GetCustomAttribute(typeof(MainViewModel).Assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute))
            as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion);

    /// <summary>For the About tile's tooltip, and worth quoting in a bug report.</summary>
    public string BuildText => "Build " + Build;

    /// <summary>Inline note on the Apps page, e.g. why an exe couldn't be added.</summary>
    public string AppsMessage
    {
        get => appsMessage;
        private set { if (Set(ref appsMessage, value)) Raise(nameof(HasAppsMessage)); }
    }

    public bool HasAppsMessage => AppsMessage.Length > 0;

    public void AddApp(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        if (BlockList.IsBlocked(name, path, -1, Environment.ProcessId, new HashSet<int>())
            || string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
        {
            AppsMessage = $"VibeShift won't close {Format.OneLine(name)}: it's part of Windows or VibeShift itself.";
            return;
        }
        if (Settings.CustomApps.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            AppsMessage = $"{name} is already in your list.";
            return;
        }
        Settings.CustomApps.Add(path);
        AppsMessage = "";
        SaveSettings();
        _ = RefreshAsync();
    }

    public void RemoveApp(AppRow row)
    {
        Settings.RemoveCustomApp(row.Id);
        rows.Remove(row.Id);
        SaveSettings();
        _ = RefreshAsync();
    }

    public void AddGame(string path)
    {
        if (Settings.MyGames.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        Settings.MyGames.Add(path);
        MyGames.Add(path);
        // Added by hand while "Was X a game?" was waiting about the same program: that is the answer.
        if (Settings.GameGuesses.RemoveAll(g => string.Equals(g, path, StringComparison.OrdinalIgnoreCase)) > 0) RaiseGameGuess();
        SaveSettings();
    }

    public void RemoveGame(string path)
    {
        Settings.MyGames.Remove(path);
        MyGames.Remove(path);
        SaveSettings();
    }

    private void SaveSettings()
    {
        if (demo) return;
        store.SaveSettings(Settings);
        SettingsChanged?.Invoke();
    }

    public Mode Mode
    {
        get => mode;
        private set
        {
            if (!Set(ref mode, value)) return;
            foreach (var n in new[] { nameof(IsGaming), nameof(IsCoding), nameof(ModeText), nameof(ThirdLabel), nameof(ListTitle), nameof(PrimaryText), nameof(CanPlay), nameof(HasGameGuess), nameof(HasGamesLeftAlone), nameof(HasAutoPausedLine) })
                Raise(n);
        }
    }

    public bool IsGaming => Mode == Mode.Gaming;
    public bool IsCoding => Mode == Mode.Coding;
    public string ModeText => IsGaming ? "Gaming mode" : "Vibe coding mode";
    public string ThirdLabel => IsGaming ? "FREED" : "CAN FREE";
    public string ListTitle => IsGaming ? "CLOSED FOR GAMING" : "CLOSE WHEN GAMING";
    public string PrimaryText => IsBusy ? BusyText : IsGaming ? "Back to vibe coding" : "Start gaming";

    public string FreeRamText { get => freeRamText; private set => Set(ref freeRamText, value); }
    public string AppsText { get => appsText; private set => Set(ref appsText, value); }
    public string ThirdValue { get => thirdValue; private set => Set(ref thirdValue, value); }

    /// <summary>Under FREE RAM: "of 31.9 GB", the PC's RAM in all.</summary>
    public string FreeRamDetail { get => freeRamDetail; private set => Set(ref freeRamDetail, value); }

    /// <summary>Under AI APPS: "using 4.6 GB", what the open ones hold between them. Empty when none is open.</summary>
    public string AppsDetail { get => appsDetail; private set => Set(ref appsDetail, value); }

    /// <summary>
    /// Under CAN FREE / FREED: the graphics memory that goes with it ("+ 1.4 GB GPU"). Empty when it is too little
    /// to matter, or Windows doesn't count it.
    /// </summary>
    public string ThirdDetail
    {
        get => thirdDetail;
        private set { if (Set(ref thirdDetail, value)) Raise(nameof(HasThirdDetail)); }
    }

    public bool HasThirdDetail => ThirdDetail.Length > 0;

    // Below this, graphics memory isn't worth a second number on screen: every windowed app holds a little.
    private const long GpuWorthShowing = 100L << 20;

    private static string GpuText(long bytes, string format) => bytes >= GpuWorthShowing ? string.Format(format, Format.Bytes(bytes)) : "";

    public bool IsBusy
    {
        get => isBusy;
        private set
        {
            if (Set(ref isBusy, value)) { Raise(nameof(IsIdle)); Raise(nameof(PrimaryText)); Raise(nameof(CanVibeAct)); }
        }
    }

    public bool IsIdle => !IsBusy;

    public string BusyText
    {
        get => busyText;
        private set { if (Set(ref busyText, value)) { Raise(nameof(PrimaryText)); Announcement = value; } }
    }

    /// <summary>
    /// For a screen reader, which is told each time this changes: the step a switch is on, then how it ended.
    /// (On screen the same is spread over the button, the heading and the tiles, which it wouldn't read out unasked.)
    /// </summary>
    public string Announcement { get => announcement; private set => Set(ref announcement, value); }

    private static readonly int MySessionId = GetSessionId();

    private static int GetSessionId()
    {
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        return me.SessionId;
    }

    /// <summary>True when the leftover session was started by Auto mode (it can resume switching back).</summary>
    public bool SessionIsAutomatic => session?.Automatic == true;

    public async Task RefreshAsync()
    {
        if (demo) return;
        try
        {
            int self = Environment.ProcessId;
            int mySession = MySessionId;
            var snapshot = Settings.Clone(); // the UI may edit Settings while this runs
            var entries = Switcher.Entries(snapshot);
            var roots = GameRoots;
            var (detected, avail, estimated, suggestions) = await Task.Run(() =>
            {
                var all = ProcessSnapshot.Take();
                var none = new HashSet<int>();
                // Same block rules as a real switch, so the numbers shown match what would happen.
                var det = SwitchPlanner.Detect(all, entries, ProcessQuery.GetImagePath, ProcessQuery.GetCommandLine,
                    p => p.SessionId != mySession || BlockList.IsBlocked(p.Name, ProcessQuery.GetImagePath(p.Pid), p.Pid, self, none));
                // The estimate only sums RAM, so it skips the (costly) per-process spare checks.
                var plan = SwitchPlanner.PlanGaming(all, det, snapshot, automatic: false, self, (_, _) => false);
                long est = plan.EstimatedBytes;
                // Graphics memory: per row, for what a switch would close, and for the other apps' list below.
                var gpu = GpuMemory.ByProcess();
                var rowGpu = det.ToDictionary(d => d.Entry.Id, d => d.Members.Sum(m => gpu.GetValueOrDefault(m.Pid)));
                long gpuEst = plan.Close.SelectMany(t => t.KillPids).Distinct().Sum(pid => gpu.GetValueOrDefault(pid));
                // Never offer Windows, VibeShift, other users' apps, games or the launchers games depend on.
                var offers = SwitchPlanner.SuggestApps(all, det, ProcessQuery.GetImagePath, (p, path) =>
                        p.SessionId != mySession
                        || BlockList.IsBlocked(p.Name, path, p.Pid, self, none)
                        || GameRules.IsGameLauncher(p.Name)
                        || GameRules.IsCandidate(path, roots)
                        || GameRules.IsMyGame(path, snapshot.MyGames)
                        || string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase), gpu: gpu)
                    .Select(s => new SuggestionRow(s.Path, AppCatalog.Custom(s.Path).Name, Format.Bytes(s.Bytes) + GpuText(s.GpuBytes, " \u00b7 {0} GPU"))
                        { Icon = AppIcons.Cached(ReopenTarget.LocalFile(s.Path)) })
                    .ToList();
                // How to start each running app again (for vibe apps). Background-only browsers have no window to restore.
                var seen = new Dictionary<string, ClosedApp>();
                foreach (var d in det)
                {
                    var root = SwitchPlanner.LauncherRoots(all, d).FirstOrDefault();
                    if (root is null || SwitchPlanner.IsBackgroundOnly(ProcessQuery.GetCommandLine(root.Pid), ProcessQuery.HasVisibleWindow(root.Pid))) continue;
                    var exe = ProcessQuery.GetImagePath(root.Pid) is { } path ? ReopenTarget.PreferStub(path, System.IO.File.Exists) : null;
                    var target = new ClosedApp(d.Entry.Id, d.Entry.Name, exe, ProcessQuery.GetAumid(root.Pid));
                    if ((target.ExePath ?? target.Aumid) is not null) seen[d.Entry.Id] = target;
                }
                // Services a switch back left paused may be running again by now (a reboot, or started by hand).
                var paused = snapshot.PausedServices.Where(Services.IsStopped).ToList();
                return (det, ProcessQuery.AvailableRamBytes(), est, (offers, seen, paused, rowGpu, gpuEst));
            });
            RecordLaunchTargets(suggestions.seen);
            gpuByRow = suggestions.rowGpu;
            gpuEstimated = suggestions.gpuEst;
            // Only drop services this check saw restarted: a switch back that finished while it ran may have added some.
            SetPausedServices(Settings.PausedServices.Where(n => suggestions.paused.Contains(n) || !snapshot.PausedServices.Contains(n)).ToList());
            Apply(entries, detected, avail, estimated);
            ApplyVibe(entries, detected);
            SyncSuggestions(suggestions.offers);
            // Icons come after the rows, and nothing waits for them: the first look at an app's icon asks Windows'
            // shell, which can take a while (2026-11-30 review). Running apps first: their path is current.
            _ = LoadIconsAsync(suggestions.seen.Concat(Switcher.LaunchTargets(snapshot)).ToList(), suggestions.offers.Select(o => o.Path).ToList());
        }
        catch (Exception e)
        {
            Log.Write("Refresh failed: " + e.Message);
        }
    }

    public async Task ToggleModeAsync(bool automatic)
    {
        if (IsBusy || vibeBusy || demo) return;
        IsBusy = true;
        // Emptied first, so the first step always counts as a change: a second switch that begins (or fails) with the
        // same words as the last would otherwise be passed over in silence by a screen reader.
        BusyText = "";
        var progress = new Progress<string>(t => BusyText = t);
        try
        {
            if (Mode == Mode.Coding)
            {
                BusyText = "Switching...";
                if (FindGames is { } find) CurrentGamePids = await Task.Run(find);
                session = await switcher.StartGamingAsync(Settings.Clone(), automatic, CurrentGamePids, progress);
                failedReopen.Clear();
                Mode = Mode.Gaming;
                Announcement = $"Gaming mode. Freed {Format.Bytes(session.Freed)}." + (LeftOpenNotice is { } left ? $" {left.Title}. {left.Text}" : "");
            }
            else
            {
                BusyText = "Switching back...";
                var closed = session ?? new SessionState();
                // Looked for now: with Auto mode off nothing has been watching, and a switch back can come mid-game.
                if (FindGames is { } find) CurrentGamePids = await Task.Run(find);
                var result = await switcher.BackToCodingAsync(Settings.Clone(), closed, CurrentGamePids, progress);
                var targets = Switcher.LaunchTargets(Settings);
                failedReopen.Clear();
                failedReopen.UnionWith(closed.Closed.Concat(targets.Values).Where(c => result.Failed.Contains(c.Name)).Select(c => c.EntryId));
                SetPausedServices(result.StillPaused);
                // The time in gaming mode, unless the session is from before this sign-in (the PC was shut down in gaming
                // mode last night): nobody was gaming for those ten hours.
                var signedIn = await Task.Run(() => ProcessQuery.SignInTimeUtc(ProcessSnapshot.Take(), MySessionId));
                var lasted = signedIn > closed.StartedUtc ? TimeSpan.Zero : DateTime.UtcNow - closed.StartedUtc;
                LastReturnMessage = Stats.WelcomeBack(lasted, closed.Played, result.Opened, result.Failed, result.StillPaused.Count > 0);
                session = null;
                stats = store.LoadStats();
                Mode = Mode.Coding;
                Announcement = "Vibe coding mode. " + LastReturnMessage;
            }
            Switched?.Invoke(Mode, automatic);
        }
        catch (Exception e)
        {
            Log.Write($"Switch failed: {e}");
            // The switch may have got as far as saving session.json: follow the disk, so the reopen list
            // isn't overwritten by the next switch and Back to vibe coding still works.
            session = store.LoadSession();
            Mode = session is null ? Mode.Coding : Mode.Gaming;
            Announcement = $"The switch did not finish. {ModeText}.";
            Switched?.Invoke(Mode, automatic); // keep the tray in step with the mode we ended up in
        }
        finally
        {
            IsBusy = false;
        }
        await RefreshAsync(); // never throws
    }

    /// <summary>Saves a changed toggle and refreshes the CAN FREE estimate.</summary>
    private void OnToggle(AppRow row, bool on)
    {
        Settings.Toggles[row.Id] = on;
        if (on && Settings.GameApps.Remove(row.Id)) row.SetIsGameSilently(false); // can't close and open for gaming
        SaveSettings();
        _ = RefreshAsync();
    }

    /// <summary>"Open when gaming". An app can't be both opened and closed for gaming, so this turns Close off.</summary>
    private void OnGame(AppRow row, bool on)
    {
        Settings.GameApps.Remove(row.Id);
        if (on)
        {
            Settings.GameApps.Add(row.Id);
            Settings.Toggles[row.Id] = false;
            row.SetIsOnSilently(false);
        }
        SaveSettings();
        _ = RefreshAsync();
    }

    private void OnVibe(AppRow row, bool on)
    {
        Settings.VibeApps.Remove(row.Id);
        if (on) Settings.VibeApps.Add(row.Id);
        SaveSettings();
    }

    /// <summary>Remembers how to start each running app, so it can be opened as a vibe app later.</summary>
    private void RecordLaunchTargets(IReadOnlyDictionary<string, ClosedApp> seen)
    {
        bool changed = false;
        foreach (var (id, target) in seen)
        {
            if (Settings.LaunchTargets.TryGetValue(id, out var known) && known == target) continue;
            Settings.LaunchTargets[id] = target;
            changed = true;
        }
        if (changed && !demo) store.SaveSettings(Settings);
    }

    private void Apply(IReadOnlyList<CatalogEntry> entries, IReadOnlyList<Detected> detected, long avail, long estimated)
    {
        var running = detected.ToDictionary(d => d.Entry.Id);
        bool learned = false;
        foreach (var d in detected.Where(d => d.Entry.Kind != EntryKind.Custom && !Settings.KnownApps.Contains(d.Entry.Id)))
        {
            Settings.KnownApps.Add(d.Entry.Id);
            learned = true;
        }
        if (learned) store.SaveSettings(Settings);

        var closedIds = session?.ClosedEntryIds ?? [];
        var leftOpen = session?.LeftOpen ?? [];
        var all = new List<AppRow>();
        foreach (var e in entries)
        {
            bool isRunning = running.TryGetValue(e.Id, out var d);
            bool listed = isRunning || e.Kind == EntryKind.Custom || Settings.KnownApps.Contains(e.Id) || closedIds.Contains(e.Id);
            if (!listed) continue;
            var row = Row(e);
            row.IsRunning = isRunning;
            row.SetIsOnSilently(Settings.IsOn(e));
            row.SetIsVibeSilently(Settings.VibeApps.Contains(e.Id));
            row.SetIsGameSilently(Settings.GameApps.Contains(e.Id));
            row.ShowToggle = IsCoding;
            row.RamText = isRunning ? Format.Bytes(d!.Bytes) + GpuText(gpuByRow.GetValueOrDefault(e.Id), " \u00b7 {0} GPU") : "not running";
            row.Icon = IconOf(e);
            if (isRunning) failedReopen.Remove(e.Id);

            if (IsGaming && !isRunning && !closedIds.Contains(e.Id) && row.IsVibe)
            {
                row.IsDimmed = true;
                row.Tag = OpensAfter; // a vibe app that wasn't open: it starts when you switch back
            }
            else if (IsGaming && closedIds.Contains(e.Id) && !isRunning)
            {
                row.IsDimmed = true;
                bool wslOnly = e.Kind == EntryKind.DockerWsl && session!.Closed.All(c => c.EntryId != e.Id);
                row.Tag = e.Kind == EntryKind.Mcp ? "come back when their app restarts"
                    : wslOnly ? "starts again when needed"
                    : e.Reopen && session!.Closed.Any(c => c.EntryId == e.Id) ? ReopensAfter : "";
            }
            else
            {
                row.IsDimmed = false;
                // Closed for gaming but opened again since (Ctrl+Alt+V, the Vibe page, by hand): it isn't closed any more.
                // Or never closed at all: it answered the close request with a question, and was left open.
                row.Tag = IsGaming && isRunning
                    ? (leftOpen.Contains(e.Id) ? AppRow.Asked : closedIds.Contains(e.Id) ? "open again" : "left running")
                    : failedReopen.Contains(e.Id) ? AppRow.CouldNotReopen : "";
            }
            all.Add(row);
        }

        var home = all.Where(r => IsGaming
            ? r.IsRunning || closedIds.Contains(r.Id) || r.Tag == OpensAfter
            : r.IsRunning || failedReopen.Contains(r.Id)).ToList();
        Sync(AllRows, all);
        Sync(HomeRows, home);
        Raise(nameof(LeftOpenText));
        Raise(nameof(HasLeftOpen));

        FreeRamText = Format.Bytes(avail);
        AppsText = $"{all.Count(r => r.IsRunning)} open";
        FreeRamDetail = "of " + Format.Bytes(ProcessQuery.TotalRamBytes());
        // Each process once: an MCP server under Claude belongs to both rows.
        long inUse = detected.SelectMany(d => d.Members).DistinctBy(p => p.Pid).Sum(p => p.PrivateBytes);
        AppsDetail = inUse > 0 ? "using " + Format.Bytes(inUse) : "";
        ThirdValue = Format.Bytes(IsGaming ? session?.Freed ?? 0 : estimated);
        ThirdDetail = GpuText(IsGaming ? session?.KilledGpuBytes ?? 0 : gpuEstimated, "+ {0} GPU");
        UpdateStats();
    }

    /// <summary>Graphics memory per row and for what a switch would close, from the last refresh.</summary>
    private IReadOnlyDictionary<string, long> gpuByRow = new Dictionary<string, long>();
    private long gpuEstimated;

    // "after" alone left people asking "after what?"
    private const string ReopensAfter = "reopens when you're back", OpensAfter = "opens when you're back";

    /// <summary>The icons the last refresh read, by row id.</summary>
    private IReadOnlyDictionary<string, AppIcon?> icons = new Dictionary<string, AppIcon?>();

    private AppIcon? IconOf(CatalogEntry e) => AppRow.HasOwnIcon(e) ? icons.GetValueOrDefault(e.Id) : null;

    /// <summary>
    /// Reads the rows' icons on a worker thread and puts them on the rows. Icons for the "using the most RAM" list
    /// are only read into memory here: its rows are rebuilt every refresh, and pick them up on the next one.
    /// </summary>
    private async Task LoadIconsAsync(IReadOnlyList<KeyValuePair<string, ClosedApp>> targets, IReadOnlyList<string> otherPaths)
    {
        // One at a time: a refresh comes every 3 seconds, and a shell that is slow to answer would otherwise be
        // asked the same questions again by each of them (2026-11-30 review).
        if (loadingIcons) return;
        loadingIcons = true;
        try
        {
            var names = new Dictionary<string, string?>();
            foreach (var (id, target) in targets) names.TryAdd(id, ReopenTarget.IconName(target));
            var read = await Task.Run(() =>
            {
                foreach (var path in otherPaths) AppIcons.For(ReopenTarget.LocalFile(path));
                return names.ToDictionary(name => name.Key, name => AppIcons.For(name.Value));
            });
            icons = read;
            foreach (var row in rows.Values) row.Icon = IconOf(row.Entry);
            foreach (var row in vibeRows.Values) row.Icon = IconOf(row.Entry);
        }
        catch (Exception e)
        {
            Log.Write("Icons: " + e.Message); // a list without icons is still a list
        }
        finally
        {
            loadingIcons = false;
        }
    }

    private bool loadingIcons;

    /// <summary>
    /// Fills the mockup's sample numbers, for --screenshot. <paramref name="iconNames"/>: row id to exe path or
    /// shell:AppsFolder name, to draw real icons in place of the letters. <paramref name="asked"/>: gaming mode with
    /// one app (Cursor) left open because it asked a question, so that state can be looked at too.
    /// </summary>
    public void LoadDemo(Mode demoMode, IReadOnlyDictionary<string, string>? iconNames = null, bool asked = false, bool guess = false)
    {
        Mode = demoMode;
        if (guess)
        {
            Settings.GameGuesses.Add(@"D:\Games\Hades\Hades.exe");
            RaiseGameGuess();
            WhatsNewUrl = "https://github.com/bth0mp/VibeShift/releases"; // the link after an update, in the same picture
            SetGamesLeftAlone(["Deadlock"]); // and the line about a game Auto mode is leaving alone: Home at its fullest
            Settings.AutoMode = true;
            Settings.AutoPausedUntilUtc = DateTime.UtcNow.AddHours(1); // and "Paused until ..."
            RaiseAutoPause();
        }
        // Read on a worker thread, as a refresh does, so a render shows what the running app would.
        if (iconNames is not null) icons = Task.Run(() => iconNames.ToDictionary(kv => kv.Key, kv => AppIcons.For(kv.Value))).Result;
        var sample = new (string Id, long Bytes, bool On)[]
        {
            ("claude-desktop", 1_181_116_006, true), ("chatgpt", 671_088_640, true), ("cursor", 943_718_400, true),
            ("mcp", 576_716_800, true), ("docker-wsl", 2_040_109_466, false),
        };
        var list = new List<AppRow>();
        foreach (var (id, bytes, on) in sample)
        {
            var row = Row(AppCatalog.BuiltIn.Single(e => e.Id == id));
            bool leftOpen = asked && IsGaming && id == "cursor";
            row.SetIsOnSilently(on);
            row.SetIsVibeSilently(id is "claude-desktop" or "chatgpt");
            row.IsRunning = IsCoding || !on || leftOpen;
            row.ShowToggle = IsCoding;
            // one row with graphics memory, so that text is in the pictures too
            row.RamText = Format.Bytes(bytes) + (id == "claude-desktop" ? GpuText(450L << 20, " \u00b7 {0} GPU") : "");
            row.Icon = IconOf(row.Entry);
            row.IsDimmed = IsGaming && on && !leftOpen;
            row.Tag = !IsGaming ? "" : leftOpen ? AppRow.Asked : !on ? "left running" : id == "mcp" ? "come back when their app restarts" : ReopensAfter;
            list.Add(row);
        }
        if (asked && IsGaming)
        {
            session = new SessionState { LeftOpen = { "cursor" } };
            Raise(nameof(LeftOpenText));
            Raise(nameof(HasLeftOpen));
        }
        Sync(HomeRows, list);
        Sync(AllRows, list);
        SyncSuggestions([new(@"C:\Spotify\Spotify.exe", "Spotify", "412 MB"), new(@"C:\OBS\obs64.exe", "OBS Studio", "386 MB \u00b7 310 MB GPU")]);
        var vibeSample = new (string Id, string Status)[]
        {
            ("claude-desktop", "running \u00b7 1.1 GB \u00b7 450 MB GPU"), ("chatgpt", "running \u00b7 640 MB"), ("cursor", "closed"), ("ollama", "closed"), ("lmstudio", "closed"),
        };
        var vibeList = new List<VibeAppRow>();
        foreach (var (id, status) in vibeSample)
        {
            var row = new VibeAppRow(AppCatalog.BuiltIn.Single(e => e.Id == id), (_, _) => { });
            row.SetIsOpenSilently(status != "closed");
            row.Status = status;
            row.Icon = IconOf(row.Entry);
            vibeList.Add(row);
        }
        Sync(VibeRows, vibeList);
        Raise(nameof(HasVibeRows));
        Games =
        [
            new("steam:1422450", "Deadlock", "steam://rungameid/1422450", DateTime.UtcNow),
            new("steam:730", "Counter-Strike 2", "steam://rungameid/730", DateTime.UtcNow.AddDays(-7)),
            new("steam:221100", "DayZ", "steam://rungameid/221100", DateTime.UtcNow.AddDays(-9)),
        ];
        Raise(nameof(Games));
        RaisePlay();
        if (IsGaming) SetPlaying([("Deadlock", @"D:\SteamLibrary\steamapps\common\Deadlock\game\bin\win64\deadlock.exe")]);
        NotGames.Add(@"D:\SteamLibrary\steamapps\common\Rusty's Retirement\Rusty's Retirement.exe");
        Raise(nameof(HasNotGames));
        StatsText = IsGaming ? "In gaming mode for 1 h 12 m" : "Last 7 days: 4 sessions · 18.2 GB freed · 9 h 12 m in gaming mode";
        PowerPlanOptions = [new("", "Don't change"), new("1", "Balanced"), new("2", "High performance"), new("3", "Power saver")];
        FreeRamText = IsGaming ? "11.4 GB" : "8.2 GB";
        AppsText = !IsGaming ? "4 open" : asked ? "1 open" : "0 open";
        ThirdValue = "3.2 GB";
        ThirdDetail = "+ 1.4 GB GPU";
        FreeRamDetail = "of 31.9 GB";
        AppsDetail = IsGaming ? "" : "using 5.1 GB";
    }

    private void SyncSuggestions(IReadOnlyList<SuggestionRow> wanted)
    {
        if (Suggestions.Select(s => (s.Path, s.RamText)).SequenceEqual(wanted.Select(s => (s.Path, s.RamText)))) return;
        Suggestions.Clear();
        foreach (var s in wanted) Suggestions.Add(s);
        Raise(nameof(HasSuggestions));
    }

    private AppRow Row(CatalogEntry e)
    {
        if (!rows.TryGetValue(e.Id, out var row)) rows[e.Id] = row = new AppRow(e, demo ? null : OnToggle, demo ? null : OnVibe, demo ? null : OnGame);
        return row;
    }

    private static void Sync<T>(ObservableCollection<T> target, List<T> wanted)
    {
        if (target.SequenceEqual(wanted)) return;
        target.Clear();
        foreach (var r in wanted) target.Add(r);
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name!);
        return true;
    }

    private void Raise([CallerMemberName] string name = "") => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public sealed record ThemeOption(ThemeChoice Value, string Label);

    public sealed class RelayCommand(Func<Task> run) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public async void Execute(object? parameter)
        {
            try
            {
                await run();
            }
            catch (Exception e)
            {
                Log.Write("Command failed: " + e); // async void: an escaped exception would take the app down
            }
        }
    }
}
