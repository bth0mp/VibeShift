namespace VibeShift.Core.State;

/// <summary>One finished gaming session, for the Home page's "last 7 days" line.</summary>
public sealed record GamingRecord(DateTime StartedUtc, DateTime EndedUtc, long FreedBytes);

public static class Stats
{
    /// <summary>
    /// The welcome back after gaming: "You played Deadlock for 1 h 12 m. Opened Claude, Cursor." With no game seen,
    /// the time alone; under a minute, no time at all.
    /// </summary>
    public static string WelcomeBack(TimeSpan lasted, IReadOnlyList<string> played, IReadOnlyList<string> opened, IReadOnlyList<string> failed, bool servicesStillPaused)
    {
        string time = lasted < TimeSpan.FromMinutes(1) ? ""
            : played.Count > 0 ? $"You played {string.Join(" and ", played)} for {Format.Duration(lasted)}. "
            : $"Gaming mode lasted {Format.Duration(lasted)}. ";
        return time
            + (opened.Count > 0 ? "Opened " + string.Join(", ", opened) + "." : "Your apps are ready.")
            + (failed.Count > 0 ? " Couldn't open " + string.Join(", ", failed) + "." : "")
            + (servicesStillPaused ? " Windows services are still paused: restart them in Settings." : "");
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
