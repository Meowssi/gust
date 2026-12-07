using Gust.Core.Control;

namespace Gust.Core.Tests.Control;

public class EmergencyRuleTests
{
    [Fact]
    public void Emergency_CpuThreshold()
    {
        var r = new EmergencyRule();
        Assert.False(r.Update(89.9, 50));
        Assert.True(r.Update(90, 50));
        Assert.True(new EmergencyRule().Update(double.NaN, 50)); // non-finite counts as hot
    }

    [Fact]
    public void Emergency_GpuThreshold()
    {
        var r = new EmergencyRule();
        Assert.True(r.Update(50, 83));
    }

    [Fact]
    public void Emergency_StaysActiveInHysteresisBand()
    {
        var r = new EmergencyRule();
        r.Update(95, 50);
        Assert.True(r.Update(79, 76));
    }

    [Fact]
    public void Emergency_ClearsWhenBothLow()
    {
        var r = new EmergencyRule();
        r.Update(95, 50);
        Assert.False(r.Update(79, 74));
    }

    [Fact]
    public void Emergency_NullGpuDoesNotBlockClearing()
    {
        var r = new EmergencyRule();
        r.Update(95, 50);
        Assert.False(r.Update(79, null));
    }
}
