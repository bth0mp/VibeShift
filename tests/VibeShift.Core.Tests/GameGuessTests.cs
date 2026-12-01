using VibeShift.Core.Games;
using VibeShift.Core.Processes;

namespace VibeShift.Core.Tests;

/// <summary>"Was X a game?": a full-screen program Auto mode didn't know is offered, once, and never acted on.</summary>
public class GameGuessTests
{
    private static readonly string[] Roots = [@"D:\SteamLibrary\steamapps\common"];
    private static readonly HashSet<string> Apps = new(StringComparer.OrdinalIgnoreCase) { "chrome", "Code" };
    private const string Hades = @"D:\Games\Hades\Hades.exe";
    private static readonly DateTime T = new(2026, 11, 30, 20, 0, 0, DateTimeKind.Utc);

    private static bool Unknown(string exe, string[]? mine = null, string[]? not = null) =>
        GameGuess.CouldBeUnknownGame(exe, Roots, mine ?? [], not ?? [], Apps, @"C:\Windows");

    [Fact]
    public void A_program_nobody_has_named_could_be_a_game() => Assert.True(Unknown(Hades));

    [Theory]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Blender\blender.exe")] // in a library: decided already, either way
    [InlineData(@"C:\Windows\explorer.exe")] // the desktop covers the screen too
    [InlineData(@"C:\WINDOWS\System32\mstsc.exe")]
    [InlineData(@"C:\Windowsill\game.exe", true)] // a folder that only starts like Windows' is not Windows
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe")] // an app VibeShift has a row for
    [InlineData(@"C:\Program Files (x86)\Steam\steam.exe")] // a game store (Big Picture)
    public void What_VibeShift_already_knows_is_not_asked_about(string exe, bool expected = false) =>
        Assert.Equal(expected, Unknown(exe));

    [Fact]
    public void A_game_on_My_games_is_not_asked_about() => Assert.False(Unknown(Hades, mine: [Hades.ToUpperInvariant()]));

    [Fact]
    public void Nor_is_one_the_user_said_is_not_a_game() => Assert.False(Unknown(Hades, not: [Hades]));

    // A program that runs other people's programs is never the game itself. A yes to "Was python a game?" would put
    // python.exe on My games, and from then on every script, test run and MCP server would start gaming mode
    // (2026-11-30 review).
    [Theory]
    [InlineData(@"C:\Python312\python.exe")]
    [InlineData(@"C:\Python312\pythonw.exe")]
    [InlineData(@"C:\Program Files\Java\jdk-21\bin\javaw.exe")]
    [InlineData(@"C:\Program Files\nodejs\node.exe")]
    [InlineData(@"C:\Program Files\dotnet\dotnet.exe")]
    [InlineData(@"D:\Tools\Godot_v4.3-stable_win64.exe")]
    [InlineData(@"C:\Program Files\Unity\Hub\Editor\6000.0.1f1\Editor\Unity.exe")]
    [InlineData(@"D:\UE_5.4\Engine\Binaries\Win64\UnrealEditor.exe")]
    [InlineData(@"D:\Tools\love\love.exe")]
    public void A_program_that_runs_other_programs_is_not_asked_about(string exe) => Assert.False(Unknown(exe));

    // The whole question about the program in front, in one place and in order of cost. The app hands it the three
    // things only Windows can say (which program, does it fill its screen, how much graphics memory).
    private static int gpuReads;

    private static string? InFront(int pid = 7, bool fills = true, string? path = Hades, bool unknown = true, long gpuMB = 600) =>
        GameGuess.Candidate(pid, ownPid: 1, fills, _ => path, _ => unknown, _ => { gpuReads++; return gpuMB << 20; });

    [Fact]
    public void The_program_in_front_is_a_candidate_when_everything_holds() => Assert.Equal(Hades, InFront());

    [Fact]
    public void It_is_no_candidate_when_any_one_thing_does_not_hold()
    {
        Assert.Null(InFront(pid: 0)); // nothing is in front
        Assert.Null(InFront(pid: 1)); // VibeShift's own window
        Assert.Null(InFront(fills: false));
        Assert.Null(InFront(path: null)); // its path can't be read (it has just started, or anti-cheat holds it)
        Assert.Null(InFront(unknown: false));
        Assert.Null(InFront(gpuMB: 499));
        Assert.Equal(Hades, InFront(gpuMB: 500)); // the line itself counts
    }

