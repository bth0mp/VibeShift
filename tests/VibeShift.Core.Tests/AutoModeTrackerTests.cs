using VibeShift.Core.Games;

namespace VibeShift.Core.Tests;

public class AutoModeTrackerTests
{
    private static readonly int[] None = [];
    private readonly DateTime t0 = DateTime.UtcNow;
    private readonly AutoModeTracker T = new(TimeSpan.FromSeconds(10));

    [Fact]
    public void Game_start_switches_to_gaming() => Assert.Equal(AutoAction.StartGaming, T.Update(new[] { 7 }, Mode.Coding, t0));

    [Fact]
    public void Switches_back_only_after_ten_quiet_seconds()
    {
        T.Update(new[] { 7 }, Mode.Coding, t0);
        Assert.Equal(AutoAction.None, T.Update(None, Mode.Gaming, t0.AddSeconds(1)));
        Assert.Equal(AutoAction.None, T.Update(None, Mode.Gaming, t0.AddSeconds(10)));
        Assert.Equal(AutoAction.BackToCoding, T.Update(None, Mode.Gaming, t0.AddSeconds(11)));
    }

    private readonly AutoModeTracker C = new(TimeSpan.FromSeconds(10), startDelay: TimeSpan.FromSeconds(10));

    [Fact] // Auto mode says "Gaming mode in 10 seconds" first, so a click can keep the apps open
    public void Auto_start_counts_down_then_switches()
    {
        Assert.Equal(AutoAction.StartSoon, C.Update(new[] { 7 }, Mode.Coding, t0));
        Assert.Equal(AutoAction.None, C.Update(new[] { 7 }, Mode.Coding, t0.AddSeconds(3)));
        Assert.Equal(AutoAction.StartGaming, C.Update(new[] { 7 }, Mode.Coding, t0.AddSeconds(10)));
    }

    [Fact]
    public void Cancelled_countdown_leaves_that_game_alone_until_a_new_one()
    {
        C.Update(new[] { 7 }, Mode.Coding, t0);
        C.CancelStart(new[] { 7 });
        Assert.Equal(AutoAction.None, C.Update(new[] { 7 }, Mode.Coding, t0.AddSeconds(20)));
        Assert.Equal(AutoAction.StartSoon, C.Update(new[] { 7, 9 }, Mode.Coding, t0.AddSeconds(23)));
    }

    [Fact] // between its splash and its main window a game has no window for a tick: "keep my apps open" must outlast that
    public void Kept_open_game_stays_left_alone_while_its_process_lives()
    {
        C.Update(new[] { 7 }, Mode.Coding, t0, alive: new[] { 7 });
        C.CancelStart(new[] { 7 });
        Assert.Equal(AutoAction.None, C.Update(None, Mode.Coding, t0.AddSeconds(3), alive: new[] { 7 }));       // no window
        Assert.Equal(AutoAction.None, C.Update(new[] { 7 }, Mode.Coding, t0.AddSeconds(6), alive: new[] { 7 })); // window back
        Assert.Equal(AutoAction.None, C.Update(None, Mode.Coding, t0.AddSeconds(9), alive: None));               // it exited
        Assert.Equal(AutoAction.StartSoon, C.Update(new[] { 7 }, Mode.Coding, t0.AddSeconds(12), alive: new[] { 7 }));
    }

    [Fact] // "Ask me": one notification per game start, and never a switch nobody clicked
    public void Ask_mode_asks_once_per_game_start_and_never_switches_by_itself()
    {
        Assert.Equal(AutoAction.Ask, C.Update(new[] { 7 }, Mode.Coding, t0, askOnly: true));
        Assert.Equal(AutoAction.None, C.Update(new[] { 7 }, Mode.Coding, t0.AddSeconds(30), askOnly: true));
        Assert.Equal(AutoAction.None, C.Update(None, Mode.Coding, t0.AddSeconds(40), askOnly: true));
        Assert.Equal(AutoAction.Ask, C.Update(new[] { 8 }, Mode.Coding, t0.AddSeconds(50), askOnly: true));
        Assert.Equal(AutoAction.Ask, T.Update(new[] { 9 }, Mode.Coding, t0, askOnly: true)); // also with no countdown configured
    }

