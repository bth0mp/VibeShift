using System.Text.RegularExpressions;
using VibeShift.Core.Games;
using VibeShift.Core.State;

namespace VibeShift.Core;

/// <summary>
/// What the bug report form on GitHub asks for, as one piece of text to paste: the build, the Windows version, the
/// mode, which automatic settings are on, which apps are set to close and to open for gaming, and the log since
/// VibeShift last started. Nothing is sent anywhere: it
/// goes to the clipboard when the user asks.
/// </summary>
public static class BugReport
{
    public const int MaxLogLines = 80;

    // A start as Log.Write and the App write it: the time at the very beginning of the line, then these words and
    // nothing else. Text inside a message can't be one (later lines of an entry are indented).
    // (Dots in the time too: logs from before the time was written the same way in every region.)
    private static readonly Regex Start = new(@"^\d{4}-\d{2}-\d{2} \d{2}[:.]\d{2}[:.]\d{2}  VibeShift \S+ started$", RegexOptions.CultureInvariant);

    // Anybody's user folder, on any drive or share, up to the next slash or to what ends a path in a message and
    // can't be in a folder's name anyway (a colon, a double quote) or hardly ever is (a comma, a semicolon, a square
    // bracket): a folder with nothing after it must not take the rest of the message with it. An apostrophe or a
    // round bracket does not end it: O'Brien and "John (Work)" are folder names.
    // Either slash: a command line or a tool's own message may write a path the other way round.
    private static readonly Regex UserFolder = new(@"(?:[A-Za-z]:|[\\/]{2}[^\\/]+)[\\/]Users[\\/][^\\/\]"",;:]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The cleaning every line of the report gets that can carry a path: see <see cref="Text"/>.</summary>
    public static Func<string, string> Scrubber(string userProfile, string userName)
    {
        // What may follow a folder's name where a path ends: a slash, or whatever a log line puts after a path.
        const string end = @"(?=[\\/\]\)""',;:\s]|\.(?:\s|$)|$)"; // a full stop too, when it ends a sentence and not a file name
        const RegexOptions anyCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        string profile = userProfile.TrimEnd('\\', '/');
        // The known folder, whole (not the start of a longer name next to it), with either slash.
        var known = profile.Length < 4 ? null
            : new Regex(string.Join(@"[\\/]", profile.Split('\\', '/').Select(Regex.Escape)) + end, anyCase);
        var nameAsFolder = userName.Length == 0 ? null : new Regex(@"([\\/])" + Regex.Escape(userName) + end, anyCase);
        return line =>
        {
            // What is known for certain first, each only where the name ends; then anything else shaped like a user
            // folder (another user's, a short NAME~1, one on a share), whole.
            if (known is not null) line = known.Replace(line, "%USERPROFILE%");
            if (nameAsFolder is not null) line = nameAsFolder.Replace(line, "$1%USERNAME%");
            return UserFolder.Replace(line, "%USERPROFILE%");
        };
    }

    /// <param name="userProfile">
    /// The user's own folder (C:\Users\name). It is in most paths in the log and holds their Windows user name, which
    /// has no business in a public issue: every mention becomes %USERPROFILE%, and so does anything shaped like a
    /// user folder, known or not.
    /// </param>
    /// <param name="userName">The name by itself, as a folder anywhere else (D:\name\Games), becomes %USERNAME%.</param>
    public static string Text(string build, string windows, Mode mode, Settings s, IEnumerable<string> logLines, string userProfile, string userName)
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
        int start = log.FindLastIndex(Start.IsMatch);
        if (start > 0) log = log.GetRange(start, log.Count - start);
        bool cut = log.Count > MaxLogLines;
        if (cut) log = log.GetRange(log.Count - MaxLogLines, MaxLogLines);

        var lines = new List<string>
        {
            $"VibeShift {build}", windows, mode == Mode.Gaming ? "In gaming mode" : "In vibe coding mode",
            "On: " + (on.Count > 0 ? string.Join(", ", on) : "none of the automatic settings"),
        };
        // Which rows were on: "it closed X and shouldn't have" (or the other way round) starts here. Names only, and
        // cleaned like the log: a name is a product name, which is whatever its author wrote.
        var clean = Scrubber(userProfile, userName);
        var entries = Switching.Switcher.Entries(s);
        var closes = entries.Where(e => s.IsOn(e) && !s.GameApps.Contains(e.Id)).Select(e => e.Name).ToList();
        var opens = entries.Where(e => s.GameApps.Contains(e.Id)).Select(e => e.Name).ToList();
        lines.Add(clean("Closes for gaming: " + (closes.Count > 0 ? string.Join(", ", closes) : "nothing")));
        if (opens.Count > 0) lines.Add(clean("Opens for gaming: " + string.Join(", ", opens)));
        lines.Add("Log, since VibeShift last started:");
        if (cut) lines.Add("(earlier lines left out)");
        lines.AddRange(log.Select(clean));
        return string.Join(Environment.NewLine, lines);
    }
}