    [Fact] // reading graphics memory is the one costly question: only for a program that got that far
    public void Graphics_memory_is_read_last_and_only_when_the_rest_holds()
    {
        gpuReads = 0;
        InFront(pid: 0); InFront(pid: 1); InFront(fills: false); InFront(path: null); InFront(unknown: false);
        Assert.Equal(0, gpuReads);
        InFront();
        Assert.Equal(1, gpuReads);
    }

    private const string Celeste = @"D:\Games\Celeste\Celeste.exe";

    // Looks every 3 seconds, as the app does, from one second to another. Gives back what was offered on the way.
    private static List<string> Look(GameGuess guess, string? exe, int from, int to) =>
        Enumerable.Range(0, (to - from) / 3 + 1).Select(i => guess.Saw(exe, T.AddSeconds(from + i * 3))).OfType<string>().ToList();

    [Fact]
    public void It_is_offered_after_a_minute_in_front_and_only_once()
    {
        var guess = new GameGuess();
        Assert.Empty(Look(guess, Hades, 0, 57));
        Assert.Equal([Hades], Look(guess, Hades, 60, 63));
        Assert.Empty(Look(guess, Hades, 66, 300)); // more minutes in front don't ask again
        Assert.Empty(Look(guess, null, 303, 306));
        Assert.Empty(Look(guess, Hades, 309, 500)); // nor does coming back to it
    }

    [Fact]
    public void Looking_away_starts_the_minute_again()
    {
        var guess = new GameGuess();
        Assert.Empty(Look(guess, Hades, 0, 27));
        Assert.Empty(Look(guess, null, 30, 36)); // alt-tabbed out, or a loading screen that wasn't full screen
        Assert.Empty(Look(guess, Hades, 39, 96)); // over a minute since first seen, but 57 seconds this time
        Assert.Equal([Hades], Look(guess, Hades, 99, 99));
    }

    [Fact]
    public void Another_program_in_front_starts_its_own_minute()
    {
        var guess = new GameGuess();
        Assert.Empty(Look(guess, Hades, 0, 57));
        Assert.Empty(Look(guess, Celeste, 60, 117));
        Assert.Equal([Celeste], Look(guess, Celeste, 120, 120));
    }

    [Fact] // the looking stops (back in vibe coding mode with Auto mode off, or the PC asleep) and starts again hours
           // later with the same program in front: 40 seconds in front then is not three hours in front now
    public void A_gap_in_the_looking_starts_the_minute_again()
    {
        var guess = new GameGuess();
        Assert.Empty(Look(guess, Hades, 0, 39));
        Assert.Empty(Look(guess, Hades, 3 * 3600, 3 * 3600 + 57));
        Assert.Equal([Hades], Look(guess, Hades, 3 * 3600 + 60, 3 * 3600 + 60));
    }

    // 1920x1080 screen. A window fills it when it covers all of it and has no title bar: a maximized window (which
    // reaches 8 px past the edges, and all the way down when the taskbar hides itself) still has one.
    [Theory]
    [InlineData(0, 0, 1920, 1080, false, true)] // borderless full screen
    [InlineData(-1, -1, 1921, 1081, false, true)] // a pixel over, as some games make it
    [InlineData(0, 0, 1920, 1040, false, false)] // stops at the taskbar
    [InlineData(100, 100, 1380, 820, false, false)] // an ordinary window
    [InlineData(-8, -8, 1928, 1088, true, false)] // maximized, taskbar hidden: covers it, but has a title bar
    [InlineData(1920, 0, 3840, 1080, false, false)] // on the screen next door
    public void A_window_fills_the_screen_when_it_covers_it_and_has_no_title_bar(int left, int top, int right, int bottom, bool titleBar, bool expected) =>
        Assert.Equal(expected, AppWindows.FillsScreen((left, top, right, bottom), (0, 0, 1920, 1080), titleBar));
}
