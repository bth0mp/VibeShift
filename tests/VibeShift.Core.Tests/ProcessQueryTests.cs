using VibeShift.Core.Processes;

namespace VibeShift.Core.Tests;

public class ProcessQueryTests
{
    [Fact]
    public void Snapshot_has_current_process_with_correct_fields()
    {
        using var me = Process.GetCurrentProcess();
        var p = ProcessSnapshot.Take().Single(x => x.Pid == me.Id);
        Assert.Equal(me.ProcessName, p.Name, ignoreCase: true);
        Assert.Equal(me.StartTime.ToFileTimeUtc(), p.CreateTime); // proves struct offsets
        Assert.True(p.PrivateBytes > 0);
        Assert.True(p.ParentPid > 0);
        Assert.Equal(me.SessionId, p.SessionId); // M14: proves the SessionId offset
    }

    [Fact]
    public void Image_path_and_command_line_are_readable_for_self()
    {
        Assert.Equal(Environment.ProcessPath, ProcessQuery.GetImagePath(Environment.ProcessId), ignoreCase: true);
        Assert.False(string.IsNullOrWhiteSpace(ProcessQuery.GetCommandLine(Environment.ProcessId)));
    }

    [Fact]
    public void Unpackaged_self_has_no_aumid() => Assert.Null(ProcessQuery.GetAumid(Environment.ProcessId));

    [Fact]
    public void Dead_pid_gives_nulls()
    {
        Assert.Null(ProcessQuery.GetImagePath(0x7FFFFFF0));
        Assert.Null(ProcessQuery.GetCommandLine(0x7FFFFFF0));
    }

    [Fact] // a process with no window, and one that's gone: nothing to ask, and nothing asking (the rest is a live check)
    public void A_process_without_windows_is_not_asking()
    {
        Assert.Empty(AppWindows.Of(Environment.ProcessId));
        Assert.False(AppWindows.Responds(Environment.ProcessId));
        // Asking is only tried on a process that doesn't exist: this one may own the console the tests run in.
        Assert.Empty(AppWindows.Of(0x7FFFFFF0));
        Assert.False(AppWindows.AskToClose(0x7FFFFFF0));
        Assert.False(AppWindows.Responds(0x7FFFFFF0));
        Assert.Equal("no window", AppWindows.Describe(0x7FFFFFF0)); // what the log says an app left open was showing
    }

    [Fact] // automated review of 423e2a6: the app picks its window's kind, and a line break in one forged a log line
    public void A_windows_kind_is_cleaned_before_it_is_logged()
    {
        Assert.Equal("#32770", AppWindows.Kind("#32770"));
        Assert.Equal("Chrome_WidgetWin_1", AppWindows.Kind("Chrome_WidgetWin_1"));
        Assert.Equal("Evil2026-11-30 12:00:00  Gaming mode", AppWindows.Kind("Evil\r\n2026-11-30 12:00:00  Gaming mode"));
        Assert.Equal(64, AppWindows.Kind(new string('x', 300)).Length);
        Assert.Equal("?", AppWindows.Kind(""));
        // 2026-11-30 review: characters that reorder or hide text aren't "control" characters, and got through
        Assert.Equal("abc", AppWindows.Kind("a\u202Eb\u200Bc"));
        Assert.Equal(new string('x', 63), AppWindows.Kind(new string('x', 63) + "\U0001F600 tail")[..63]);
        Assert.DoesNotContain(AppWindows.Kind(new string('x', 63) + "\U0001F600"), char.IsSurrogate);
    }

    // The window in front while apps are asked to close: 0x10 a game (process 7), 0x20 a question from an app that
    // was asked (process 50), VibeShift itself is process 1.
    private static FrontGuard Guard() => new(selfPid: 1, asked: [50]);

    [Fact]
    public void A_question_that_comes_to_the_front_gives_way_to_the_window_that_was_there()
    {
        var guard = Guard();
        Assert.Equal(0, guard.Step(0x10, 7));
        Assert.Equal(0, guard.Step(0x10, 7));
        Assert.Equal(0x10, guard.Step(0x20, 50));
    }

