using Gust.Core.Ipc;

namespace Gust.Update.Tests;

public class HealthJudgeTests
{
    private static readonly AppVersion Expected = AppVersion.Parse("2.0.0-beta.5")!;
    private readonly HealthJudge _judge = new(Expected, started: TimeSpan.Zero, firstWithin: TimeSpan.FromSeconds(30));

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    private static Heartbeat Beat(long controlAgeMs = 500, string? version = "2.0.0-beta.5", long tempAgeMs = 500) =>
        new(7, tempAgeMs, controlAgeMs, [], [], version);

    private HealthVerdict GoodSeconds(int from, int to, int pid = 100)
    {
        var last = new HealthVerdict(false, null);
        for (var s = from; s <= to && !last.Done; s++) last = _judge.Observe(S(s), pid, Beat());
        return last;
    }

    [Fact]
    public void Sixty_good_seconds_pass_and_not_one_sooner()
    {
        Assert.False(GoodSeconds(5, 64).Done);
        var verdict = _judge.Observe(S(65), 100, Beat());
        Assert.True(verdict.Done);
        Assert.Null(verdict.Failure);
    }

    [Fact]
    public void No_heartbeat_within_30_s_fails()
    {
        Assert.False(_judge.Observe(S(30), 100, null).Done);
        var verdict = _judge.Observe(S(30.5), 100, null);
        Assert.True(verdict.Done);
        Assert.NotNull(verdict.Failure);
    }

    [Theory]
    [InlineData(101)]
    [InlineData(null)]
    public void A_changed_or_missing_process_fails(int? pid)
    {
        GoodSeconds(1, 10);
        var verdict = _judge.Observe(S(11), pid, Beat());
        Assert.True(verdict.Done);
        Assert.NotNull(verdict.Failure);
    }

    [Theory]
    [InlineData("2.0.0-beta.4")]
    [InlineData(null)]
    public void A_wrong_or_missing_version_fails(string? version) =>
        Assert.NotNull(_judge.Observe(S(1), 100, Beat(version: version)).Failure);

    [Fact]
    public void A_control_tick_older_than_5000_ms_fails()
    {
        GoodSeconds(1, 20);
        Assert.Null(_judge.Observe(S(21), 100, Beat(controlAgeMs: 5000)).Failure);
        Assert.NotNull(_judge.Observe(S(22), 100, Beat(controlAgeMs: 5001)).Failure);
    }

    /// <summary>The first heartbeats' control age still counts the start itself, which a slow controller can stretch.</summary>
    [Fact]
    public void A_slow_start_is_not_held_against_the_first_10_s()
    {
        Assert.Null(_judge.Observe(S(1), 100, Beat(controlAgeMs: 9000)).Failure);
        Assert.Null(_judge.Observe(S(2), 100, Beat()).Failure);
        GoodSeconds(3, 10);
        Assert.Null(_judge.Observe(S(11), 100, Beat(controlAgeMs: 6000)).Failure);
    }

    [Fact]
    public void A_control_loop_that_never_ticks_still_fails()
    {
        var verdict = new HealthVerdict(false, null);
        for (var s = 1; s <= 30 && !verdict.Done; s++) verdict = _judge.Observe(S(s), 100, Beat(controlAgeMs: s * 1000));
        Assert.True(verdict.Done);
        Assert.NotNull(verdict.Failure);
    }

    [Fact]
    public void A_gap_of_more_than_5_s_fails()
    {
        GoodSeconds(1, 10);
        Assert.False(_judge.Observe(S(15), 100, null).Done);
        Assert.NotNull(_judge.Observe(S(15.5), 100, null).Failure);
    }

    [Fact]
    public void Stale_temperatures_do_not_fail() => Assert.Null(_judge.Observe(S(1), 100, Beat(tempAgeMs: 600_000)).Failure);

    /// <summary>The clock does not count sleep, so a PC that slept sees no time pass and no gap.</summary>
    [Fact]
    public void A_clock_that_did_not_move_during_sleep_is_no_gap()
    {
        GoodSeconds(1, 10);
        Assert.False(_judge.Observe(S(10), 100, null).Done);
        Assert.Null(_judge.Observe(S(11), 100, Beat()).Failure);
    }

    [Theory]
    [InlineData(true, null, true)]   // still running
    [InlineData(true, 0, true)]      // the user chose Quit
    [InlineData(true, 1, false)]     // it crashed
    [InlineData(false, null, false)] // it never appeared
    public void The_tray_counts_as_good_unless_it_crashed_or_never_came(bool seen, int? exitCode, bool expected) =>
        Assert.Equal(expected, HealthJudge.TrayOk(seen, exitCode));
}
