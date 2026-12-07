using Gust.Core.Tray;

namespace Gust.Core.Tests.Tray;

public class ChartChoiceTests
{
    [Fact]
    public void Default_CpuAndGpuOn_NoReadings()
    {
        Assert.True(ChartChoice.Default.Cpu);
        Assert.True(ChartChoice.Default.Gpu);
        Assert.Empty(ChartChoice.Default.Readings);
        Assert.Equal(ChartChoice.Default.Cpu, ChartChoice.Parse(null, null, null).Cpu);
    }

    [Fact]
    public void Parse_RoundTrips()
    {
        var c = ChartChoice.Default.WithReading("lhm|b", true).WithReading("lhm|a", true) with { Gpu = false };
        Assert.Equal("lhm|a\nlhm|b", c.ReadingsText);
        var back = ChartChoice.Parse(ChartChoice.Flag(c.Cpu), ChartChoice.Flag(c.Gpu), c.ReadingsText);
        Assert.True(back.Cpu);
        Assert.False(back.Gpu);
        Assert.Equal(["lhm|a", "lhm|b"], back.Readings.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Parse_IgnoresBlankLines_AndOddFlags()
    {
        var c = ChartChoice.Parse("yes", "0", "\n lhm|a \n\n");
        Assert.True(c.Cpu);
        Assert.False(c.Gpu);
        Assert.Equal(["lhm|a"], c.Readings);
    }

    [Fact]
    public void WithReading_Off_Removes_AndLeavesTheOriginal()
    {
        var on = ChartChoice.Default.WithReading("lhm|a", true);
        var off = on.WithReading("lhm|a", false);
        Assert.Empty(off.Readings);
        Assert.Single(on.Readings);
        Assert.Empty(ChartChoice.Default.Readings);
    }
}