    [Fact] // 2026-11-23 review: Ask me's question started the countdown clock, so switching to Automatic while that game
    // ran closed every app at once, with no "Gaming mode in 10 seconds" to click
    public void Turning_on_Auto_mode_after_Ask_me_still_counts_down()
    {
        Assert.Equal(AutoAction.Ask, C.Update(new[] { 7 }, Mode.Coding, t0, askOnly: true));
        Assert.Equal(AutoAction.StartSoon, C.Update(new[] { 7 }, Mode.Coding, t0.AddMinutes(5)));
        Assert.Equal(AutoAction.None, C.Update(new[] { 7 }, Mode.Coding, t0.AddMinutes(5).AddSeconds(3)));
        Assert.Equal(AutoAction.StartGaming, C.Update(new[] { 7 }, Mode.Coding, t0.AddMinutes(5).AddSeconds(10)));
    }

    [Fact] // ...and the other way: Auto mode counting down, then Ask me, still asks once
    public void Turning_on_Ask_me_during_the_countdown_asks()
    {
        Assert.Equal(AutoAction.StartSoon, C.Update(new[] { 7 }, Mode.Coding, t0));
        Assert.Equal(AutoAction.Ask, C.Update(new[] { 7 }, Mode.Coding, t0.AddSeconds(3), askOnly: true));
        Assert.Equal(AutoAction.None, C.Update(new[] { 7 }, Mode.Coding, t0.AddSeconds(30), askOnly: true));
    }

    // Home says so. Without it, Auto mode on, a game running and every app still open looks like a fault.
    [Fact]
    public void A_game_switched_back_from_by_hand_is_being_left_alone_until_it_closes()
    {
        Assert.False(C.LeavingAlone(new[] { 7 })); // nothing decided about it yet: the countdown would start
        C.ManualSwitch(Mode.Coding, new[] { 7 }); // back to vibe coding by hand, mid-game
        Assert.True(C.LeavingAlone(new[] { 7 }));
        Assert.False(C.LeavingAlone(new[] { 7, 8 })); // a second game is new: Auto mode will act on that one
        Assert.False(C.LeavingAlone(None)); // no game, nothing to leave alone
        C.Update(None, Mode.Coding, t0, alive: None); // the game has closed
        Assert.False(C.LeavingAlone(new[] { 7 })); // a process with that number now would be a new game
    }

    [Fact]
    public void A_game_whose_countdown_was_cancelled_is_being_left_alone()
    {
        C.Update(new[] { 7 }, Mode.Coding, t0);
        C.CancelStart(new[] { 7 });
        Assert.True(C.LeavingAlone(new[] { 7 }));
    }

    [Fact] // answered "no" by switching back by hand: that game isn't asked about again
    public void Ask_mode_does_not_ask_again_about_a_game_switched_back_from()
    {
        C.Update(new[] { 7 }, Mode.Coding, t0, askOnly: true);
        C.ManualSwitch(Mode.Gaming, new[] { 7 }, returnWhenGameCloses: false);
        C.ManualSwitch(Mode.Coding, new[] { 7 });
        Assert.Equal(AutoAction.None, C.Update(new[] { 7 }, Mode.Coding, t0.AddSeconds(60), askOnly: true));
    }

    [Fact] // 2026-11-25 review: "asked" outlived the gaming session it led to. A game already running at the first poll
           // back in vibe coding mode (started while the switch back reopened the apps) was never asked about.
    public void Ask_me_asks_again_after_the_gaming_session_it_started()
    {
        Assert.Equal(AutoAction.Ask, T.Update(new[] { 7 }, Mode.Coding, t0, askOnly: true));
        T.ManualSwitch(Mode.Gaming, new[] { 7 }, returnWhenGameCloses: true); // the notification was clicked
        T.Update(new[] { 7 }, Mode.Gaming, t0.AddSeconds(3));
        Assert.Equal(AutoAction.BackToCoding, T.Update(None, Mode.Gaming, t0.AddSeconds(20)));
        Assert.Equal(AutoAction.Ask, T.Update(new[] { 8 }, Mode.Coding, t0.AddSeconds(30), askOnly: true));
    }

