using VibeShift.Core.Games;
using VibeShift.Core.State;

namespace VibeShift.Core.Tests;

/// <summary>Settings, About, "Copy details for a bug report": what the report form asks for, in one paste.</summary>
public class BugReportTests
{
    private static readonly Settings AllOff = new() { ReturnWhenGameCloses = false };

    private static string[] Report(Settings? s = null, Mode mode = Mode.Coding, params string[] log) =>
        BugReport.Text("1.11.0+abc1234", "Windows 10.0.26100, 64-bit", mode, s ?? AllOff, log, @"C:\Users\Sam").Split(Environment.NewLine);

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

    [Fact] // the Windows user name is in most paths, and it is nobody's business in a public issue
    public void The_user_folder_is_left_out_of_every_path_whatever_its_case()
    {
        var log = LogOf(Report(log: [@"Game running: C:\Users\Sam\Games\x.exe", @"closed [custom:c:\users\sam\tools\thing.exe]", @"D:\Other\Sam.exe"]));
        Assert.Equal([@"Game running: %USERPROFILE%\Games\x.exe", @"closed [custom:%USERPROFILE%\tools\thing.exe]", @"D:\Other\Sam.exe"], log);
    }
}
