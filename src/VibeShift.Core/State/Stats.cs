namespace VibeShift.Core.State;

/// <summary>One finished gaming session, for the Home page's "last 7 days" line.</summary>
public sealed record GamingRecord(DateTime StartedUtc, DateTime EndedUtc, long FreedBytes);

public static class Stats
{
    /// <summary>
    /// The welcome back after gaming: "1 h 12 m in gaming mode, playing Deadlock. Opened Claude, Cursor." The time is
    /// the time in gaming mode (a game may have run for a part of it); with no game seen, the time alone; under a
    /// minute, or for a session from another day (the PC was shut down in gaming mode), no time: "Played Deadlock.".
    /// What went wrong comes first: a notification is cut off at 255 characters, and that part must not be lost.
    /// </summary>
    public static string WelcomeBack(TimeSpan lasted, IReadOnlyList<string> played, IReadOnlyList<string> opened, IReadOnlyList<string> failed, bool servicesStillPaused)
    {
        var said = new List<string>();
        if (failed.Count > 0) said.Add("Couldn't open " + string.Join(", ", failed) + ".");
        if (servicesStillPaused) said.Add("Windows services are still paused: restart them in Settings.");
        if (lasted >= TimeSpan.FromMinutes(1) && lasted <= TimeSpan.FromHours(24))
            said.Add(Format.Duration(lasted) + " in gaming mode" + (played.Count > 0 ? ", playing " + string.Join(" and ", played) : "") + ".");
        else if (played.Count > 0)
            said.Add("Played " + string.Join(" and ", played) + "."); // no time to give, but the game is still worth a word
        if (opened.Count > 0) said.Add("Opened " + string.Join(", ", opened) + ".");
        else if (failed.Count == 0) said.Add("Your apps are ready.");
        return string.Join(" ", said);
    }

    /// <summary>"Last 7 days: 3 sessions · 4.2 GB freed · 5 h 10 m in gaming mode", or "" when there were none.</summary>
    public static string Week(IEnumerable<GamingRecord> records, DateTime nowUtc)
    {
        var week = records.Where(r => r.EndedUtc > nowUtc.AddDays(-7)).ToList();
        if (week.Count == 0) return "";
        var time = TimeSpan.FromTicks(week.Sum(r => Math.Max(0, (r.EndedUtc - r.StartedUtc).Ticks)));
        return $"Last 7 days: {week.Count} session{(week.Count == 1 ? "" : "s")} · {Format.Bytes(week.Sum(r => r.FreedBytes))} freed · {Format.Duration(time)} in gaming mode";
    }
}