    // "Pause for 1 hour": for an evening when the apps should stay open whatever starts. Nothing starts gaming mode
    // while it lasts, and a game that started during it is left alone afterwards too: nobody wants their apps closed
    // an hour into a game because a timer ran out.
    [Fact]
    public void Paused_a_game_starting_does_nothing_and_is_left_alone_after_the_pause()
    {
        Assert.Equal(AutoAction.None, C.Update(new[] { 7 }, Mode.Coding, t0, paused: true));
        Assert.Equal(AutoAction.None, C.Update(new[] { 7 }, Mode.Coding, t0.AddSeconds(30), paused: true)); // no countdown ran out meanwhile
        Assert.Equal(AutoAction.None, C.Update(new[] { 7 }, Mode.Coding, t0.AddSeconds(3600))); // the pause is over, the game still runs
        Assert.True(C.LeavingAlone(new[] { 7 }));
        Assert.Equal(AutoAction.StartSoon, C.Update(new[] { 7, 8 }, Mode.Coding, t0.AddSeconds(3603))); // a game started after it counts
    }

    [Fact]
    public void A_pause_ends_a_countdown_that_was_running()
    {
        Assert.Equal(AutoAction.StartSoon, C.Update(new[] { 7 }, Mode.Coding, t0));
        Assert.Equal(AutoAction.None, C.Update(new[] { 7 }, Mode.Coding, t0.AddSeconds(5), paused: true));
        Assert.Equal(AutoAction.None, C.Update(new[] { 7 }, Mode.Coding, t0.AddSeconds(15))); // not StartGaming: ten seconds have passed, but it was called off
    }

    [Fact]
    public void Paused_Ask_me_does_not_ask_and_does_not_ask_afterwards_about_that_game()
    {
        Assert.Equal(AutoAction.None, C.Update(new[] { 7 }, Mode.Coding, t0, askOnly: true, paused: true));
        Assert.Equal(AutoAction.None, C.Update(new[] { 7 }, Mode.Coding, t0.AddSeconds(3600), askOnly: true));
        Assert.Equal(AutoAction.Ask, C.Update(new[] { 7, 8 }, Mode.Coding, t0.AddSeconds(3603), askOnly: true));
    }

    [Fact] // the pause is a time on the wall clock. Set while the clock was a day ahead, it would last a day once the
           // clock is put right: no pause is longer than the hour it was asked for, so such a time counts as over.
    public void A_pause_lasts_until_its_time_and_never_longer_than_the_hour_asked_for()
    {
        Assert.False(AutoPause.Active(null, t0));
        Assert.True(AutoPause.Active(t0.AddMinutes(59), t0));
        Assert.True(AutoPause.Active(t0.AddSeconds(1), t0));
        Assert.False(AutoPause.Active(t0, t0)); // the time itself is the end
        Assert.False(AutoPause.Active(t0.AddMinutes(-5), t0));
        Assert.False(AutoPause.Active(t0.AddHours(25), t0)); // the clock was wrong when it was set
    }

    [Fact] // a pause is about starting. Gaming mode that is already on still ends when its game closes.
    public void A_pause_does_not_hold_up_the_switch_back()
    {
        T.Update(new[] { 7 }, Mode.Coding, t0); // Auto mode switched (no countdown on this tracker)
        T.Update(new[] { 7 }, Mode.Gaming, t0.AddSeconds(3), paused: true);
        Assert.Equal(AutoAction.BackToCoding, T.Update(None, Mode.Gaming, t0.AddSeconds(20), paused: true));
    }

    [Fact] // 2026-11 audit: the setting was only read when a switch happened, so changing it mid-session did nothing
    public void Return_setting_changed_mid_session_applies_at_once()
    {
        T.ManualSwitch(Mode.Gaming, None, returnWhenGameCloses: false);
        T.Update(new[] { 7 }, Mode.Gaming, t0);
        T.SetReturnWhenGameCloses(true);
        Assert.Equal(AutoAction.None, T.Update(new[] { 7 }, Mode.Gaming, t0.AddSeconds(3)));
        Assert.Equal(AutoAction.BackToCoding, T.Update(None, Mode.Gaming, t0.AddSeconds(14)));

        T.ManualSwitch(Mode.Gaming, None, returnWhenGameCloses: true);
        T.Update(new[] { 8 }, Mode.Gaming, t0.AddMinutes(1));
        T.SetReturnWhenGameCloses(false);
        Assert.Equal(AutoAction.None, T.Update(None, Mode.Gaming, t0.AddMinutes(5)));
    }

