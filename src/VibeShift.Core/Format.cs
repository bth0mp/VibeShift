using System.Globalization;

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
    /// Text as it is fit to show and to log: without the invisible characters a file name can carry (marks that turn
    /// the letters after them around, zero-width ones, control characters). Line breaks and tabs stay.
    /// </summary>
    public static string Plain(string text) =>
        string.Concat(text.Where(c => c is '\r' or '\n' or '\t' || char.GetUnicodeCategory(c) is not (UnicodeCategory.Format or UnicodeCategory.Control)));

    /// <summary>
    /// A program by its file name, for a list: "Rusty's Retirement". With its folder when that says more: "Game
    /// (Omori)", since every RPG Maker game is Game.exe and a full path gets cut off before the part that differs.
    /// </summary>
    public static string FileLabel(string path)
    {
        path = Plain(path);
        string name = Path.GetFileNameWithoutExtension(path);
        if (name.Length == 0) return path;
        string folder = Path.GetFileName(Path.GetDirectoryName(path) ?? "");
        return folder.Length == 0 || folder.Equals(name, StringComparison.OrdinalIgnoreCase) ? name : $"{name} ({folder})";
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

    /// <summary>"45 m", "2 h 5 m".</summary>
    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} m" : $"{Math.Max(0, t.Minutes)} m";
}