    [Fact] // 2026-11-27 review: pressing the shortcut from the app that asks took the keyboard off its own question
    public void The_app_you_were_working_in_keeps_its_question_in_front()
    {
        var guard = Guard();
        Assert.Equal(0, guard.Step(0x30, 50)); // its main window was in front
        Assert.Equal(0, guard.Step(0x20, 50)); // now its question is: leave it
    }

    [Fact]
    public void With_VibeShifts_own_window_in_front_the_question_may_come_forward()
    {
        var guard = Guard();
        Assert.Equal(0, guard.Step(0x40, 1));
        Assert.Equal(0, guard.Step(0x20, 50));
        // ...also when VibeShift's window was opened after the switch began
        guard = Guard();
        Assert.Equal(0, guard.Step(0x10, 7));
        Assert.Equal(0, guard.Step(0x40, 1));
        Assert.Equal(0, guard.Step(0x20, 50));
    }

    [Fact] // 2026-11-27 review: the window put back was the one in front when the switch began, not the one in use since
    public void A_window_brought_forward_meanwhile_is_the_one_put_back()
    {
        var guard = Guard();
        Assert.Equal(0, guard.Step(0x10, 7));
        Assert.Equal(0, guard.Step(0x11, 8));
        Assert.Equal(0x11, guard.Step(0x20, 50));
        Assert.Equal(0, guard.Step(0x11, 8)); // back in front: nothing to do
        Assert.Equal(0x11, guard.Step(0x20, 50)); // and again, should the question come forward once more
    }

    [Fact]
    public void With_nothing_in_front_there_is_nothing_to_put_back()
    {
        var guard = Guard();
        Assert.Equal(0, guard.Step(0, 0));
        Assert.Equal(0, guard.Step(0x20, 50));
    }

    [Fact]
    public void Ram_is_sane() => Assert.InRange(ProcessQuery.AvailableRamBytes(), 1, ProcessQuery.TotalRamBytes());

    [Fact] // Windows counts graphics memory per process and per graphics card: a process's cards are added up
    public void Graphics_memory_is_added_up_per_process()
    {
        var byProcess = GpuMemory.ByProcess(
        [
            ("pid_2912_luid_0x00000000_0x00016221_phys_0", 5_000_000_000), // on the graphics card
            ("pid_2912_luid_0x00000000_0x0001A2B3_phys_0", 100_000_000),   // the same process, on the built-in one
            ("pid_5936_luid_0x00000000_0x00016221_phys_0", 650_000_000),
            ("not a process", 1), ("pid_x_luid_0", 1), ("pid_77_luid_0x0_0x1_phys_0", -5), // nothing to count
        ]);
        Assert.Equal(2, byProcess.Count);
        Assert.Equal(5_100_000_000, byProcess[2912]);
        Assert.Equal(650_000_000, byProcess[5936]);
    }

    [Fact] // the real counters: there may be none (a PC or a build server with no graphics card), but never nonsense
    public void Graphics_memory_from_Windows_is_sane() =>
        Assert.All(GpuMemory.ByProcess(), process => Assert.True(process.Key > 0 && process.Value > 0));

    [Fact] // when this sign-in began = the oldest process in the logon session; other sessions and odd entries don't count
    public void Sign_in_time_is_the_oldest_process_in_the_session()
    {
        var t = new DateTime(2026, 11, 16, 8, 0, 0, DateTimeKind.Utc);
        ProcInfo P(int pid, DateTime created, int session) => new(pid, 0, "p", 0, created.ToFileTimeUtc(), session);
        var all = new[] { P(1, t.AddDays(-3), 0), P(2, t.AddMinutes(5), 1), P(3, t, 1), new ProcInfo(4, 0, "odd", 0, 0, 1) };
        Assert.Equal(t, ProcessQuery.SignInTimeUtc(all, sessionId: 1));
        Assert.Null(ProcessQuery.SignInTimeUtc(all, sessionId: 9));
    }

    [Fact] // the real thing: this test's own session began before this test process did
    public void Sign_in_time_of_this_session_is_before_this_process()
    {
        using var me = Process.GetCurrentProcess();
        var signIn = ProcessQuery.SignInTimeUtc(ProcessSnapshot.Take(), me.SessionId);
        Assert.NotNull(signIn);
        Assert.True(signIn <= me.StartTime.ToUniversalTime());
    }
}