    [Fact] // shut down while in gaming mode: at the next sign-in the game is certainly gone, so switch back
    public void Resumed_manual_session_from_before_a_sign_out_switches_back()
    {
        T.Resume(automatic: false, returnWhenGameCloses: true, t0, signedOutSince: true);
        Assert.Equal(AutoAction.None, T.Update(None, Mode.Gaming, t0.AddSeconds(5)));
        Assert.Equal(AutoAction.BackToCoding, T.Update(None, Mode.Gaming, t0.AddSeconds(11)));
    }

    [Fact] // ...but not when the user turned "switch back when my game closes" off: they switch by hand
    public void Resumed_manual_session_from_before_a_sign_out_stays_without_the_return_setting()
    {
        T.Resume(automatic: false, returnWhenGameCloses: false, t0, signedOutSince: true);
        Assert.Equal(AutoAction.None, T.Update(None, Mode.Gaming, t0.AddMinutes(5)));
    }

    [Fact] // a splash or launcher that closes before the countdown ends starts nothing; the real game counts afresh
    public void Countdown_starts_over_when_the_game_is_gone_before_it_ends()
    {
        C.Update(new[] { 7 }, Mode.Coding, t0);
        Assert.Equal(AutoAction.None, C.Update(None, Mode.Coding, t0.AddSeconds(4)));
        Assert.Equal(AutoAction.StartSoon, C.Update(new[] { 8 }, Mode.Coding, t0.AddSeconds(6)));
        Assert.Equal(AutoAction.None, C.Update(new[] { 8 }, Mode.Coding, t0.AddSeconds(12)));
        Assert.Equal(AutoAction.StartGaming, C.Update(new[] { 8 }, Mode.Coding, t0.AddSeconds(16)));
    }

    [Fact]
    public void Countdown_that_ran_out_while_busy_switches_once_it_can()
    {
        C.Update(new[] { 7 }, Mode.Coding, t0);
        Assert.Equal(AutoAction.None, C.Update(new[] { 7 }, Mode.Coding, t0.AddSeconds(12), canSwitch: false));
        Assert.Equal(AutoAction.StartGaming, C.Update(new[] { 7 }, Mode.Coding, t0.AddSeconds(15)));
    }

    [Fact] // audit A1: the game closed while the Vibe page was opening an app; the switch back must wait, not vanish
    public void Switch_back_waits_while_VibeShift_is_busy()
    {
        T.Update(new[] { 7 }, Mode.Coding, t0);
        Assert.Equal(AutoAction.None, T.Update(None, Mode.Gaming, t0.AddSeconds(11), canSwitch: false));
        Assert.Equal(AutoAction.None, T.Update(None, Mode.Gaming, t0.AddSeconds(15), canSwitch: false));
        Assert.Equal(AutoAction.BackToCoding, T.Update(None, Mode.Gaming, t0.AddSeconds(18)));
        Assert.Equal(AutoAction.None, T.Update(new[] { 9 }, Mode.Coding, t0.AddSeconds(30), canSwitch: false)); // start waits too
        Assert.Equal(AutoAction.StartGaming, T.Update(new[] { 9 }, Mode.Coding, t0.AddSeconds(33)));
    }

    [Fact]
    public void Game_relaunch_within_delay_keeps_gaming()
    {
        T.Update(new[] { 7 }, Mode.Coding, t0);
        Assert.Equal(AutoAction.None, T.Update(None, Mode.Gaming, t0.AddSeconds(1)));
        Assert.Equal(AutoAction.None, T.Update(new[] { 8 }, Mode.Gaming, t0.AddSeconds(5)));
        Assert.Equal(AutoAction.None, T.Update(None, Mode.Gaming, t0.AddSeconds(6)));
        Assert.Equal(AutoAction.None, T.Update(None, Mode.Gaming, t0.AddSeconds(15)));
        Assert.Equal(AutoAction.BackToCoding, T.Update(None, Mode.Gaming, t0.AddSeconds(16)));
    }

