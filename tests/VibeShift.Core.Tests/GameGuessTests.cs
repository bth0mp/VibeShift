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

    [Fact]
    public void It_is_offered_after_a_minute_in_front_and_only_once()
    {
        var guess = new GameGuess();
        Assert.Null(guess.Saw(Hades, T));
        Assert.Null(guess.Saw(Hades, T.AddSeconds(59)));
        Assert.Equal(Hades, guess.Saw(Hades, T.AddSeconds(60)));
        Assert.Null(guess.Saw(Hades, T.AddSeconds(63)));
        Assert.Null(guess.Saw(null, T.AddSeconds(66)));
        Assert.Null(guess.Saw(Hades, T.AddSeconds(100)));
        Assert.Null(guess.Saw(Hades, T.AddSeconds(200))); // a second minute in front doesn't ask again
    }

    [Fact]
    public void Looking_away_starts_the_minute_again()
    {
        var guess = new GameGuess();
        guess.Saw(Hades, T);
        guess.Saw(null, T.AddSeconds(30)); // alt-tabbed out, or a loading screen that wasn't full screen
        Assert.Null(guess.Saw(Hades, T.AddSeconds(40)));
        Assert.Null(guess.Saw(Hades, T.AddSeconds(70))); // a minute since first seen, but only 30 seconds this time
        Assert.Equal(Hades, guess.Saw(Hades, T.AddSeconds(100)));
    }

    [Fact]
    public void Another_program_in_front_starts_its_own_minute()
    {
        var guess = new GameGuess();
        guess.Saw(Hades, T);
        Assert.Null(guess.Saw(@"D:\Games\Celeste\Celeste.exe", T.AddSeconds(59)));
        Assert.Null(guess.Saw(@"D:\Games\Celeste\Celeste.exe", T.AddSeconds(61)));
        Assert.Equal(@"D:\Games\Celeste\Celeste.exe", guess.Saw(@"D:\Games\Celeste\Celeste.exe", T.AddSeconds(119)));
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
