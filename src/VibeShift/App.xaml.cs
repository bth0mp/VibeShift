using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VibeShift.Core.Catalog;
using VibeShift.Core.Games;
using VibeShift.Core.Native;
using VibeShift.Core.Processes;
using VibeShift.Core.State;
using VibeShift.Core.Switching;
using VibeShift.Core.Updates;

namespace VibeShift;

public partial class App : Application
{
    // Back 10 s after the game closes (a launcher restarting it doesn't bounce the apps); Auto mode counts down 10 s
    // before starting, so a misdetection or an unsaved file can be saved with one click.
    private readonly AutoModeTracker tracker = new(TimeSpan.FromSeconds(10), startDelay: TimeSpan.FromSeconds(10));
    private readonly IdleReminder reminder = new(TimeSpan.FromHours(2));
    private readonly GameGuess guess = new();
    private string loggedLeftAlone = ""; // the games last said, in the log, to be left alone by Auto mode
    // The pause was found over, and the games running at that moment have not been put on the leave-alone list yet.
    // Kept until a poll gets as far as the tracker: at startup the first polls come before the game folders are
    // known, and a poll can fail on the way (2026-11-30 review: the one poll's worth of "still paused" was lost).
    private bool pauseEndedPending;
    private readonly DateTime startedUtc = DateTime.UtcNow;
    private readonly long startedTick = Environment.TickCount64;

    /// <summary>
    /// The time the countdowns and delays run on: when VibeShift started plus the uptime since (sleep included), so it
    /// only moves forward. On the PC's own clock, setting it back an hour (by hand, or Windows correcting it after a
    /// dual boot) held the switch back up for that hour, and setting it forward skipped Auto mode's 10 seconds.
    /// </summary>
    private DateTime Now => startedUtc.AddMilliseconds(Environment.TickCount64 - startedTick);

    /// <summary>
    /// When gaming mode began, on that same time, or when VibeShift started in it: games before then went unseen. A
    /// session left from yesterday said "no game for 2 hours" 3 s after starting, even right after --gaming
    /// (2026-11-23 live check).
    /// </summary>
    private DateTime gamingSince;

    private Dictionary<int, string> loggedGames = [];
    private Mutex? instance;
    private EventWaitHandle? showSignal;
    private MainWindow? window;
    private MainViewModel? vm;
    private Tray? tray;
    private Hotkeys? hotkeys;
    private GameWatcher? watcher;
    private bool quitting, quitAsked, ticking, started;
    private bool leftoverSession; // started in gaming mode, and nothing has switched since
    private const string InstanceName = @"Local\VibeShift.Instance";
    private string instanceName = InstanceName;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Elevated Extra boost helper: do the one service job and leave. Malformed --services args exit with
        // an error instead of falling through to a full (elevated) app start.
        if (e.Args.Length > 0 && e.Args[0] == "--services")
        {
            Shutdown(Services.RunHelper(e.Args));
            return;
        }
        if (Arg(e.Args, "--screenshot") is { } png)
        {
            Screenshot(png, Arg(e.Args, "--theme") ?? "dark", Arg(e.Args, "--demo") ?? "coding", Arg(e.Args, "--page") ?? "home",
                e.Args.Contains("--bottom"), double.TryParse(Arg(e.Args, "--scroll"), out double scroll) ? scroll : 0, Arg(e.Args, "--icons"));
            return;
        }

        string? command = e.Args.FirstOrDefault(a => Commands.Contains(a));

        // Started from the terminal of an app VibeShift closes (Claude Code, an AI app's shell)? Closing that app for
        // gaming would end its job and VibeShift with it, mid-switch, and the app's file virtualization would hide the
        // user's real settings. Hand over to a copy Explorer starts outside it.
        if (HandedOverToExplorer(command))
        {
            Shutdown();
            return;
        }

        // One instance: a second launch just brings the first window forward.
        // A copy with its own data folder (VIBESHIFT_DATA) is its own instance, so test runs never stop the real one.
        string scope = Environment.GetEnvironmentVariable(JsonStore.DataDirVariable) is { Length: > 0 } d
            ? "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(d.ToLowerInvariant())))[..12]
            : "";
        instanceName = InstanceName + scope;
        instance = new Mutex(true, instanceName, out bool first);
        // A second launch signals the first and leaves: plain, it shows the window; with --gaming, --coding or --toggle
        // it switches modes, so a Stream Deck button or a script can drive VibeShift.
        var signals = new[] { "Show" }.Concat(Commands.Select(c => "Cmd" + c)).Select(name =>
            new EventWaitHandle(false, EventResetMode.AutoReset, SignalName(name, scope))).ToArray();
        showSignal = signals[0];
        if (!first)
        {
            signals[command is null ? 0 : 1 + Array.IndexOf(Commands, command)].Set();
            Shutdown();
            return;
        }
        new Thread(() =>
        {
            while (true)
            {
                int i = WaitHandle.WaitAny(signals);
                Dispatcher.BeginInvoke(() =>
                {
                    if (i == 0) ShowWindow();
                    else _ = RunCommandAsync(Commands[i - 1]);
                });
            }
        }) { IsBackground = true, Name = "signals" }.Start();

