using System.Diagnostics;
using System.Text.RegularExpressions;
using VibeShift.Core.State;

namespace VibeShift.Core.Switching;

public static partial class ReopenTarget
{
    /// <summary>Windows' own explorer.exe. By full path: a bare name is searched for in the current folder first.</summary>
    public static readonly string Explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    [GeneratedRegex(@"^app-\d+(\.\d+)*$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionedFolder();

    /// <summary>
    /// Squirrel-installed apps (e.g. Claude's non-Store installer) run from a versioned app-x.y.z folder that
    /// an update on quit can delete; the same-named stub one folder up always survives, so reopen through it.
    /// </summary>
    public static string PreferStub(string exePath, Func<string, bool> exists)
    {
        var dir = Path.GetDirectoryName(exePath);
        var parent = dir is null ? null : Path.GetDirectoryName(dir);
        if (dir is null || parent is null || !VersionedFolder().IsMatch(Path.GetFileName(dir))) return exePath;
        var stub = Path.Combine(parent, Path.GetFileName(exePath));
        return exists(stub) ? stub : exePath;
    }

    [GeneratedRegex(@"^[A-Za-z0-9._-]+![A-Za-z0-9._-]+$")]
    private static partial Regex PackagedAppId();

    /// <summary>
    /// The name Windows' shell knows the app's icon by: a packaged app's Start menu entry (its exe path changes
    /// with every update), else its exe. Null when there is neither, and when the name isn't plainly one of the
    /// two: the shell reads other shapes its own way (a share it would sign in to, another shell folder), and
    /// both names can come from settings.json.
    /// </summary>
    public static string? IconName(ClosedApp app) =>
        app.Aumid is { } aumid ? PackagedAppId().IsMatch(aumid) ? @"shell:AppsFolder\" + aumid : null : LocalFile(app.ExePath);

    /// <summary>The path if it is a full path on a drive letter (C:\...), else null.</summary>
    public static string? LocalFile(string? path) =>
        path is { Length: > 3 } && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' ? path : null;

    /// <summary>
    /// Packaged (Store/MSIX) apps can't be started from their WindowsApps exe path, so they go through the
    /// shell by AppUserModelID. Everything else starts from its recorded exe; if VibeShift itself runs
    /// elevated, that also goes through the shell so the app doesn't inherit admin rights. The same when VibeShift
    /// runs inside a job, which a directly started app would inherit and end with.
    /// </summary>
    public static ProcessStartInfo ToStartInfo(ClosedApp app, bool elevated = false)
    {
        if (app.Aumid is { } aumid) return new ProcessStartInfo(Explorer, @"shell:AppsFolder\" + aumid);
        if (app.ExePath is not { } exe) throw new ArgumentException($"{app.Name} has nothing to reopen it with.", nameof(app));
        if (elevated) return new ProcessStartInfo(Explorer, $"\"{exe}\"");
        return new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) };
    }
}
