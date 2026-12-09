using Gust.Core.Control;

namespace Gust.Core.Tests.Control;

/// <summary>Update(cpuAverage, gpuAverage, cpuLatest, gpuLatest): trip and clear on the 10 s averages, backstop on the latest read.</summary>
public class EmergencyRuleTests
{
    [Fact]
    public void Emergency_CpuThreshold()
    {
        var r = new EmergencyRule();
        Assert.False(r.Update(89.9, 50, 89.9, 50));
        Assert.True(r.Update(90, 50, 90, 50));
    }

    [Fact]
    public void Emergency_GpuThreshold()
    {
        var r = new EmergencyRule();
        Assert.True(r.Update(50, 83, 50, 83));
    }

    [Fact]
    public void Emergency_StaysActiveInHysteresisBand()
    {
        var r = new EmergencyRule();
        r.Update(95, 50, 95, 50);
        Assert.True(r.Update(79, 76, 79, 76));
    }

    [Fact]
    public void Emergency_ClearsWhenBothLow()
    {
        var r = new EmergencyRule();
        r.Update(95, 50, 95, 50);
        Assert.False(r.Update(79, 74, 79, 74));
    }

    [Fact]
    public void Emergency_NullGpuDoesNotBlockClearing()
    {
        var r = new EmergencyRule();
        r.Update(95, 50, 95, 50);
        Assert.False(r.Update(79, null, 79, null));
    }

    [Fact]
    public void Emergency_SingleSpikeUnderBackstop_DoesNotTrip()
    {
        Assert.False(new EmergencyRule().Update(74.4, 45, 92, 45));
    }

    [Fact]
    public void Emergency_AverageTrips()
    {
        Assert.True(new EmergencyRule().Update(90, 45, 95, 45));
    }

    [Fact]
    public void Emergency_CpuBackstop_TripsOnOneRead()
    {
        Assert.True(new EmergencyRule().Update(60, 45, EmergencyRule.BackstopCpu, 45));
        Assert.False(new EmergencyRule().Update(60, 45, 99.9, 45));
    }

    [Fact]
    public void Emergency_GpuBackstop_TripsOnOneRead()
    {
        Assert.True(new EmergencyRule().Update(60, 50, 60, EmergencyRule.BackstopGpu));
        Assert.False(new EmergencyRule().Update(60, 50, 60, 89.9));
    }

    [Fact]
    public void Emergency_BackstopTrip_HoldsWhileLatestStaysHot()
    {
        // One read of 100 trips with a cool average; the next read of 99 must not clear it just because the average is still low.
        var r = new EmergencyRule();
        Assert.True(r.Update(57, 45, 100, 45));
        Assert.True(r.Update(64.6, 45, 99, 45));
        Assert.True(r.Update(70, 45, 80, 45));
        Assert.False(r.Update(70, 45, 79, 45));
    }

    [Fact]
    public void Emergency_GpuBackstopTrip_HoldsWhileLatestStaysHot()
    {
        var r = new EmergencyRule();
        Assert.True(r.Update(50, 60, 50, 90));
        Assert.True(r.Update(50, 65, 50, 89));
        Assert.True(r.Update(50, 70, 50, 75));
        Assert.False(r.Update(50, 70, 50, 74));
    }

    [Fact]
    public void Emergency_NaNLatest_TripsAndBlocksClear()
    {
        var r = new EmergencyRule();
        Assert.True(r.Update(60, 45, double.NaN, 45));
        Assert.True(r.Update(60, 45, double.NaN, 45));
        Assert.True(new EmergencyRule().Update(60, 45, 60, double.PositiveInfinity));
        Assert.False(r.Update(60, 45, 60, 45));
    }

    [Fact]
    public void Emergency_ActiveAvg79_SpikeTo100_StaysActive()
    {
        var r = new EmergencyRule();
        r.Update(95, 45, 95, 45);
        Assert.True(r.Update(79, 45, 100, 45));
        Assert.False(r.Update(79, 45, 70, 45));
    }

    [Fact]
    public void Emergency_AverageInBand_Holds()
    {
        var r = new EmergencyRule();
        r.Update(95, 45, 95, 45);
        Assert.True(r.Update(85, 45, 70, 45));
    }

    [Fact]
    public void Emergency_GpuAbsent_CpuAloneDecides()
    {
        var r = new EmergencyRule();
        Assert.True(r.Update(90, null, 90, null));
        Assert.False(r.Update(79, null, 70, null));
    }

    [Fact]
    public void Emergency_SpikySeries_OldManyTrips_NewOnce()
    {
        // Made up, shaped like the owner's CPU package log: a read every 2 s for 30 min, idle 45–70 °C, a single read of 90–99 every
        // 40 s, and one minute steady at 92–96 °C (reads 600–629).
        var clock = new Fakes.FakeClock();
        var avg = new TemperatureAverage(clock, TimeSpan.FromSeconds(10));
        var rule = new EmergencyRule();
        bool oldActive = false, newActive = false;
        int oldTrips = 0, newTrips = 0;
        for (var i = 0; i < 900; i++)
        {
            double c = i is >= 600 and < 630 ? 92 + i % 5
                : i % 20 == 10 ? 90 + i / 20 % 10
                : 45 + i * 7 % 26;
            clock.Advance(TimeSpan.FromSeconds(2));
            avg.Add(c);

            var wasOld = oldActive; // v1's rule: one read trips at 90, one read below 80 clears
            if (c >= 90) oldActive = true;
            else if (oldActive && c < 80) oldActive = false;
            if (oldActive && !wasOld) oldTrips++;

            var wasNew = newActive;
            newActive = rule.Update(avg.Value, null, c, null);
            if (newActive && !wasNew) newTrips++;
            if (i is >= 606 and < 630) Assert.True(newActive, $"read {i}: the steady minute must hold the emergency");
        }
        Assert.True(oldTrips > 20, $"old rule tripped {oldTrips} times");
        Assert.Equal(1, newTrips);
    }

    [Fact]
    public void Emergency_NullAverage_DoesNotTrip()
    {
        Assert.False(new EmergencyRule().Update(null, null, null, null));
    }

    [Fact]
    public void Emergency_NullCpuAverage_BlocksClearing()
    {
        // The CPU is always required: with no fresh CPU average (a hung sensor) the rule cannot know it cooled down.
        var r = new EmergencyRule();
        r.Update(95, 45, 95, 45);
        Assert.True(r.Update(null, 45, 95, 45));
        Assert.False(r.Update(79, 45, 79, 45));
    }
}