        var store = JsonStore.Default;
        Log.Init(store.Dir);
        Log.Write($"VibeShift {MainViewModel.Build} started"); // which build wrote what follows
        // The exe an update replaced is still there the first time the new one starts: seen before it is cleared away.
        bool justUpdated = Environment.ProcessPath is { } replaced && File.Exists(replaced + ".old");
        if (Environment.ProcessPath is { } exe) Updater.CleanUp(exe);
        DispatcherUnhandledException += (_, ev) =>
        {
            Log.Write("Unhandled: " + ev.Exception);
            ev.Handled = true; // a tray app that vanishes mid-game is worse than one that logged an error
            // ...but if startup itself failed, there's no window or tray: exit rather than linger invisibly,
            // holding the single-instance lock so every relaunch does nothing.
            if (!started) Shutdown(1);
        };
        var settings = store.LoadSettings();
        ThemeManager.Apply(settings.Theme);
        if (settings.StartWithWindows) StartupRegistration.Set(true); // refresh the path if the exe moved

        // A leftover session.json means we crashed or rebooted mid-game: the view model opens in Gaming mode.
        vm = new MainViewModel(store, settings);
        vm.NoteVersion(justUpdated);
        // Mid-game crash, update or reboot: keep switching back by itself once the game is gone.
        if (vm.HasSession)
        {
            // Shut down or signed out in gaming mode: the game is gone whatever it was, so this counts as it closing.
            // Not with Extra boost's services paused: restarting them takes an admin prompt, which shouldn't greet a
            // sign-in nobody asked it at.
            using var me = Process.GetCurrentProcess();
            bool signedOut = !vm.SessionPausedServices
                             && vm.SessionStartedUtc < ProcessQuery.SignInTimeUtc(ProcessSnapshot.Take(), me.SessionId);
            tracker.Resume(vm.SessionIsAutomatic, settings.ReturnWhenGameCloses, Now, signedOut);
            gamingSince = Now;
            leftoverSession = true;
            Log.Write(signedOut ? "Started in gaming mode, from before the last sign-out" : "Started in gaming mode");
        }
        window = new MainWindow(vm);
        window.Closing += (_, ev) =>
        {
            if (quitting) return;
            ev.Cancel = true;
            // Windows also "closes" a window that was never on screen, when the session ends or startup fails.
            bool wasOnScreen = window.IsVisible;
            window.Hide();
            // The first time only: the window is gone, the app isn't, and nothing on screen says so.
            if (wasOnScreen && vm.FirstTimeInTray())
                tray?.Notify("VibeShift is still running", "It's by the clock, under the ^ arrow if you can't see it. Right-click it to switch modes or quit.", ShowWindow);
            Dispatcher.BeginInvoke(TrimMemory, DispatcherPriority.ApplicationIdle);
        };
        // Signing out or shutting down closes the window too. That isn't the user closing it: no notice then (it would
        // be spent unseen), and nothing to hide (2026-11-30 review).
        SessionEnding += (_, _) => quitting = true;
        tray = new Tray(ShowWindow, () => vm.ToggleModeAsync(automatic: false), QuitFromTray,
            vm.OpenAllAsync, vm.CloseAllAsync, vm.VibeAppsNow, vm.SetVibeAppAsync,
            () => vm.CanPlay ? "Play " + vm.PlayTarget!.Name : null, vm.PlayAsync,
            () => vm.OtherGames.Select(g => (g.Id, g.Name)).ToList(), vm.PlayGameAsync,
            () => vm.GameStartChoice, choice => vm.GameStartChoice = choice,
            () => vm.PauseMenuText, () => { if (vm.IsAutoPaused) vm.ResumeAuto(); else vm.PauseAuto(TimeSpan.FromHours(1)); });
        vm.PropertyChanged += (_, ev) =>
        {
            if (ev.PropertyName is nameof(MainViewModel.PlayingText)) tray?.Update(vm.Mode, vm.TrayDetail);
        };
        hotkeys = new Hotkeys(window);
        ApplyHotkeys();
        vm.SettingsChanged += ApplyHotkeys;
        vm.SettingsChanged += () => _ = vm.LoadGamesAsync();
        _ = vm.LoadGamesAsync();
        _ = vm.LoadPowerPlansAsync();
        vm.RestartRequested += RestartInto;
        tray.Update(vm.Mode, vm.TrayDetail);
        var shownMode = vm.Mode;
        vm.Switched += (mode, automatic) =>
        {
            // Raised after a failed switch too (to keep the tray in step), with the mode unchanged.
            bool changed = mode != shownMode;
            shownMode = mode;
            if (changed && mode == Mode.Gaming) gamingSince = Now;
            leftoverSession = false;
            tray.Update(mode, vm.TrayDetail);
            reminder.Reset();
            loggedGames = [];
            vm.SetPlaying([]);
            vm.SetGamesLeftAlone([]); // looked at again on the next poll, for the new mode
            loggedLeftAlone = "";
            if (!automatic) tracker.ManualSwitch(mode, vm.CurrentGamePids, vm.Settings.ReturnWhenGameCloses);
            // Auto mode's start failed: leave that game alone, or the countdown comes round again every few seconds.
            else if (!changed && mode == Mode.Coding) tracker.CancelStart(vm.CurrentGamePids);
            // The Play button offers the game played last, which may just have changed.
            if (changed && mode == Mode.Coding) _ = vm.LoadGamesAsync();
            // Back from gaming with the window out of sight: say what opened. Nothing ever pops up while you play.
            if (changed && mode == Mode.Coding && !window.IsVisible) tray.Notify("Back to vibe coding", vm.LastReturnMessage);
            // An app that asked a question instead of closing was left open: say which. Like the 10-second notice,
            // Windows holds this back while a game runs full screen.
            if (changed && mode == Mode.Gaming && !window.IsVisible && vm.LeftOpenNotice is { } notice) tray.Notify(notice.Title, notice.Text);
        };
        // "Switch back when my game closes" flipped in the middle of a session started by hand applies now, not at
        // the next switch. (A session Auto mode started switches back whatever the setting says.)
        vm.SettingsChanged += () =>
        {
            if (vm.Mode == Mode.Gaming && !vm.SessionIsAutomatic) tracker.SetReturnWhenGameCloses(vm.Settings.ReturnWhenGameCloses);
        };
        // "Not a game" mid-session: one started by hand waits for a real game again, so the app just ruled out doesn't
        // count as "the game closed" (you may be playing something VibeShift can't see). One Auto mode started because
        // of it switches back once it's gone.
        vm.NotAGameMarked += () =>
        {
            if (!vm.SessionIsAutomatic) tracker.ManualSwitch(Mode.Gaming, [], vm.Settings.ReturnWhenGameCloses);
        };
        vm.SettingsChanged += RebuildWatcher;
        vm.FindGames = () => watcher is { } w ? w.Scan(ProcessSnapshot.Take()) : [];
        RebuildWatcher();

