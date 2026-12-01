using VibeShift.Core.Games;
using VibeShift.Core.State;

namespace VibeShift.Core.Tests;

/// <summary>Settings, About, "Copy details for a bug report": what the report form asks for, in one paste.</summary>
public class BugReportTests
{
    private static readonly Settings AllOff = new() { ReturnWhenGameCloses = false };

    private static string[] Report(Settings? s = null, Mode mode = Mode.Coding, params string[] log) =>
        BugReport.Text("1.11.0+abc1234", "Windows 10.0.26100, 64-bit", mode, s ?? AllOff, log, @"C:\Users\Sam", "Sam").Split(Environment.NewLine);

    private static string[] LogOf(string[] report) => report.SkipWhile(l => !l.StartsWith("Log", StringComparison.Ordinal)).Skip(1).ToArray();

    [Fact]
    public void It_starts_with_the_build_the_Windows_version_and_the_mode()
    {
        Assert.Equal(["VibeShift 1.11.0+abc1234", "Windows 10.0.26100, 64-bit", "In vibe coding mode"], Report().Take(3));
        Assert.Equal("In gaming mode", Report(mode: Mode.Gaming)[2]);
    }

    [Fact] // by the names the report form's own list uses, so the two can be compared at a glance
    public void The_automatic_settings_that_are_on_are_named_as_the_report_form_names_them()
    {
        Assert.Contains("On: none of the automatic settings", Report());
        var on = new Settings { AutoMode = true, AskOnGameStart = true, ReturnWhenGameCloses = true, CloseGameAppsAfter = true, ExtraBoost = true, StartWithWindows = true };
        // Ask me only counts with Auto mode off: the app treats the pair that way too
        Assert.Contains("On: Auto mode, Switch back when my game closes, Close game apps when you're back, Extra boost, Start with Windows", Report(on));
        Assert.Contains("On: Ask me (when a game starts)", Report(new Settings { AskOnGameStart = true, ReturnWhenGameCloses = false }));
    }

    [Fact] // "VibeShift closed X and shouldn't have" (or didn't and should have) starts with which rows were on
    public void It_says_which_apps_are_set_to_close_and_which_to_open_for_gaming()
    {
        var s = new Settings();
        foreach (var e in VibeShift.Core.Catalog.AppCatalog.BuiltIn) s.Toggles[e.Id] = e.Id is "claude-desktop" or "cursor";
        s.CustomApps.Add(@"C:\Tools\Thing\thing.exe");
        s.GameApps.Add(@"custom:c:\tools\thing\thing.exe");
        var report = Report(s);
        Assert.Contains("Closes for gaming: Claude, Cursor", report);
        Assert.Contains("Opens for gaming: thing", report);

        foreach (var e in VibeShift.Core.Catalog.AppCatalog.BuiltIn) s.Toggles[e.Id] = false;
        s.GameApps.Clear();
        s.CustomApps.Clear();
        report = Report(s);
        Assert.Contains("Closes for gaming: nothing", report);
        Assert.DoesNotContain(report, l => l.StartsWith("Opens for gaming", StringComparison.Ordinal));
    }

    [Fact] // an app's name is its product name, which is whatever its author wrote: a path with the user's folder in it
           // is possible. The lines that name apps go through the same cleaning as the log's.
    public void Every_line_that_can_carry_a_path_is_cleaned_the_same_way()
    {
        var clean = BugReport.Scrubber(@"C:\Users\Sam", "Sam");
        Assert.Equal(@"Closes for gaming: Claude, %USERPROFILE%\Tools\My Tool, D:\%USERNAME%\x", clean(@"Closes for gaming: Claude, C:\Users\Sam\Tools\My Tool, D:\Sam\x"));
        Assert.Equal("Opens for gaming: Discord", clean("Opens for gaming: Discord"));
    }

