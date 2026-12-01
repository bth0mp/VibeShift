namespace VibeShift.Core.State;

/// <summary>Short rolling text log of switches and failures, for GitHub issue reports. No-op until Init.</summary>
public static class Log
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Gate = new();
    private static string? path;

    public static void Init(string dir)
    {
        Directory.CreateDirectory(dir);
        lock (Gate) path = Path.Combine(dir, "vibeshift.log");
    }

    public static void Write(string message)
    {
        lock (Gate)
        {
            if (path is null) return;
            try
            {
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                    File.Move(path, path + ".old", overwrite: true);
                // Plain: program names and paths end up here, and a name can carry marks that reorder its letters.
                // Later lines of one entry (an error's stack) are indented, so nothing inside a message can pass for
                // an entry of its own: only a real entry starts with the time.
                string text = Format.Plain(message).TrimEnd().ReplaceLineEndings(Environment.NewLine + "    ");
                // Invariant: by the region's own rules the colons become dots in some places and the year another
                // calendar's in others, and this is read by other people (and by BugReport's "since the last start").
                string time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
                File.AppendAllText(path, $"{time}  {text}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // logging must never take the app down
            }
        }
    }
}
