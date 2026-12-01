using VibeShift.Core.State;

namespace VibeShift.Core.Tests;

public sealed class StatsTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "vibeshift-test-" + Guid.NewGuid().ToString("N"));
    private readonly DateTime now = new(2026, 10, 28, 12, 0, 0, DateTimeKind.Utc);

    public StatsTests() => Directory.CreateDirectory(dir);

    public void Dispose() => Directory.Delete(dir, recursive: true);

    private const long GB = 1L << 30;

    [Fact]
    public void Week_sums_the_last_seven_days_only()
    {
        var records = new[]
        {
            new GamingRecord(now.AddDays(-1).AddHours(-2), now.AddDays(-1), 3 * GB),
            new GamingRecord(now.AddDays(-3).AddMinutes(-75), now.AddDays(-3), GB),
            new GamingRecord(now.AddDays(-9).AddHours(-5), now.AddDays(-9), 9 * GB), // older than a week
        };
        Assert.Equal("Last 7 days: 2 sessions · 4.0 GB freed · 3 h 15 m in gaming mode", Stats.Week(records, now));
    }

    // The welcome-back notification (and what a screen reader is told): what you played and for how long, then what opened.
    [Fact]
    public void Welcome_back_says_what_was_played_and_for_how_long()
    {
        // The time is the time in gaming mode, which is what is known: a game may have run for ten minutes of it.
        Assert.Equal("1 h 12 m in gaming mode, playing Deadlock. Opened Claude, Cursor.",
            Stats.WelcomeBack(TimeSpan.FromMinutes(72), ["Deadlock"], ["Claude", "Cursor"], [], servicesStillPaused: false));
        Assert.Equal("45 m in gaming mode, playing Deadlock and Hades. Your apps are ready.",
            Stats.WelcomeBack(TimeSpan.FromMinutes(45), ["Deadlock", "Hades"], [], [], false));
    }

    [Fact] // shut down in gaming mode at night, started the next day: nobody was gaming for 26 hours. What was played
           // is still worth saying (2026-11-30 review: it had gone out with the time).
    public void Welcome_back_leaves_the_time_out_for_a_session_from_another_day_but_not_the_game()
    {
        Assert.Equal("Played Deadlock. Opened Claude.", Stats.WelcomeBack(TimeSpan.FromHours(26), ["Deadlock"], ["Claude"], [], false));
        Assert.Equal("Played Deadlock and Hades. Your apps are ready.", Stats.WelcomeBack(TimeSpan.Zero, ["Deadlock", "Hades"], [], [], false));
        Assert.Equal("Opened Claude.", Stats.WelcomeBack(TimeSpan.Zero, [], ["Claude"], [], false));
    }

    [Fact] // no game was seen (one VibeShift can't recognise, or none at all): the time alone
    public void Welcome_back_gives_the_time_alone_when_no_game_was_seen() =>
        Assert.Equal("45 m in gaming mode. Opened Claude.", Stats.WelcomeBack(TimeSpan.FromMinutes(45), [], ["Claude"], [], false));

    [Fact] // there and straight back: "for 0 m" would be silly. Nor after a clock that went backwards.
    public void Welcome_back_leaves_the_time_out_under_a_minute()
    {
        Assert.Equal("Played Deadlock. Opened Claude.", Stats.WelcomeBack(TimeSpan.FromSeconds(40), ["Deadlock"], ["Claude"], [], false));
        Assert.Equal("Your apps are ready.", Stats.WelcomeBack(TimeSpan.FromMinutes(-5), [], [], [], false));
    }

    [Fact] // first, because a notification is cut off at 255 characters and this is the part that must not be lost
    public void Welcome_back_says_what_went_wrong_first()
    {
        Assert.Equal("Couldn't open Cursor. Windows services are still paused: restart them in Settings. 2 m in gaming mode, playing Deadlock. Opened Claude.",
            Stats.WelcomeBack(TimeSpan.FromMinutes(2), ["Deadlock"], ["Claude"], ["Cursor"], servicesStillPaused: true));
        Assert.Equal("Couldn't open Cursor.", Stats.WelcomeBack(TimeSpan.FromSeconds(40), [], [], ["Cursor"], false)); // not "Your apps are ready" then
    }

    [Fact]
    public void Week_is_empty_without_recent_sessions() =>
        Assert.Equal("", Stats.Week([new GamingRecord(now.AddDays(-20), now.AddDays(-20), GB)], now));

    [Fact]
    public void Week_says_session_for_one() =>
        Assert.StartsWith("Last 7 days: 1 session ·", Stats.Week([new GamingRecord(now.AddMinutes(-40), now, GB / 2)], now));

    [Theory]
    [InlineData(0, "0 m")]
    [InlineData(45, "45 m")]
    [InlineData(60, "1 h 0 m")]
    [InlineData(1565, "26 h 5 m")]
    public void Durations_read_in_hours_and_minutes(int minutes, string expected) =>
        Assert.Equal(expected, Format.Duration(TimeSpan.FromMinutes(minutes)));

    [Fact]
    public void Store_appends_records_and_drops_ones_older_than_90_days()
    {
        var store = new JsonStore(dir);
        Assert.Empty(store.LoadStats());
        store.AddStat(new GamingRecord(now.AddDays(-100), now.AddDays(-100), GB), now.AddDays(-100));
        store.AddStat(new GamingRecord(now.AddHours(-1), now, 2 * GB), now);
        var all = store.LoadStats();
        Assert.Equal(2 * GB, Assert.Single(all).FreedBytes);
    }

    [Fact]
    public void Corrupt_stats_file_starts_fresh()
    {
        File.WriteAllText(Path.Combine(dir, "stats.json"), "[{ \"Started");
        var store = new JsonStore(dir);
        Assert.Empty(store.LoadStats());
        store.AddStat(new GamingRecord(now.AddHours(-1), now, GB), now);
        Assert.Single(store.LoadStats());
    }
}