    [Fact]
    public void The_log_is_given_from_the_last_start_on()
    {
        var report = Report(log:
        [
            "2026-11-29 10:00:00  VibeShift 1.10.1+07e86b4 started", "2026-11-29 10:05:00  Gaming mode (manual): closed [chatgpt]",
            "2026-11-30 09:00:00  VibeShift 1.11.0+abc1234 started", "2026-11-30 09:01:00  Switch failed: boom", "    at Somewhere()",
        ]);
        Assert.Equal(["2026-11-30 09:00:00  VibeShift 1.11.0+abc1234 started", "2026-11-30 09:01:00  Switch failed: boom", "    at Somewhere()"], LogOf(report));
    }

    [Fact]
    public void A_long_log_is_cut_to_its_last_lines_and_says_so()
    {
        var lines = new[] { "2026-11-30 09:00:00  VibeShift 1.11.0+abc1234 started" }.Concat(Enumerable.Range(1, 200).Select(i => $"line {i}")).ToArray();
        var log = LogOf(Report(log: lines));
        Assert.Equal(BugReport.MaxLogLines + 1, log.Length);
        Assert.Equal("(earlier lines left out)", log[0]);
        Assert.Equal("line 200", log[^1]);
    }

    [Fact]
    public void A_log_with_no_start_in_it_is_given_as_it_is() =>
        Assert.Equal(["a", "b"], LogOf(Report(log: ["a", "b"])));

    [Fact] // only a real entry counts as the start: the time at the very beginning of the line, then exactly those words.
           // Text inside a message (indented when it is a later line of an entry) must not cut the log short.
    public void Only_a_real_start_entry_counts_as_the_start()
    {
        string[] lines =
        [
            "2026-11-30 09:00:00  VibeShift 1.11.0+abc1234 started", "2026-11-30 09:01:00  Update failed: boom",
            "    2026-11-30 09:02:00  VibeShift 9.9.9 started", "2026-11-30 09:03:00  Game running: My  VibeShift clone started",
        ];
        Assert.Equal(lines, LogOf(Report(log: lines)));
    }

    [Fact] // not only the folder VibeShift was told about: any user folder, on any drive or share, and the name by itself
           // as a folder elsewhere. If the folder isn't known at all, its shape still gives it away.
    public void User_folders_are_taken_out_by_their_shape_too()
    {
        string[] lines = [@"closed [custom:d:\users\alex\x.exe]", @"\\nas\Users\Sam\tool.exe", @"Game running: D:\Sam\Games\x.exe", @"D:\Samurai\Sam.exe"];
        string[] expected = [@"closed [custom:%USERPROFILE%\x.exe]", @"%USERPROFILE%\tool.exe", @"Game running: D:\%USERNAME%\Games\x.exe", @"D:\Samurai\Sam.exe"];
        Assert.Equal(expected, LogOf(Report(log: lines)));
        var unknown = BugReport.Text("1", "w", Mode.Coding, AllOff, [@"Game running: C:\Users\Sam\Games\x.exe"], "", "").Split(Environment.NewLine);
        Assert.Equal(@"Game running: %USERPROFILE%\Games\x.exe", unknown[^1]);
    }

    [Fact] // a path written with forward slashes (a command line, a tool's own log line) is a path all the same
    public void Forward_slashes_are_paths_too()
    {
        string[] lines = ["node C:/Users/Sam/AppData/x.js", "d:/users/alex/y.exe", "D:/Sam/Games/z.exe", "//nas/Users/Sam/t.exe"];
        string[] expected = ["node %USERPROFILE%/AppData/x.js", "%USERPROFILE%/y.exe", "D:/%USERNAME%/Games/z.exe", "%USERPROFILE%/t.exe"];
        Assert.Equal(expected, LogOf(Report(log: lines)));
    }

    [Fact] // the name as the LAST folder of a path, with whatever comes after a path in a log line
    public void The_name_as_the_last_folder_of_a_path_goes_too()
    {
        string[] lines = [@"closed [custom:d:\sam]", @"opened ""D:\Sam"" and more", @"E:\Sam, then F:\Samuel\x", @"\\?\C:\Users\SAM~1\x.exe"];
        string[] expected = [@"closed [custom:d:\%USERNAME%]", @"opened ""D:\%USERNAME%"" and more", @"E:\%USERNAME%, then F:\Samuel\x", @"\\?\%USERPROFILE%\x.exe"];
        Assert.Equal(expected, LogOf(Report(log: lines)));
    }

