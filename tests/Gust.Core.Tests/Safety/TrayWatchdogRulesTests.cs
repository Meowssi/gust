using Gust.Core.Ipc;
using Gust.Core.Safety;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Safety;

public class TrayWatchdogRulesTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    private static Heartbeat Healthy() =>
        new(1, 2000, 1000, [new HeartbeatController("a", 500, false, false), new HeartbeatController("b", 500, false, false)]);

    private static void AssertVerdict(TrayVerdict v, bool allFans, string[] keys, bool reconnect)
    {
        Assert.Equal(allFans, v.AllFans);
        Assert.Equal(keys, v.ControllerKeys);
        Assert.Equal(reconnect, v.ShouldReconnect);
    }

    [Fact]
    public void TrayRules_NoHeartbeat5s_AllFans_EvenWhileConnected()
    {
        var clock = new FakeClock();
        var t = new TrayWatchdogRules(clock);
        t.OnHeartbeat(Healthy());
        AssertVerdict(t.Evaluate(), false, [], false);

        clock.Advance(S(5) - TimeSpan.FromTicks(1));
        AssertVerdict(t.Evaluate(), false, [], false);

        clock.Advance(TimeSpan.FromTicks(1)); // 5 s without a heartbeat, pipe still connected
        AssertVerdict(t.Evaluate(), true, [], true);

        t.OnDisconnected();
        AssertVerdict(t.Evaluate(), true, [], false);

        // A tray that never heard a service: all fans once 5 s pass, counted from construction.
        var fresh = new TrayWatchdogRules(clock);
        AssertVerdict(fresh.Evaluate(), false, [], false);
        clock.Advance(S(5));
        AssertVerdict(fresh.Evaluate(), true, [], false);
    }

    [Fact]
    public void TrayRules_ControlAgeOver5s_AllFans()
    {
        var clock = new FakeClock();
        var t = new TrayWatchdogRules(clock);
        t.OnHeartbeat(Healthy() with { ControlAgeMs = 5000 });
        AssertVerdict(t.Evaluate(), false, [], false);

        t.OnHeartbeat(Healthy() with { ControlAgeMs = 5001 });
        AssertVerdict(t.Evaluate(), true, [], false);
    }

    [Fact]
    public void TrayRules_TempAgeOver10s_AllFans()
    {
        var clock = new FakeClock();
        var t = new TrayWatchdogRules(clock);
        t.OnHeartbeat(Healthy() with { TempAgeMs = 10000 });
        AssertVerdict(t.Evaluate(), false, [], false);

        t.OnHeartbeat(Healthy() with { TempAgeMs = 10001 });
        AssertVerdict(t.Evaluate(), true, [], false);
    }

    [Fact]
    public void TrayRules_StuckOrNotObeying_ThatControllerOnly()
    {
        var clock = new FakeClock();
        var t = new TrayWatchdogRules(clock);
        t.OnHeartbeat(new Heartbeat(1, 2000, 1000,
        [
            new HeartbeatController("a", 10001, false, false),
            new HeartbeatController("b", 100, true, false),
            new HeartbeatController("c", 10000, false, false),
        ]));
        AssertVerdict(t.Evaluate(), false, ["a", "b"], false);
    }

    [Fact]
    public void TrayRules_GoneIgnored()
    {
        var clock = new FakeClock();
        var t = new TrayWatchdogRules(clock);
        t.OnHeartbeat(new Heartbeat(1, 2000, 1000,
        [
            new HeartbeatController("gone-stuck", 99999, true, true),
            new HeartbeatController("ok", 100, false, false),
        ]));
        AssertVerdict(t.Evaluate(), false, [], false);
    }

    [Fact]
    public void TrayRules_HealthyHeartbeat_Clears()
    {
        var clock = new FakeClock();
        var t = new TrayWatchdogRules(clock);
        t.OnHeartbeat(new Heartbeat(1, 11000, 1000, [new HeartbeatController("a", 20000, false, false)]));
        AssertVerdict(t.Evaluate(), true, ["a"], false);

        t.OnHeartbeat(Healthy());
        AssertVerdict(t.Evaluate(), false, [], false);

        clock.Advance(S(6));
        AssertVerdict(t.Evaluate(), true, [], true);

        t.OnHeartbeat(Healthy()); // the service is back
        AssertVerdict(t.Evaluate(), false, [], false);
    }
}
