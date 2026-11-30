using VibeShift.Core.Catalog;
using VibeShift.Core.Games;
using VibeShift.Core.Processes;
using VibeShift.Core.State;

namespace VibeShift.Core.Switching;

/// <summary>
/// A catalog row that is running: its root processes, everything under them, their RAM, and the
/// processes that matched the row itself (Members can include other apps' processes it started).
/// </summary>
public sealed record Detected(CatalogEntry Entry, IReadOnlyList<ProcInfo> Roots, IReadOnlyList<ProcInfo> Members, long Bytes, IReadOnlyList<ProcInfo> Matched);

public sealed record CloseTarget(CatalogEntry Entry, IReadOnlyList<ProcInfo> Roots, IReadOnlyList<int> KillPids, IReadOnlyList<ProcInfo> ReopenRoots);

public sealed record GamingPlan(
    IReadOnlyList<CloseTarget> Close,
    bool ShutdownWsl,
    bool PoliteClose,
    IReadOnlyList<string> StopServices,
    long EstimatedBytes)
{
    /// <summary>Every row this switch closes, including Docker / WSL when only WSL is shut down.</summary>
    public IReadOnlyList<string> ClosedEntryIds { get; init; } = [];

    /// <summary>Roots to ask to close before force-closing: none on automatic switches, and never browsers.</summary>
    public IReadOnlyList<ProcInfo> PoliteCloseRoots { get; init; } = [];
}

/// <summary>An app not in any row that's using a lot of RAM or graphics memory: one exe, all its processes added up.</summary>
public sealed record Suggestion(string Path, long Bytes, int Processes, long GpuBytes = 0);

/// <summary>Every switching decision, as pure functions over a snapshot. The Switcher only carries them out.</summary>
public static class SwitchPlanner
{
    public static IReadOnlyList<Detected> Detect(
        IReadOnlyList<ProcInfo> all,
        IReadOnlyList<CatalogEntry> entries,
        Func<int, string?> imagePath,
        Func<int, string?> commandLine,
        Func<ProcInfo, bool> blocked)
    {
        var matched = entries.ToDictionary(e => e.Id, _ => new List<ProcInfo>());
        foreach (var p in all)
        {
            var e = AppCatalog.Match(p, entries, imagePath, commandLine);
            if (e is not null && !blocked(p)) matched[e.Id].Add(p);
        }
        var vm = WslVm(all);

        var result = new List<Detected>();
        foreach (var e in entries)
        {
            var procs = matched[e.Id];
            bool dockerWsl = e.Kind == EntryKind.DockerWsl;
            if (procs.Count == 0 && !(dockerWsl && vm.Count > 0)) continue;

            var roots = ProcessTree.Roots(all, procs);
            var members = roots.SelectMany(r => ProcessTree.Descendants(all, r.Pid))
                .Concat(dockerWsl ? vm : [])
                .DistinctBy(p => p.Pid)
                .ToList();
            result.Add(new Detected(e, roots, members, members.Sum(m => m.PrivateBytes), procs));
        }
        return result;
    }

    /// <summary>
    /// True when VibeShift shares a job object with an app it may close: it was started from that app's terminal
    /// (Claude Code, an AI app's shell). Closing the app ends the job and VibeShift with it, mid-switch. The parent
    /// chain can't tell, because the shell that started VibeShift has usually exited by then.
    /// </summary>
    public static bool SharesJobWithApp(IReadOnlyCollection<int> jobPids, int selfPid, IReadOnlyList<Detected> detected) =>
        detected.SelectMany(d => d.Matched).Any(p => p.Pid != selfPid && jobPids.Contains(p.Pid));

