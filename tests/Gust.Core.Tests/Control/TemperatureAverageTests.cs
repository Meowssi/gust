using Gust.Core.Control;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Control;

public class TemperatureAverageTests
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    [Fact]
    public void Average_MeanOfReadsInWindow()
    {
        var clock = new FakeClock();
        var a = new TemperatureAverage(clock, Window);
        a.Add(47);
        clock.Advance(TimeSpan.FromSeconds(2));
        a.Add(57);
        clock.Advance(TimeSpan.FromSeconds(2));
        a.Add(64);
        clock.Advance(TimeSpan.FromSeconds(2));
        a.Add(72);
        Assert.Equal(60.0, a.Value);
    }

    [Fact]
    public void Average_ReadExactly10sOld_Counts()
    {
        var clock = new FakeClock();
        var a = new TemperatureAverage(clock, Window);
        a.Add(40);
        clock.Advance(TimeSpan.FromSeconds(10));
        a.Add(50);
        Assert.Equal(45.0, a.Value);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(50.0, a.Value);
    }

    [Fact]
    public void Average_IgnoresNullAndNonFinite()
    {
        var a = new TemperatureAverage(new FakeClock(), Window);
        a.Add(60);
        a.Add(null);
        a.Add(double.NaN);
        a.Add(double.PositiveInfinity);
        Assert.Equal(60.0, a.Value);
    }

    [Fact]
    public void Average_EmptyOrAllOld_IsNull()
    {
        var clock = new FakeClock();
        var a = new TemperatureAverage(clock, Window);
        Assert.Null(a.Value);
        a.Add(60);
        clock.Advance(TimeSpan.FromSeconds(10.001));
        Assert.Null(a.Value);
    }

    [Fact]
    public void Average_RoundsToOneDecimal()
    {
        var a = new TemperatureAverage(new FakeClock(), Window);
        a.Add(60);
        a.Add(61);
        a.Add(61);
        Assert.Equal(60.7, a.Value);
    }

    [Fact]
    public void Average_ResetClears()
    {
        var a = new TemperatureAverage(new FakeClock(), Window);
        a.Add(95);
        a.Reset();
        Assert.Null(a.Value);
        a.Add(40);
        Assert.Equal(40.0, a.Value);
    }
}