    [Fact] // a profile that is not under \Users\ is known only by its path, and a folder that merely starts the same
           // way (Samuel next to Sam) is somebody else's: it must not come out as "%USERPROFILE%uel"
    public void A_profile_elsewhere_is_taken_out_whole_and_nothing_that_only_starts_like_it()
    {
        var report = BugReport.Text("1", "w", Mode.Coding, AllOff, [@"D:\Profiles\Sam\x.exe", @"d:/profiles/sam/y.exe", @"D:\Profiles\Samuel\z.exe"], @"D:\Profiles\Sam\", "Sam");
        Assert.Equal([@"%USERPROFILE%\x.exe", "%USERPROFILE%/y.exe", @"D:\Profiles\Samuel\z.exe"], LogOf(report.Split(Environment.NewLine)));
    }

    [Fact] // a user folder with no slash after it must not take the rest of the message with it (2026-11-30 review)
    public void A_user_folder_at_the_end_of_a_path_takes_nothing_else_with_it()
    {
        var log = LogOf(Report(log: [@"Couldn't read it: access denied on C:\Users\Bob: retrying D:\x", @"opened ""D:\Users\Alex"", then E:\y"]));
        Assert.Equal([@"Couldn't read it: access denied on %USERPROFILE%: retrying D:\x", @"opened ""%USERPROFILE%"", then E:\y"], log);
    }

    [Fact] // an apostrophe or a bracket can be part of a folder's name: O'Brien must not come out as "%USERPROFILE%'Brien"
    public void A_user_folder_with_an_apostrophe_or_a_bracket_in_its_name_goes_whole()
    {
        var log = LogOf(Report(log: [@"Game running: C:\Users\O'Brien\Games\x.exe", @"d:\users\John (Work)\y.exe"]));
        Assert.Equal([@"Game running: %USERPROFILE%\Games\x.exe", @"%USERPROFILE%\y.exe"], log);
        var own = BugReport.Text("1", "w", Mode.Coding, AllOff, [@"C:\Users\O'Brien\z.exe", @"E:\O'Brien\w.exe"], @"C:\Users\O'Brien", "O'Brien");
        Assert.Equal([@"%USERPROFILE%\z.exe", @"E:\%USERNAME%\w.exe"], LogOf(own.Split(Environment.NewLine)));
    }

    [Fact] // a path at the end of a sentence: the full stop after it is not part of a file name
    public void A_folder_at_the_end_of_a_sentence_is_taken_out_too()
    {
        var report = BugReport.Text("1", "w", Mode.Coding, AllOff, [@"Couldn't open D:\Profiles\Sam.", @"see E:\Sam. Then D:\Other\Sam.exe"], @"D:\Profiles\Sam", "Sam");
        Assert.Equal([@"Couldn't open %USERPROFILE%.", @"see E:\%USERNAME%. Then D:\Other\Sam.exe"], LogOf(report.Split(Environment.NewLine)));
    }

    [Fact] // logs written before the time was always written the same way: some regions put dots in it
    public void A_start_written_with_dots_in_the_time_still_counts()
    {
        string[] lines = ["2026-11-29 10.00.00  VibeShift 1.10.1 started", "old", "2026-11-30 09.00.00  VibeShift 1.11.0+abc1234 started", "new"];
        Assert.Equal(lines[2..], LogOf(Report(log: lines)));
    }

    [Fact] // the Windows user name is in most paths, and it is nobody's business in a public issue
    public void The_user_folder_is_left_out_of_every_path_whatever_its_case()
    {
        var log = LogOf(Report(log: [@"Game running: C:\Users\Sam\Games\x.exe", @"closed [custom:c:\users\sam\tools\thing.exe]", @"D:\Other\Sam.exe"]));
        Assert.Equal([@"Game running: %USERPROFILE%\Games\x.exe", @"closed [custom:%USERPROFILE%\tools\thing.exe]", @"D:\Other\Sam.exe"], log);
    }
}