        if (!e.Args.Contains("--tray") && command is null) window.Show();
        else Dispatcher.BeginInvoke(TrimMemory, DispatcherPriority.ApplicationIdle);
        _ = vm.RefreshAsync();
        if (command is not null) _ = RunCommandAsync(command);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += async (_, _) => await TickAsync();
        timer.Start();
        // Game folders and the Play list were only read at start and when a setting changed. A game installed since
        // (an Epic, GOG, Ubisoft or Battle.net game is a folder of its own) went unseen until VibeShift restarted: no
        // Auto mode for it, and no switch back when it closed (2026-11-25 review).
        var librariesTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        librariesTimer.Tick += (_, _) =>
        {
            RebuildWatcher();
            _ = vm.LoadGamesAsync();
        };
        librariesTimer.Start();
        // Update check, only if the user turned it on: shortly after start, then once a day.
        var updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        updateTimer.Tick += (_, _) =>
        {
            updateTimer.Interval = TimeSpan.FromHours(24);
            _ = vm.CheckUpdatesAsync(quiet: true);
        };
        updateTimer.Start();
        started = true;
    }

    /// <summary>
    /// Restarts VibeShift through Explorer when it shares a job with an app it may close. True once the new copy (or
    /// one already running) holds the single-instance lock; false to carry on here.
    /// </summary>
    private static bool HandedOverToExplorer(string? command)
    {
        // ponytail: Explorer passes on neither VIBESHIFT_DATA nor arguments, so test copies and --tray starts stay put,
        // and a command (--gaming, an AI agent's likeliest way to start VibeShift) is signalled to the new copy once it
        // runs, which shows its window like any plain start; a temporary .lnk could carry --tray if that ever matters
        if (Environment.GetEnvironmentVariable(JsonStore.DataDirVariable) is { Length: > 0 }
            || Environment.GetCommandLineArgs().Length > (command is null ? 1 : 2) || Environment.ProcessPath is not { } exe) return false;
        if (InstanceRunning()) return false; // a copy is already running: this one just shows it, as usual
        try
        {
            var job = ProcessQuery.MyJobPids();
            if (job.Count == 0) return false;
            var inJob = ProcessSnapshot.Take().Where(p => job.Contains(p.Pid)).ToList();
            var apps = SwitchPlanner.Detect(inJob, AppCatalog.BuiltIn, ProcessQuery.GetImagePath, ProcessQuery.GetCommandLine, _ => false);
            if (!SwitchPlanner.SharesJobWithApp(job, Environment.ProcessId, apps)) return false;
            // Held during the hand-over, so the copy Explorer starts never hands over in turn.
            using var handover = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\VibeShift.Handover", out bool mine);
            if (!mine)
            {
                // Another start from this job is handing over right now (an agent ran the command twice). Carrying on
                // would race the copy Explorer is starting for the lock, and winning it means running inside the job
                // after all, where the first start's command then lands. Wait for that copy, then signal it like any
                // second start (2026-11-25 review).
                for (int i = 0; i < 50 && !InstanceRunning(); i++) Thread.Sleep(200);
                return false;
            }
            Process.Start(new ProcessStartInfo(ReopenTarget.Explorer, $"\"{exe}\"") { UseShellExecute = false })?.Dispose();
            // Explorer always "succeeds": leave only once the new copy has taken the lock.
            for (int i = 0; i < 50; i++)
            {
                Thread.Sleep(200);
                if (!InstanceRunning()) continue;
                if (command is not null) SignalWhenReady("Cmd" + command);
                return true;
            }
        }
        catch (Exception)
        {
            // a failed check must never stop VibeShift starting: carry on here, as before
        }
        return false;
    }

    /// <summary>A copy without its own data folder holds the single-instance lock.</summary>
    private static bool InstanceRunning()
    {
        if (!Mutex.TryOpenExisting(InstanceName, out var running)) return false;
        running.Dispose();
        return true;
    }

    private static string SignalName(string name, string scope) => $@"Local\VibeShift.{name.Replace("--", ".")}{scope}";

    /// <summary>
    /// Sets a signal of a copy that has just taken the lock. It creates its signals right after the lock, so wait for
    /// them to exist: one set before then would vanish with this copy.
    /// </summary>
    private static void SignalWhenReady(string name)
    {
        for (int i = 0; i < 25; i++)
        {
            if (EventWaitHandle.TryOpenExisting(SignalName(name, ""), out var signal))
            {
                using (signal) signal.Set();
                return;
            }
            Thread.Sleep(200);
        }
    }

    /// <summary>
    /// An update was swapped in: hand the single-instance lock to the new exe and leave. False if the new exe
    /// wouldn't start (antivirus, SmartScreen): this copy then takes the lock back and stays, rather than leave no
    /// VibeShift running and, in gaming mode, the closed apps with nothing to bring them back.
    /// </summary>
    private bool RestartInto(string exe)
    {
        try
        {
            instance?.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // not held by this thread; disposing still frees it once we exit
        }
        instance?.Dispose();
        instance = null;
        try
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            if (window?.IsVisible != true) start.ArgumentList.Add("--tray");
            Process.Start(start)?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Write("Restart after update failed: " + e.Message); // the next launch runs the new version
            instance = new Mutex(true, instanceName, out _);
            return false;
        }
        Quit();
        return true;
    }

    /// <summary>Ctrl+Alt+G switch modes, Ctrl+Alt+V open all AI apps, Ctrl+Alt+P play; off when the setting is.</summary>
    private void ApplyHotkeys()
    {
        if (hotkeys is null || vm is null) return;
        if (!vm.Settings.Hotkeys)
        {
            hotkeys.Unregister();
            vm.HotkeyStatus = "";
            return;
        }
        (char Key, string Label, Action Run)[] keys =
        [
            ('G', "Ctrl+Alt+G", () => _ = vm.ToggleModeAsync(automatic: false)),
            ('V', "Ctrl+Alt+V", () => _ = vm.OpenAllAsync()),
            ('P', "Ctrl+Alt+P", () => _ = vm.PlayAsync()),
        ];
        // Ctrl+Alt is AltGr. A shortcut on a key this keyboard types with (AltGr+V is @ on a Hungarian one, AltGr+G is ])
        // would swallow the character and act instead, so those keys stay with the keyboard.
        // ponytail: looked up at start and when a setting changes; a keyboard layout added later counts from then on
        var typed = keys.Select(k => (k.Label, Types: Keyboard.AltGrTypes(k.Key))).Where(k => k.Types is not null).ToList();
        var taken = hotkeys.Register(keys.Where(k => typed.All(t => t.Label != k.Label)).ToList());
        var notes = new List<string>();
        if (taken.Count > 0) notes.Add($"{string.Join(" and ", taken)} {(taken.Count == 1 ? "is" : "are")} already used by another app.");
        if (typed.Count > 0)
            notes.Add($"{string.Join(" and ", typed.Select(t => t.Label))} {(typed.Count == 1 ? "is" : "are")} off: on your keyboard " +
                      $"{(typed.Count == 1 ? "it types" : "they type")} {string.Join(" and ", typed.Select(t => t.Types))}.");
        string status = string.Join(" ", notes);
        if (status.Length > 0 && status != vm.HotkeyStatus) Log.Write("Hotkeys: " + status); // every settings save lands here
        vm.HotkeyStatus = status;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        hotkeys?.Dispose();
        tray?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }

    private static readonly string[] Commands = ["--gaming", "--coding", "--toggle", "--play", "--open-all", "--close-all"];

    /// <summary>
    /// A command from this copy's own command line, or signalled by a second launch: --gaming / --coding / --toggle
    /// switch modes, --play is the Play button, --open-all / --close-all are the Vibe page's two buttons. Waits for the
    /// game watcher first (a fresh start hasn't found the game libraries yet), so a switch still protects a running game.
    /// </summary>
    private async Task RunCommandAsync(string command)
    {
        if (vm is null) return;
        try
        {
            // Gaming mode left over from before this start may be set to switch back within seconds, and a command
            // first waits (for the game watcher, for the list of games). Settled before the waiting, or the switch
            // back lands in the middle of it: the apps reopen, and the command then closes them again (2026-11-30
            // review). --gaming and --play both say a game is about to start.
            if (leftoverSession && vm.Mode == Mode.Gaming && command is "--gaming" or "--play")
                tracker.ManualSwitch(Mode.Gaming, vm.CurrentGamePids, vm.Settings.ReturnWhenGameCloses || vm.SessionIsAutomatic);
            for (int i = 0; i < 50 && watcher is null; i++) await Task.Delay(200);
            Log.Write("Command line: " + command);
            switch (command)
            {
                // The Vibe page's buttons switch no mode, so a session left over from before this start is not theirs to settle.
                case "--open-all" or "--close-all":
                    // They do nothing while a switch or another of them is running: wait for it, as the switches do,
                    // and say so if it never ends, rather than drop the command without a word.
                    for (int i = 0; i < 100 && !vm.CanVibeAct; i++) await Task.Delay(200);
                    if (!vm.CanVibeAct)
                    {
                        Log.Write($"Command line {command}: VibeShift was still busy after 20 s, so it wasn't done");
                        return;
                    }
                    if (command == "--open-all") await vm.OpenAllAsync();
                    else await vm.CloseAllAsync();
                    return;
                case "--play":
                    // A fresh start is still listing the installed games: without the list there is no game to play.
                    for (int i = 0; i < 50 && !vm.GamesLoaded; i++) await Task.Delay(200);
                    if (vm.PlayTarget is null) Log.Write("Play: there is no game to play (none found, and none under My games)");
                    else await vm.PlayAsync();
                    break;
                default:
                    await vm.SwitchToAsync(command switch { "--gaming" => Mode.Gaming, "--coding" => Mode.Coding, _ => null });
                    break;
            }
            // Gaming mode left over from before this start (a shutdown, a crash) may be set to switch back within
            // seconds: after a sign-out it counts as the game closed. --gaming then did nothing, and the apps came back
            // ~10 s later (2026-11-23 review). The command says a game is about to start: wait for it, as after a click.
            // ponytail: the old session is kept as it is, so apps started since sign-in stay open; carrying its reopen
            // list into a fresh Start gaming would close them too
            if (leftoverSession && vm.Mode == Mode.Gaming)
            {
                // A session Auto mode started still switches back whatever the setting says: with the setting off, the
                // command left one in gaming mode for good (2026-11-25 review).
                tracker.ManualSwitch(Mode.Gaming, vm.CurrentGamePids, vm.Settings.ReturnWhenGameCloses || vm.SessionIsAutomatic);
                Log.Write("Gaming mode from before this start: now waiting for a game, as asked");
            }
            leftoverSession = false;
        }
        catch (Exception e)
        {
            Log.Write($"Command line {command} failed: {e.Message}");
        }
    }

    /// <summary>"Ask me": a game started. One click on the notification switches to gaming mode; ignoring it closes nothing.</summary>
    private void AskToStart(string? gamePath)
    {
        string name = gamePath is null ? "A game" : GameRules.DisplayName(gamePath, vm!.GameRoots);
        Log.Write($"Ask me: {name} started");
        tray?.Notify($"{name} started", "Click here to switch to gaming mode and close your apps.", () =>
        {
            // Only while a game still runs: the notification can be clicked from the notification centre long after
            // the game closed, and closing every app then would be a surprise. (Any game, not just this one: a
            // launcher may have handed over to the real exe since.)
            if (vm!.Mode == Mode.Coding && vm.FindGames?.Invoke().Count > 0) _ = vm.SwitchToAsync(Mode.Gaming);
            else ShowWindow();
        },
        // The notification centre is where Windows puts this while the game is full screen, so the click usually comes
        // minutes later. With the usual 30 s limit it then only opened the window (2026-11-25 review); the check
        // above is what keeps a late click from surprising anyone.
        clickExpires: false);
    }

    /// <summary>Refreshes the visible window and runs Auto mode and Ask me. Does nothing while hidden with both off.</summary>
    private async Task TickAsync()
    {
        if (ticking || vm is null || window is null || vm.IsBusy) return;
        ticking = true;
        try
        {
            if (window.IsVisible) await vm.RefreshAsync();
            pauseEndedPending |= vm.RefreshAutoPause();
            // Watch for games starting (Auto mode) or, all through gaming mode, for the game closing (Auto mode or
            // "Switch back when my game closes") and for gaming mode outliving it.
            var s = vm.Settings;
            bool gaming = vm.Mode == Mode.Gaming;
            bool ask = s.AskOnGameStart && !s.AutoMode;
            if ((gaming || s.AutoMode || ask) && watcher is { } w)
            {
                // Copies for the worker: what has been decided about already, one way or the other.
                var (roots, mine, decided) = (vm.GameRoots, s.MyGames.ToList(), s.NotGames.Concat(s.GameGuesses).ToList());
                var apps = Switcher.Entries(s).SelectMany(e => e.ProcessNames).ToHashSet(StringComparer.OrdinalIgnoreCase);
                // With as many questions waiting as Home will hold, nothing more is looked at: a program noticed now
                // would be dropped, and never asked about (2026-11-30 review).
                bool room = s.GameGuesses.Count < MainViewModel.MaxGameGuesses;
                var (found, alive, unknown) = await Task.Run(() =>
                {
                    var snapshot = ProcessSnapshot.Take();
                    var pids = w.Scan(snapshot);
                    return (snapshot.Where(p => pids.Contains(p.Pid)).Select(p => (p.Pid, p.Name, Path: ProcessQuery.GetImagePath(p.Pid))).ToList(),
                        snapshot.Select(p => p.Pid).ToHashSet(),
                        pids.Count == 0 && room ? LooksLikeGame(roots, mine, decided, apps) : null);
                });
                // "Was X a game?", asked on Home later. Nothing is switched for it and nothing appears now.
                if (guess.Saw(unknown, Now) is { } looked) vm.OfferGame(looked);
                var games = found.ToDictionary(g => g.Pid, g => g.Name);
                vm.CurrentGamePids = games.Keys.ToList();
                LogGames(games);
                vm.NotePlaying(found.Where(g => g.Path is not null).Select(g => g.Path!).ToList());
                vm.SetPlaying(gaming ? found.Where(g => g.Path is not null).Select(g => (GameRules.DisplayName(g.Path!, vm.GameRoots), g.Path!)).ToList() : []);
                // Automatic switches never show or activate the window; only the tray tooltip changes.
                // "Pause for 1 hour": nothing starts or asks, and what runs meanwhile is left alone for good. The poll that
                // finds the pause over still counts: the games running then are the pause's games, also when it ran out
                // while VibeShift was closed or the PC asleep and nothing was looking.
                bool paused = vm.IsAutoPaused || pauseEndedPending;
                var action = tracker.Update(vm.CurrentGamePids, vm.Mode, Now, autoStart: s.AutoMode || ask, canSwitch: vm.CanVibeAct,
                    alive: alive, askOnly: ask, paused: paused);
                pauseEndedPending = false; // the tracker has them now
                // Auto mode on, a game running and nothing happening: Home says why, and the log does once.
                // (Not while paused: Home says "Paused until ..." then, which covers every game.)
                bool alone = !gaming && s.AutoMode && !paused && action == AutoAction.None && tracker.LeavingAlone(vm.CurrentGamePids);
                // By its process name when its path can't be read just now (anti-cheat): the line must not come and go.
                IReadOnlyList<string> spared = alone
                    ? found.Select(g => g.Path is { } path ? GameRules.DisplayName(path, vm.GameRoots) : g.Name).Distinct().ToList() : [];
                string sparedNames = string.Join(" and ", spared);
                // In the log once for the same games: one drops out of sight for a poll between its splash and its window.
                if (vm.SetGamesLeftAlone(spared) && sparedNames != loggedLeftAlone)
                {
                    loggedLeftAlone = sparedNames;
                    Log.Write($"Auto mode: leaving {sparedNames} alone until {(spared.Count == 1 ? "it closes" : "they close")}");
                }
                if (action == AutoAction.StartSoon)
                    AnnounceAutoStart(found.FirstOrDefault(g => g.Path is not null).Path, vm.CurrentGamePids);
                else if (action == AutoAction.Ask)
                    AskToStart(found.FirstOrDefault(g => g.Path is not null).Path);
                else if (action != AutoAction.None)
                    await vm.ToggleModeAsync(automatic: true);
                else if (gaming && reminder.Due(games.Count > 0, AcceptsNotifications(), gamingSince, Now))
                {
                    Log.Write("Reminded: still in gaming mode, no game for 2 hours");
                    tray?.Notify("Still in gaming mode", "No game has run for 2 hours. Click here, then Back to vibe coding to reopen your apps.");
                }
            }
            else
            {
                vm.SetGamesLeftAlone([]); // nothing is looking for games (Auto mode was just turned off)
                // Nothing to carry over once the choice is Off. (Not when it is only the game folders that aren't known yet.)
                if (watcher is not null) pauseEndedPending = false;
            }
        }
        catch (Exception ex)
        {
            Log.Write("Tick failed: " + ex.Message);
        }
        finally
        {
            ticking = false;
        }
    }

    /// <summary>
    /// The program in front, if it looks like a game nobody has named. GameGuess.Candidate decides; this hands it what
    /// only Windows can say: which program is in front, whether it fills its screen, its path, its graphics memory.
    /// </summary>
    private static string? LooksLikeGame(IReadOnlyList<string> roots, IReadOnlyList<string> myGames, IReadOnlyList<string> decided, IReadOnlySet<string> apps)
    {
        var (front, pid) = AppWindows.InFront();
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return GameGuess.Candidate(pid, Environment.ProcessId, pid != 0 && AppWindows.FillsScreen(front), ProcessQuery.GetImagePath,
            exe => GameGuess.CouldBeUnknownGame(exe, roots, myGames, decided, apps, windows), p => GpuMemory.ByProcess().GetValueOrDefault(p));
    }

    private int watcherBuild;

    private async void RebuildWatcher()
    {
        // Every settings save lands here, and discovery takes a moment: only the latest one may set the watcher, or
        // a slow first discovery overwrites a newer one (and with it a game just added, or a "Not a game").
        int build = ++watcherBuild;
        try
        {
            // Straight away with the folders already known, so My games and "Not a game" count from the next poll
            // rather than once discovery finishes.
            if (watcher is not null) watcher = NewWatcher(vm!.GameRoots);
            var roots = await Task.Run(GameLibraries.Discover);
            if (build != watcherBuild) return;
            vm!.GameRoots = roots;
            watcher = NewWatcher(roots);
        }
        catch (Exception ex)
        {
            Log.Write("Game watcher rebuild failed: " + ex.Message);
        }
    }

    private GameWatcher NewWatcher(IReadOnlyList<string> roots)
    {
        using var me = Process.GetCurrentProcess();
        return new GameWatcher(roots, vm!.Settings.MyGames.ToList(), ProcessQuery.GetImagePath, ProcessQuery.HasVisibleWindow, me.SessionId,
            vm.Settings.NotGames.ToList());
    }

    /// <summary>Sitting in the tray (e.g. while gaming), hand unused pages back to Windows.</summary>
    private static void TrimMemory()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        using var self = Process.GetCurrentProcess();
        SetProcessWorkingSetSize(self.Handle, -1, -1);
    }

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint min, nint max);

    /// <summary>Auto mode's countdown: "Gaming mode in 10 seconds", and a click keeps the apps open.</summary>
    private void AnnounceAutoStart(string? gamePath, IReadOnlyCollection<int> gamePids)
    {
        string name = gamePath is null ? "A game" : GameRules.DisplayName(gamePath, vm!.GameRoots);
        Log.Write($"Auto mode: {name} started, gaming mode in 10 seconds");
        tray?.Notify("Gaming mode in 10 seconds", $"{name} started. Click here to keep your apps open.", () =>
        {
            // Too late (clicked from the notification centre, or as the switch began): show Back to vibe coding.
            if (vm!.Mode == Mode.Gaming || vm.IsBusy)
            {
                ShowWindow();
                return;
            }
            // The games running now as well as those at the countdown's start: a launcher or splash exe in the game's
            // folder may have handed over to the real game since.
            tracker.CancelStart(gamePids.Concat(vm.CurrentGamePids).ToList());
            Log.Write($"Auto mode: kept apps open for {name}");
            tray?.Notify("Keeping your apps open", $"Auto mode leaves {name} alone until another game starts.");
        });
    }

    /// <summary>Games coming and going, so "why didn't it switch back?" has an answer in the log.</summary>
    private void LogGames(Dictionary<int, string> games)
    {
        foreach (var g in games.Where(g => !loggedGames.ContainsKey(g.Key))) Log.Write("Game running: " + g.Value);
        foreach (var g in loggedGames.Where(g => !games.ContainsKey(g.Key))) Log.Write("Game closed: " + g.Value);
        loggedGames = games;
    }

    /// <summary>No full-screen app, presentation or quiet hours right now (QUNS_ACCEPTS_NOTIFICATIONS).</summary>
    private static bool AcceptsNotifications() => SHQueryUserNotificationState(out int state) == 0 && state == 5;

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    private void ShowWindow()
    {
        if (window is null) return;
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        _ = vm?.RefreshAsync();
    }

    /// <summary>
    /// The tray's Quit. In gaming mode it asks first: quitting there left the apps closed with nothing to say so
    /// (2026-11-02), until VibeShift was started again and switched back.
    /// </summary>
    private async void QuitFromTray()
    {
        if (vm is null || quitAsked) return;
        quitAsked = true;
        try
        {
            // Out of the menu's click handler first. A modal loop inside it got the menu's Enter (keyboard, or UI Automation's
            // Invoke): the dialog's default button fired unseen and reopened the apps (2026-11-05 live test).
            await Dispatcher.Yield(DispatcherPriority.Background);
            while (!vm.CanVibeAct) await Task.Delay(200); // never quit mid-switch: half the apps closed, no session yet
            if (vm.Mode == Mode.Gaming)
            {
                await vm.RefreshAsync(); // so the dialog names what is closed right now, not what was closed at the start
                var dialog = new QuitDialog(vm.ReopenNames);
                dialog.ShowDialog();
                if (dialog.Choice == QuitChoice.Cancel) return;
                // The dialog doesn't stop the app. While it was open the game may have closed and the automatic switch
                // back run (or be running), or a hotkey switched: toggling blindly would then START gaming mode and
                // close every app just before quitting. So wait, and only switch back if still in gaming mode.
                while (!vm.CanVibeAct) await Task.Delay(200);
                if (dialog.Choice == QuitChoice.ReopenAndQuit && vm.Mode == Mode.Gaming)
                {
                    await vm.ToggleModeAsync(automatic: false);
                    if (vm.Mode == Mode.Gaming)
                    {
                        Log.Write("Quit cancelled: the switch back didn't finish");
                        ShowWindow();
                        return;
                    }
                }
                if (vm.Mode == Mode.Gaming) Log.Write("Quit in gaming mode: apps left closed");
            }
            Log.Write("Quit");
            Quit();
        }
        catch (Exception e)
        {
            Log.Write("Quit failed: " + e.Message);
        }
        finally
        {
            quitAsked = false;
        }
    }

    private void Quit()
    {
        quitting = true;
        window?.Close();
        Shutdown();
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>
    /// --screenshot: renders the window with the mockup's sample data to a 2x PNG and exits. Touches no processes.
    /// --icons file.json ({"cursor": "C:\...\Cursor.exe", "chatgpt": "shell:AppsFolder\..."}) draws those apps' real icons.
    /// </summary>
    private void Screenshot(string png, string theme, string demoMode, string page, bool bottom, double scroll, string? icons)
    {
        // A binding that finds nothing (a renamed property, a typo in a path) draws a gap and says so only here.
        // Collected while the page is built: any at all, and the render exits with code 3 and lists them beside the PNG.
        var bindingErrors = new BindingErrors();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        PresentationTraceSources.DataBindingSource.Listeners.Add(bindingErrors);
        File.Delete(png + ".errors.txt");
        ThemeManager.Apply(theme == "light" ? ThemeChoice.Light : ThemeChoice.Dark, highContrast: theme == "contrast");
        var demoVm = new MainViewModel(new JsonStore(Path.GetTempPath()), new Settings(), demo: true);
        // --demo coding | gaming | asked (gaming mode, with one app left open because it asked a question)
        //        | guess (vibe coding mode, with "Was X a game?" waiting on Home)
        demoVm.LoadDemo(demoMode is "gaming" or "asked" ? Mode.Gaming : Mode.Coding,
            icons is null ? null : System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(icons)),
            asked: demoMode == "asked", guess: demoMode == "guess");
        // --page quit: the dialog Quit shows in gaming mode
        Window w = page == "quit" ? new QuitDialog(["Claude", "Wallpaper Engine", "PowerToys"]) : new MainWindow(demoVm);
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -10000;
        w.Top = -10000;
        w.ShowInTaskbar = false;
        w.ShowActivated = false;
        w.Topmost = false;
        (w as MainWindow)?.ShowPage(page);
        w.ContentRendered += (_, _) =>
        {
            // The Settings page is taller than the window. --bottom: its end; --scroll 700: that far down.
            if ((bottom || scroll > 0) && w is MainWindow main)
            {
                if (bottom) main.SettingsScroll.ScrollToEnd();
                else main.SettingsScroll.ScrollToVerticalOffset(scroll);
                w.UpdateLayout();
            }
            var root = (FrameworkElement)w.Content;
            var bmp = new RenderTargetBitmap((int)(root.ActualWidth * 2), (int)(root.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
            bmp.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using (var file = File.Create(png)) encoder.Save(file);
            if (bindingErrors.Found.Count == 0)
            {
                Shutdown();
                return;
            }
            File.WriteAllLines(png + ".errors.txt", bindingErrors.Found);
            Shutdown(3);
        };
        w.Show();
    }

    /// <summary>What WPF's data binding complains about while a page is built, one line each.</summary>
    private sealed class BindingErrors : TraceListener
    {
        private string line = "";

        public List<string> Found { get; } = [];

        public override void Write(string? message) => line += message;

        public override void WriteLine(string? message)
        {
            Found.Add(line + message);
            line = "";
        }
    }
}
