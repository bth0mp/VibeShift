using System.Globalization;
using System.Text;

namespace VibeShift.Core;

public static class Format
{
    private const long GiB = 1L << 30;
    private const long MiB = 1L << 20;

    /// <summary>"640 MB" under 1 GiB, otherwise "1.1 GB".</summary>
    public static string Bytes(long bytes) =>
        bytes < GiB
            ? (bytes / MiB).ToString(CultureInfo.InvariantCulture) + " MB"
            : (bytes / (double)GiB).ToString("0.0", CultureInfo.InvariantCulture) + " GB";

    /// <summary>
    /// Text as it is fit to show and to log: without the characters nobody sees that a file or product name can carry
    /// (marks that turn the letters after them around, zero-width and "tag" characters, control characters, Unicode's
    /// own line breaks, private-use characters, half a surrogate pair). Ordinary line breaks and tabs stay.
    /// Looked at a whole character at a time: some of these lie past the basic plane, as two chars each.
    /// </summary>
    public static string Plain(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes()) // half a pair comes out of this as U+FFFD
        {
            if (rune.Value is '\r' or '\n' or '\t'
                || (rune.Value != 0xFFFD && Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Format or UnicodeCategory.Control
                    or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse)))
                plain.Append(rune.ToString());
        }
        return plain.ToString();
    }

    /// <summary>
    /// A name as it is fit to show: <see cref="Plain"/>, on one line, without space at the ends, and not endless.
    /// </summary>
    public static string OneLine(string text)
    {
        string line = string.Join(' ', Plain(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (line.Length <= 80) return line;
        return line[..(char.IsHighSurrogate(line[79]) ? 79 : 80)]; // never half of a two-char character
    }

    /// <summary>
    /// A program by its file name, for a list: "Rusty's Retirement". With its folder when that says more: "Game
    /// (Omori)", since every RPG Maker game is Game.exe and a full path gets cut off before the part that differs.
    /// </summary>
    public static string FileLabel(string path)
    {
        path = Plain(path); // the whole path, uncut: the name is its last part
        string name = Path.GetFileNameWithoutExtension(path);
        if (name.Length == 0) return OneLine(path);
        string folder = Path.GetFileName(Path.GetDirectoryName(path) ?? "");
        return OneLine(folder.Length == 0 || folder.Equals(name, StringComparison.OrdinalIgnoreCase) ? name : $"{name} ({folder})");
    }

    /// <summary>
    /// A build by its version and the commit it was made from: "1.10.1+07e86b4" from the assembly's informational
    /// version ("1.10.1+07e86b4b6a8d..."). A build of main between two releases carries the last release's number,
    /// so the number alone doesn't say which code wrote a log.
    /// </summary>
    public static string Build(string? informationalVersion)
    {
        if (informationalVersion is null) return "";
        int plus = informationalVersion.IndexOf('+');
        return plus < 0 ? informationalVersion : informationalVersion[..Math.Min(informationalVersion.Length, plus + 8)];
    }

    /// <summary>
    /// After apps were opened or closed one by one (the Vibe page, the tray's AI apps menu): "Opened Claude and
    /// Cursor.", "Closed Claude. Cursor is still open." By how it ended, for a screen reader.
    /// </summary>
    public static string AppsOutcome(bool open, IReadOnlyList<string> done, IReadOnlyList<string> notDone)
    {
        var said = new List<string>();
        if (done.Count > 0) said.Add($"{(open ? "Opened" : "Closed")} {Names(done)}.");
        if (notDone.Count > 0) said.Add(open ? $"Couldn't open {Names(notDone)}." : $"{Names(notDone)} {(notDone.Count == 1 ? "is" : "are")} still open.");
        return string.Join(" ", said);
    }

    /// <summary>"Claude", "Claude and Cursor", "Claude, ChatGPT and Cursor".</summary>
    private static string Names(IReadOnlyList<string> names) =>
        names.Count <= 1 ? string.Concat(names) : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];

    /// <summary>"45 m", "2 h 5 m".</summary>
    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} m" : $"{Math.Max(0, t.Minutes)} m";
}
