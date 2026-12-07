using Gust.Core.Devices;
using Gust.Core.Safety;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Safety;

public class SafetyMonitorTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void StartsInFailSafe_UntilFreshReadings()
    {
        var clock = new FakeClock();
        var m = new SafetyMonitor(clock);
        Assert.True(m.AllFansFailSafe);

        clock.Advance(S(2));
        m.ReportTemperatures(50, null, gpuRequired: true);
        Assert.True(m.AllFansFailSafe);

        clock.Advance(S(2));
        m.ReportTemperatures(50, 40, gpuRequired: true);
        Assert.False(m.AllFansFailSafe);
    }

    [Fact]
    public void GpuNotRequired_CpuAloneClearsStart()
    {
        var clock = new FakeClock();
        var m = new SafetyMonitor(clock);
        m.ReportTemperatures(50, null, gpuRequired: false);
        Assert.False(m.AllFansFailSafe);
    }

    [Fact]
    public void NullCpu_FailSafeImmediately()
    {
        var clock = new FakeClock();
        var m = new SafetyMonitor(clock);
        m.ReportTemperatures(50, 40, gpuRequired: true);
        Assert.False(m.AllFansFailSafe);

        m.ReportTemperatures(null, 40, gpuRequired: true);
        Assert.True(m.AllFansFailSafe);
    }

    [Fact]
    public void NonFiniteTemperature_CountsAsNull()
    {
        var clock = new FakeClock();
        var m = new SafetyMonitor(clock);
        m.ReportTemperatures(double.NaN, 40, gpuRequired: true);
        Assert.True(m.AllFansFailSafe); // NaN does not clear start

        m.ReportTemperatures(50, 40, gpuRequired: true);
        Assert.False(m.AllFansFailSafe);

        clock.Advance(S(2));
        m.ReportTemperatures(double.NaN, 40, gpuRequired: true);
        Assert.True(m.AllFansFailSafe);
        Assert.Equal(S(2), m.TemperatureAge); // the NaN did not refresh the good time

        var m2 = new SafetyMonitor(clock);
        m2.ReportTemperatures(50, double.PositiveInfinity, gpuRequired: true);
        Assert.True(m2.AllFansFailSafe);
    }

    [Fact]
    public void StaleCpu_After10s_FailSafe()
    {
        var clock = new FakeClock();
        var m = new SafetyMonitor(clock);
        m.ReportTemperatures(50, null, gpuRequired: false);

        clock.Advance(S(10));
        Assert.False(m.AllFansFailSafe);
        Assert.Equal(S(10), m.TemperatureAge);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(m.AllFansFailSafe);
    }

    [Fact]
    public void Recovery_Needs30sFresh()
    {
        var clock = new FakeClock();
        var m = new SafetyMonitor(clock);
        m.ReportTemperatures(50, 40, gpuRequired: true);
        Assert.False(m.AllFansFailSafe);

        clock.Advance(S(11));
        Assert.True(m.AllFansFailSafe);

        // Fresh again from +0, every 2 s up to +28.
        m.ReportTemperatures(50, 40, gpuRequired: true);
        for (var t = 2; t <= 28; t += 2)
        {
            clock.Advance(S(2));
            m.ReportTemperatures(50, 40, gpuRequired: true);
            Assert.True(m.AllFansFailSafe);
        }

        clock.Advance(S(1)); // +29
        Assert.True(m.AllFansFailSafe);

        clock.Advance(S(1)); // +30
        Assert.False(m.AllFansFailSafe);
    }

    [Fact]
    public void Recovery_GapInsideWindow_Restarts30s()
    {
        var clock = new FakeClock();
        var m = new SafetyMonitor(clock);
        m.ReportTemperatures(50, 40, gpuRequired: true);
        clock.Advance(S(11));
        Assert.True(m.AllFansFailSafe);

        // Fresh from +0, every 2 s up to +10.
        m.ReportTemperatures(50, 40, gpuRequired: true);
        for (var t = 2; t <= 10; t += 2)
        {
            clock.Advance(S(2));
            m.ReportTemperatures(50, 40, gpuRequired: true);
        }

        // 11 s with no reading (nothing read in between), then every 2 s again from +21.
        clock.Advance(S(11));
        m.ReportTemperatures(50, 40, gpuRequired: true);
        for (var t = 23; t <= 31; t += 2)
        {
            clock.Advance(S(2));
            m.ReportTemperatures(50, 40, gpuRequired: true);
        }
        Assert.True(m.AllFansFailSafe); // +31: the gap restarted the 30 s

        for (var t = 33; t <= 49; t += 2)
        {
            clock.Advance(S(2));
            m.ReportTemperatures(50, 40, gpuRequired: true);
        }
        Assert.True(m.AllFansFailSafe); // +49: 28 s after the first report after the gap

        clock.Advance(S(2));
        m.ReportTemperatures(50, 40, gpuRequired: true);
        Assert.False(m.AllFansFailSafe); // +51: 30 s after it
    }

    [Fact]
    public void Recovery_NullMidStreak_Restarts30s()
    {
        var clock = new FakeClock();
        var m = new SafetyMonitor(clock);
        m.ReportTemperatures(50, 40, gpuRequired: true);
        clock.Advance(S(11));
        Assert.True(m.AllFansFailSafe);

        // Fresh from +0 every 2 s; the report at +10 has no CPU value; fresh again from +12.
        m.ReportTemperatures(50, 40, gpuRequired: true);
        for (var t = 2; t <= 40; t += 2)
        {
            clock.Advance(S(2));
            m.ReportTemperatures(t == 10 ? null : 50, 40, gpuRequired: true);
            if (t == 30) Assert.True(m.AllFansFailSafe); // would have cleared without the null
        }
        Assert.True(m.AllFansFailSafe); // +40: 28 s after +12

        clock.Advance(S(2));
        m.ReportTemperatures(50, 40, gpuRequired: true);
        Assert.False(m.AllFansFailSafe); // +42: 30 s after +12
    }

    [Fact]
    public void AlarmTexts_Startup_ShowsWaitingOnly()
    {
        var clock = new FakeClock();
        var m = new SafetyMonitor(clock);
        clock.Advance(S(3));
        Assert.Equal(new[] { "Waiting for temperature readings" }, m.AlarmTexts);

        m.ReportTemperatures(null, 40, gpuRequired: true);
        var line = Assert.Single(m.AlarmTexts);
        Assert.Contains("CPU", line);
        Assert.DoesNotContain("Waiting", line);

        m.ReportTemperatures(50, 40, gpuRequired: true);
        Assert.Empty(m.AlarmTexts);

        m.Rearm();
        Assert.Equal(new[] { "Waiting for temperature readings" }, m.AlarmTexts);
    }

    [Fact]
    public void Rearm_ReturnsToFailSafe()
    {
        var clock = new FakeClock();
        var m = new SafetyMonitor(clock);
        clock.Advance(S(4));
        Assert.Equal(S(4), m.TemperatureAge); // no reading yet: counts from construction

        m.ReportTemperatures(50, 40, gpuRequired: true);
        Assert.False(m.AllFansFailSafe);

        clock.Advance(S(1));
        m.Rearm();
        Assert.True(m.AllFansFailSafe);
        Assert.Equal(TimeSpan.Zero, m.TemperatureAge);

        clock.Advance(S(3));
        Assert.Equal(S(3), m.TemperatureAge);
        Assert.True(m.AllFansFailSafe);

        // The first clear after Rearm does not need 30 s.
        m.ReportTemperatures(50, 40, gpuRequired: true);
        Assert.False(m.AllFansFailSafe);

        // Rearm restarts the zero-RPM and below-target timers; "has spun" stays.
        m.ReportPresent(["2260"]);
        m.ReportFan("2260", new FanReading(1, 100, 900), 100);
        m.ReportFan("2260", new FanReading(1, 70, 0), 100);
        clock.Advance(S(9));
        m.Rearm();
        m.ReportFan("2260", new FanReading(1, 70, 0), 100);
        clock.Advance(S(4));
        Assert.Empty(m.StalledFans);  // 13 s at 0 RPM, but only 4 s since Rearm
        Assert.Empty(m.NotObeying);   // 13 s below target, but only 4 s since Rearm
        Assert.False(m.IsNoFan("2260", 1));
        clock.Advance(S(1));
        Assert.Equal(new[] { ("2260", 1) }, m.StalledFans); // has spun survived Rearm
    }

    [Fact]
    public void Stuck_NoRoundTrip10s_Or_IsStuckFlag()
    {
        var clock = new FakeClock();
        var m = new SafetyMonitor(clock);
        m.ReportPresent(["2260", "2261"]);

        clock.Advance(S(9));
        Assert.Empty(m.Stuck);

        clock.Advance(S(1)); // 10 s with no good round trip, counted from ReportPresent
        Assert.Equal(new HashSet<string> { "2260", "2261" }, m.Stuck.ToHashSet());

        m.ReportRoundTrip("2260", clock.Now, isStuck: false);
        Assert.Equal(new HashSet<string> { "2261" }, m.Stuck.ToHashSet());

        clock.Advance(S(9));
        Assert.DoesNotContain("2260", m.Stuck);
        clock.Advance(S(1));
        Assert.Contains("2260", m.Stuck);

        m.ReportRoundTrip("2260", clock.Now, isStuck: true);
        Assert.Contains("2260", m.Stuck);

        m.ReportRoundTrip("2260", clock.Now, isStuck: false);
        Assert.DoesNotContain("2260", m.Stuck);

        // Not present: never stuck.
        m.ReportRoundTrip("9999", clock.Now, isStuck: true);
        Assert.DoesNotContain("9999", m.Stuck);
    }

    [Fact]
    public void Gone_WithFans_vs_Quiet()
    {
        var clock = new FakeClock();
        var m = new SafetyMonitor(clock);
        m.ReportPresent(["2260", "2261"]);
        m.ReportFan("2260", new FanReading(1, 50, 800), 50);
        m.ReportFan("2261", new FanReading(1, 50, 0), 50);

        m.ReportPresent([]);
        Assert.Equal(new HashSet<string> { "2260" }, m.GoneWithFans.ToHashSet());
        Assert.Equal(new HashSet<string> { "2261" }, m.GoneQuiet.ToHashSet());

        clock.Advance(S(20));
        Assert.Empty(m.Stuck); // gone controllers are not stuck

        m.ReportPresent(["2260", "2261"]);
        Assert.Empty(m.GoneWithFans);
        Assert.Empty(m.GoneQuiet);
    }

    [Fact]
    public void NotObeying_After10sBelowTarget()
    {
        var clock = new FakeClock();
        var m = new SafetyMonitor(clock);
        m.ReportPresent(["2260", "2261"]);

        for (var t = 0; t <= 9; t++)
        {
            m.ReportFan("2260", new FanReading(1, 70, 900), 100);
            m.ReportFan("2261", new FanReading(1, 99, 1500), 100);
            if (t < 9) clock.Advance(S(1));
        }
        Assert.Empty(m.NotObeying); // 9 s below

        clock.Advance(S(1));
        m.ReportFan("2260", new FanReading(1, 70, 900), 100);
        m.ReportFan("2261", new FanReading(1, 99, 1500), 100);
        Assert.Equal(new HashSet<string> { "2260" }, m.NotObeying.ToHashSet()); // 10 s below

        clock.Advance(S(30));
        m.ReportFan("2261", new FanReading(1, 99, 1500), 100);
        Assert.DoesNotContain("2261", m.NotObeying); // 1 point below: never

        m.ReportFan("2260", new FanReading(1, 100, 1500), 100);
        Assert.Empty(m.NotObeying);
    }

    [Fact]
    public void StalledFan_After5sZero()
    {
        var clock = new FakeClock();
        var m = new SafetyMonitor(clock);
        m.ReportPresent(["2260"]);
        m.ReportFan("2260", new FanReading(3, 50, 900), 50);
        m.ReportFan("2260", new FanReading(4, 50, 900), 29);

        clock.Advance(S(2));
        m.ReportFan("2260", new FanReading(3, 50, 0), 50);
        m.ReportFan("2260", new FanReading(4, 29, 0), 29);

        clock.Advance(S(4));
        Assert.Empty(m.StalledFans);

        clock.Advance(S(1));
        Assert.Equal(new[] { ("2260", 3) }, m.StalledFans); // port 4 has target 29: not a stall

        m.ReportFan("2260", new FanReading(3, 50, 700), 50);
        Assert.Empty(m.StalledFans);
    }

    [Fact]
    public void NoFan_NeverSpun()
    {
        var clock = new FakeClock();
        var m = new SafetyMonitor(clock);
        m.ReportPresent(["2260"]);
        m.ReportFan("2260", new FanReading(2, 50, 0), 50);
        Assert.True(m.IsNoFan("2260", 2));
        Assert.True(m.IsNoFan("2260", 5)); // never reported

        clock.Advance(S(10));
        m.ReportFan("2260", new FanReading(2, 50, 0), 50);
        Assert.Empty(m.StalledFans); // never spun: no fan, not stalled

        m.ReportFan("2260", new FanReading(2, 50, 600), 50);
        Assert.False(m.IsNoFan("2260", 2));

        m.ReportFan("2260", new FanReading(2, 50, 0), 50);
        Assert.False(m.IsNoFan("2260", 2));
    }

    [Fact]
    public void NeedsRewrite_Tolerance()
    {
        var m = new SafetyMonitor(new FakeClock());
        Assert.False(m.NeedsRewrite(98, 100));
        Assert.True(m.NeedsRewrite(97, 100));
        Assert.False(m.NeedsRewrite(42, 40));
        Assert.True(m.NeedsRewrite(43, 40));
    }

    [Fact]
    public void Forget_DropsDeviceWithoutGoneOrStuck()
    {
        var clock = new FakeClock();
        var m = new SafetyMonitor(clock);
        m.ReportPresent(["mb"]);
        m.ReportFan("mb", new FanReading(1, 50, 900), 50);
        m.Forget("mb");
        m.ReportPresent([]);
        clock.Advance(S(20));

        Assert.Empty(m.Stuck);
        Assert.Empty(m.GoneWithFans);
        Assert.Empty(m.GoneQuiet);
        Assert.Empty(m.StalledFans);
    }

    [Fact]
    public void ForgetFan_DropsOnlyThatPort()
    {
        var clock = new FakeClock();
        var m = new SafetyMonitor(clock);
        m.ReportPresent(["mb"]);
        m.ReportFan("mb", new FanReading(1, 30, 900), 80); // below target
        m.ReportFan("mb", new FanReading(2, 30, 900), 80);
        m.ForgetFan("mb", 1);
        clock.Advance(S(11));
        m.ReportRoundTrip("mb", clock.Now, false);

        Assert.Equal(["mb"], m.NotObeying);  // port 2 still watched
        m.ForgetFan("mb", 2);
        Assert.Empty(m.NotObeying);
        Assert.True(m.IsNoFan("mb", 1));
    }
}
