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
    public void Emergency_NullAverage_NeitherTripsNorBlocksClearing()
    {
        var r = new EmergencyRule();
        Assert.False(r.Update(null, null, null, null));
        r.Update(95, 45, 95, 45);
        Assert.False(r.Update(null, 45, null, 45));
    }
}