    /// <param name="spare">
    /// (process, root it was found under) -> true to keep that process and everything under it alive:
    /// the game, Windows' own processes, separate apps the target merely launched.
    /// </param>
    /// <param name="jobPids">The processes in VibeShift's own job (<see cref="ProcessQuery.MyJobPids"/>), if any.</param>
    public static GamingPlan PlanGaming(
        IReadOnlyList<ProcInfo> all,
        IReadOnlyList<Detected> detected,
        Settings s,
        bool automatic,
        int selfPid,
        Func<ProcInfo, ProcInfo, bool> spare,
        IReadOnlyCollection<int>? jobPids = null)
    {
        var selfChain = ProcessTree.Ancestors(all, selfPid);
        // Sharing a job with an app (started from its terminal, which has since exited, so the chain above is broken):
        // that job's processes, and whatever started them (the app holding the job), stay. Closing them would end the
        // job and VibeShift with it, mid-switch (2026-11-23 review). Empty when started from Explorer: no job.
        // Only what was there before VibeShift, though. What VibeShift starts itself (an app it reopened) joins the job
        // too, and counted as "an app sharing the job" it was closed once, reopened, and never closed again
        // (2026-11-25 review). By start time, not by parent: a launcher stub that has exited leaves no parent to follow.
        var inJob = (jobPids ?? []).ToHashSet();
        long selfStarted = all.FirstOrDefault(p => p.Pid == selfPid)?.CreateTime ?? long.MaxValue;
        var jobAndOwners = all.Where(p => p.Pid != selfPid && inJob.Contains(p.Pid) && p.CreateTime <= selfStarted)
            .SelectMany(p => ProcessTree.Ancestors(all, p.Pid)).ToHashSet();
        // An app whose row is off, or that's opened for gaming, survives even when a switched-on app started it.
        bool Closes(CatalogEntry e) => s.IsOn(e) && !s.GameApps.Contains(e.Id);
        var offRoots = detected.Where(d => !Closes(d.Entry)).SelectMany(d => d.Roots).Select(r => r.Pid).ToHashSet();
        var close = new List<CloseTarget>();
        foreach (var d in detected)
        {
            if (!Closes(d.Entry) || d.Roots.Count == 0) continue;
            // VibeShift runs inside this app (e.g. started from its terminal): closing part of it would leave
            // a broken app we couldn't reopen, so leave the whole app alone.
            if (d.Roots.Any(r => selfChain.Contains(r.Pid)) || d.Matched.Any(p => jobAndOwners.Contains(p.Pid))) continue;
            // Parents first: a supervisor that's already dead can't respawn the children killed after it.
            // The row's own processes are never spared (Docker Desktop's window under its backend isn't a separate app).
            // A game store it started (Steam from a steam:// link, often windowless in the tray) survives with
            // everything under it: closing one can take the running game down with it.
            var own = d.Matched.Select(m => m.Pid).ToHashSet();
            var kill = d.Roots
                .SelectMany(r => ProcessTree.Descendants(all, r.Pid,
                    node => offRoots.Contains(node.Pid)
                            || (!own.Contains(node.Pid) && (GameRules.IsGameLauncher(node.Name) || spare(node, r)))).Reverse())
                .Select(p => p.Pid)
                .Distinct()
                .ToList();
            // Reopen the launcher exe, even when it runs under one of its own helpers (Docker Desktop under its backend).
            close.Add(new CloseTarget(d.Entry, d.Roots, kill, LauncherRoots(all, d)));
        }

        var vm = WslVm(all);
        var dockerWsl = detected.FirstOrDefault(d => d.Entry.Kind == EntryKind.DockerWsl);
        bool shutdownWsl = dockerWsl is not null && Closes(dockerWsl.Entry) && vm.Count > 0;

        // Each process frees its RAM once, however many rows it belongs to.
        var byPid = new Dictionary<int, ProcInfo>();
        foreach (var p in all) byPid.TryAdd(p.Pid, p);
        var killed = close.SelectMany(t => t.KillPids).ToHashSet();
        long estimated = killed.Sum(pid => byPid[pid].PrivateBytes)
            + (shutdownWsl ? vm.Where(v => !killed.Contains(v.Pid)).Sum(v => v.PrivateBytes) : 0);

        var closedIds = close.Select(t => t.Entry.Id).ToList();
        if (shutdownWsl && !closedIds.Contains(dockerWsl!.Entry.Id)) closedIds.Add(dockerWsl.Entry.Id);

        // An automatic switch used to end everything at once, unsaved work included: nobody is there to answer, but
        // an app that asks can simply stay open (see Switcher.PoliteClose). With the setting off, it still does.
        bool ask = !automatic || s.KeepAppsThatAsk;
        return new GamingPlan(
            close,
            shutdownWsl,
            PoliteClose: ask,
            StopServices: s.ExtraBoost && !automatic ? s.BoostServices.ToList() : [],
            estimated)
        {
            ClosedEntryIds = closedIds,
            PoliteCloseRoots = ask ? close.Where(t => t.Entry.Graceful).SelectMany(t => t.Roots).ToList() : [],
        };
    }

    /// <summary>
    /// Every PID to kill, parents before children across all rows (an MCP server under VS Code dies after
    /// VS Code), so no supervisor outlives the children it could respawn. Ties keep each row's own order.
    /// </summary>
    /// <param name="leftOpenRoots">
    /// Roots that asked a question instead of closing. They stay, with everything under them whichever row it
    /// matched: an app missing its helpers, or its MCP servers, is a broken app.
    /// </param>
    public static IReadOnlyList<int> KillOrder(IReadOnlyList<ProcInfo> all, GamingPlan plan, IReadOnlyCollection<int>? leftOpenRoots = null)
    {
        var kept = (leftOpenRoots ?? []).SelectMany(root => ProcessTree.Descendants(all, root)).Select(p => p.Pid).ToHashSet();
        return plan.Close.SelectMany(t => t.KillPids).Distinct()
            .Where(pid => !kept.Contains(pid))
            .OrderBy(pid => ProcessTree.Ancestors(all, pid).Count)
            .ToList();
    }

