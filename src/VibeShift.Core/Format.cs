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
    /// A program by its file name, for a list: "Rusty's Retirement". With its folder when that says more: "Game
    /// (Omori)", since every RPG Maker game is Game.exe and a full path gets cut off before the part that differs.
    /// </summary>
    public static string FileLabel(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        if (name.Length == 0) return path;
        string folder = Path.GetFileName(Path.GetDirectoryName(path) ?? "");
        return folder.Length == 0 || folder.Equals(name, StringComparison.OrdinalIgnoreCase) ? name : $"{name} ({folder})";
    }

    /// <summary>"45 m", "2 h 5 m".</summary>
    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} m" : $"{Math.Max(0, t.Minutes)} m";
}
