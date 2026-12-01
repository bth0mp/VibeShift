using VibeShift.Core.Games;
using VibeShift.Core.State;

namespace VibeShift.Core;

/// <summary>
/// What the bug report form on GitHub asks for, as one piece of text to paste: the build, the Windows version, the
/// mode, which automatic settings are on, and the log since VibeShift last started. Nothing is sent anywhere: it
/// goes to the clipboard when the user asks.
/// </summary>
public static class BugReport
{
    public const int MaxLogLines = 80;

    /// <param name="userProfile">
    /// The user's own folder (C:\Users\name). It is in most paths in the log and holds their Windows user name, which
    /// has no business in a public issue: every mention becomes %USERPROFILE%.
    /// </param>
    public static string Text(string build, string windows, Mode mode, Settings s, IEnumerable<string> logLines, string userProfile)
    {
        // By the names the report form's own list uses. Ask me only counts with Auto mode off, as in the app.
        var on = new List<string>();
        if (s.AutoMode) on.Add("Auto mode");
        else if (s.AskOnGameStart) on.Add("Ask me (when a game starts)");
        if (s.ReturnWhenGameCloses) on.Add("Switch back when my game closes");
        if (s.CloseGameAppsAfter) on.Add("Close game apps when you're back");
        if (s.ExtraBoost) on.Add("Extra boost");
        if (s.StartWithWindows) on.Add("Start with Windows");

        var log = logLines.ToList();
        int start = log.FindLastIndex(l => l.EndsWith(" started", StringComparison.Ordinal) && l.Contains("  VibeShift ", StringComparison.Ordinal));
        if (start > 0) log = log.GetRange(start, log.Count - start);
        bool cut = log.Count > MaxLogLines;
        if (cut) log = log.GetRange(log.Count - MaxLogLines, MaxLogLines);

        var lines = new List<string>
        {
            $"VibeShift {build}", windows, mode == Mode.Gaming ? "In gaming mode" : "In vibe coding mode",
            "On: " + (on.Count > 0 ? string.Join(", ", on) : "none of the automatic settings"),
            "Log, since VibeShift last started:",
        };
        if (cut) lines.Add("(earlier lines left out)");
        string profile = userProfile.TrimEnd('\\');
        lines.AddRange(profile.Length < 4 ? log : log.Select(l => l.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase)));
        return string.Join(Environment.NewLine, lines);
    }
}