    /// <summary>The rows with an app among <paramref name="leftOpenRoots"/>: what to tell the user was left open.</summary>
    public static IReadOnlyList<CatalogEntry> LeftOpen(GamingPlan plan, IReadOnlyCollection<int> leftOpenRoots) =>
        plan.Close.Where(t => t.Roots.Any(r => leftOpenRoots.Contains(r.Pid))).Select(t => t.Entry).ToList();

    /// <summary>
    /// "What's using RAM": the biggest apps that aren't already a row, grouped by exe so a browser's 20
    /// processes count as one. <paramref name="excluded"/> (process, exe path) drops things that must never be
    /// offered: Windows itself, VibeShift, games and their launchers, other users' processes.
    /// </summary>
    public static IReadOnlyList<Suggestion> SuggestApps(
        IReadOnlyList<ProcInfo> all,
        IReadOnlyList<Detected> detected,
        Func<int, string?> imagePath,
        Func<ProcInfo, string, bool> excluded,
        int max = 6,
        long minBytes = 100L << 20,
        IReadOnlyDictionary<int, long>? gpu = null)
    {
        var inRows = detected.SelectMany(d => d.Members).Select(p => p.Pid).ToHashSet();
        var byExe = new Dictionary<string, (string Path, long Bytes, int Count, long Gpu)>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in all)
        {
            if (inRows.Contains(p.Pid) || imagePath(p.Pid) is not { } path || excluded(p, path)) continue;
            var (_, bytes, count, held) = byExe.GetValueOrDefault(path, (path, 0L, 0, 0L));
            byExe[path] = (path, bytes + p.PrivateBytes, count + 1, held + (gpu?.GetValueOrDefault(p.Pid) ?? 0));
        }
        // Enough of either kind of memory gets an app listed (Wallpaper Engine: 75 MB of RAM, 650 MB of graphics
        // memory), and the two are added up to rank them: a game needs both.
        return byExe.Values
            .Where(v => v.Bytes >= minBytes || v.Gpu >= minBytes)
            .OrderByDescending(v => v.Bytes + v.Gpu)
            .Take(max)
            .Select(v => new Suggestion(v.Path, v.Bytes, v.Count, v.Gpu))
            .ToList();
    }

    /// <summary>
    /// Game apps to close on the way back: the ones this session opened, if the user asked for that. None of them:
    /// - while a game is still running. Whoever switches back mid-game still wants Discord, and a game app can be
    ///   what the game runs under (Steam, added as an app): closing it took the game with it (2026-11-30 review);
    /// - when the session began before this sign-in: after a restart, what is running is not what it opened.
    /// And never one that is no longer a game app (unticked during the session, it is the user's to close), or that is
    /// opened for coding too: it would be closed here and opened again a second later.
    /// </summary>
    /// <param name="signedInUtc">When this Windows sign-in began; null when that isn't known.</param>
    public static IReadOnlyList<string> GameAppsToClose(SessionState session, Settings s, bool gameRunning, DateTime? signedInUtc) =>
        !s.CloseGameAppsAfter || gameRunning || signedInUtc > session.StartedUtc ? []
            : session.OpenedForGame.Where(id => s.GameApps.Contains(id) && !s.VibeApps.Contains(id)).Distinct().ToList();

    /// <summary>
    /// Everything to open when switching back: what was closed for gaming (in closing order), then the user's
    /// vibe apps that aren't open yet and have a known launcher. Nothing already running is opened twice.
    /// </summary>
    public static IReadOnlyList<ClosedApp> PlanVibeLaunch(
        SessionState session,
        IReadOnlyList<Detected> runningNow,
        IReadOnlyCollection<string> vibeApps,
        IReadOnlyDictionary<string, ClosedApp> known)
    {
        var running = RunningById(runningNow);
        var plan = session.Closed.Where(c => !IsRunningAgain(c, running)).ToList();
        foreach (var id in vibeApps)
            if (!running.ContainsKey(id) && plan.All(c => c.EntryId != id) && known.TryGetValue(id, out var target))
                plan.Add(target);
        return plan;
    }

    private static Dictionary<string, Detected> RunningById(IReadOnlyList<Detected> runningNow) =>
        runningNow.Where(d => d.Roots.Count > 0).ToDictionary(d => d.Entry.Id);

    /// <summary>
    /// Is this closed app open again? A row with several launchers (Web browsers) is checked exe by exe: Edge being
    /// open says nothing about Chrome, which was closed under the same row.
    /// </summary>
    private static bool IsRunningAgain(ClosedApp c, Dictionary<string, Detected> running)
    {
        if (!running.TryGetValue(c.EntryId, out var d)) return false;
        if (d.Entry.Launchers is not { Length: > 1 } || c.ExePath is null) return true;
        var exe = Path.GetFileNameWithoutExtension(c.ExePath);
        return d.Matched.Any(m => m.Name.Equals(exe, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A browser with nothing of the user's to bring back. Either Windows started it in the background (Edge's startup
    /// boost) and it still has no window: the flag alone isn't enough, since that same process keeps it once it hosts
    /// the user's windows. Or a test or an agent is driving it (see <see cref="IsAutomated"/>).
    /// </summary>
    public static bool IsBackgroundOnly(string? commandLine, bool hasVisibleWindow) =>
        commandLine is not null && (IsAutomated(commandLine) || (!hasVisibleWindow && StartedInBackground(commandLine)));

    private static bool StartedInBackground(string commandLine) => commandLine.Contains("--no-startup-window", StringComparison.OrdinalIgnoreCase);

    // As whole arguments: "--headless" inside a profile folder's name says nothing.
    private static readonly System.Text.RegularExpressions.Regex AutomationFlag = new(
        @"\s--?(enable-automation|headless|marionette|juggler-pipe)(=|\s|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// A browser driven by a test or an agent (Playwright, Puppeteer, Selenium, a browser MCP server), headless or not.
    /// It isn't the user's browser: reopened by its exe after gaming, it came back as an empty Chromium window from the
    /// test cache, and that exe was remembered as how to open "Web browsers" (2026-11-25 review).
    /// </summary>
    public static bool IsAutomated(string? commandLine) => commandLine is not null && AutomationFlag.IsMatch(commandLine);

    /// <summary>
    /// Background-only browsers (see <see cref="IsBackgroundOnly"/>) and everything under them. Running, but with nothing
    /// of the user's to see, so they don't count as the browser being open again: after a restart, Edge's startup boost
    /// meant the Edge closed for gaming never came back (2026-11-23 review).
    /// </summary>
    public static IReadOnlySet<int> BackgroundOnlyTrees(
        IReadOnlyList<ProcInfo> all, IReadOnlyCollection<string> names, Func<int, string?> commandLine, Func<int, bool> hasVisibleWindow) =>
        // Windows are only looked up for the few processes with the flag: a browser is dozens of processes.
        all.Where(p => names.Contains(p.Name, StringComparer.OrdinalIgnoreCase) && commandLine(p.Pid) is { } cmd
                       && (IsAutomated(cmd) || (StartedInBackground(cmd) && !hasVisibleWindow(p.Pid))))
            .SelectMany(p => ProcessTree.Descendants(all, p.Pid))
            .Select(p => p.Pid)
            .ToHashSet();

    /// <summary>The processes to relaunch an app by: its launcher exes, topmost first (see CatalogEntry.Launchers).</summary>
    public static IReadOnlyList<ProcInfo> LauncherRoots(IReadOnlyList<ProcInfo> all, Detected d)
    {
        if (!d.Entry.Reopen) return [];
        var launchers = d.Entry.Launchers ?? d.Entry.ProcessNames.Take(1).ToArray();
        return ProcessTree.Roots(all, d.Matched.Where(m => launchers.Contains(m.Name, StringComparer.OrdinalIgnoreCase)).ToList());
    }

    /// <summary>What to reopen, in closing order, minus apps that are already running again.</summary>
    public static IReadOnlyList<ClosedApp> PlanReopen(SessionState session, IReadOnlyList<Detected> runningNow)
    {
        var running = RunningById(runningNow);
        return session.Closed.Where(c => !IsRunningAgain(c, running)).ToList();
    }

    /// <summary>
    /// A windowed program installed outside the target app's folder is a separate app the target merely
    /// launched (a browser opened from a link), not part of the target.
    /// </summary>
    public static bool IsSeparateApp(string? processPath, string? rootPath, bool hasVisibleWindow)
    {
        if (!hasVisibleWindow || processPath is null || rootPath is null) return false;
        var rootDir = Path.GetDirectoryName(rootPath);
        return rootDir is null || !processPath.StartsWith(rootDir.TrimEnd('\\') + @"\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The WSL VM process: "vmmemWSL", or plain "vmmem" on older Windows 10 WSL. Hyper-V VMs and Windows Sandbox
    /// are also "vmmem", so that name only counts when there's no vmmemWSL and WSL itself is running (wslhost).
    /// </summary>
    private static List<ProcInfo> WslVm(IReadOnlyList<ProcInfo> all)
    {
        var modern = all.Where(p => p.Name.Equals("vmmemWSL", StringComparison.OrdinalIgnoreCase)).ToList();
        if (modern.Count > 0 || !all.Any(p => p.Name.Equals("wslhost", StringComparison.OrdinalIgnoreCase))) return modern;
        return all.Where(p => p.Name.Equals("vmmem", StringComparison.OrdinalIgnoreCase)).ToList();
    }
}