    [Fact]
    public void Manual_back_suppresses_running_game_until_a_new_one()
    {
        T.Update(new[] { 7 }, Mode.Coding, t0);
        T.ManualSwitch(Mode.Coding, new[] { 7 });
        Assert.Equal(AutoAction.None, T.Update(new[] { 7 }, Mode.Coding, t0.AddSeconds(3)));
        Assert.Equal(AutoAction.StartGaming, T.Update(new[] { 7, 9 }, Mode.Coding, t0.AddSeconds(6)));
    }

    [Fact] // 1.4: a session started by hand, resumed after a restart, waits to see a game before switching back
    public void Resumed_manual_session_waits_for_a_game_before_switching_back()
    {
        T.Resume(automatic: false, returnWhenGameCloses: true, t0);
        Assert.Equal(AutoAction.None, T.Update(None, Mode.Gaming, t0.AddMinutes(5)));   // no game yet: stay in gaming mode
        Assert.Equal(AutoAction.None, T.Update(new[] { 7 }, Mode.Gaming, t0.AddMinutes(6)));
        Assert.Equal(AutoAction.BackToCoding, T.Update(None, Mode.Gaming, t0.AddMinutes(6).AddSeconds(11)));
    }

    [Fact] // 1.4: with "switch back when my game closes" off, a resumed manual session never switches back by itself
    public void Resumed_manual_session_without_return_setting_stays() =>
        Assert.Equal(AutoAction.None, ResumedThenQuiet(automatic: false, returnWhenGameCloses: false));

    private AutoAction ResumedThenQuiet(bool automatic, bool returnWhenGameCloses)
    {
        T.Resume(automatic, returnWhenGameCloses, t0);
        T.Update(new[] { 7 }, Mode.Gaming, t0.AddSeconds(1));
        return T.Update(None, Mode.Gaming, t0.AddSeconds(30));
    }

    [Fact] // M5: after a crash mid auto-session, Auto mode still switches back by itself
    public void Resumed_auto_session_switches_back_after_quiet_delay()
    {
        T.Resume(automatic: true, returnWhenGameCloses: false, t0);
        Assert.Equal(AutoAction.None, T.Update(None, Mode.Gaming, t0.AddSeconds(5)));
        Assert.Equal(AutoAction.BackToCoding, T.Update(None, Mode.Gaming, t0.AddSeconds(11)));
    }

    [Fact] // 1.2: "Switch back when my game closes" also works after clicking Start gaming yourself
    public void Manual_gaming_returns_after_the_game_closes_when_enabled()
    {
        T.ManualSwitch(Mode.Gaming, None, returnWhenGameCloses: true);
        Assert.Equal(AutoAction.None, T.Update(new[] { 7 }, Mode.Gaming, t0));
        Assert.Equal(AutoAction.None, T.Update(None, Mode.Gaming, t0.AddSeconds(10)));
        Assert.Equal(AutoAction.BackToCoding, T.Update(None, Mode.Gaming, t0.AddSeconds(11)));
    }

    [Fact] // 1.2: with no game ever seen there's nothing to wait for, so it never switches back by itself
    public void Manual_gaming_without_a_game_never_returns()
    {
        T.ManualSwitch(Mode.Gaming, None, returnWhenGameCloses: true);
        Assert.Equal(AutoAction.None, T.Update(None, Mode.Gaming, t0.AddMinutes(5)));
    }

    [Fact] // 1.2: watching for the game to close must not start gaming when Auto mode is off
    public void Game_start_is_ignored_when_auto_start_is_off() =>
        Assert.Equal(AutoAction.None, T.Update(new[] { 7 }, Mode.Coding, t0, autoStart: false));

    [Fact]
    public void Manual_gaming_never_auto_returns()
    {
        T.ManualSwitch(Mode.Gaming, None);
        T.Update(new[] { 7 }, Mode.Gaming, t0);
        Assert.Equal(AutoAction.None, T.Update(None, Mode.Gaming, t0.AddMinutes(5)));
    }
}
