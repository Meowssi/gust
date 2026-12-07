using Gust.Core.Control;

namespace Gust.Core.Tests.Control;

public class FanCurveTests
{
    [Fact]
    public void Curve_DefaultFlatOutside()
    {
        var c = new FanCurve(FanCurve.Default);
        Assert.Equal(50, c.SpeedFor(40));
        Assert.Equal(50, c.SpeedFor(50));
        Assert.Equal(100, c.SpeedFor(80));
        Assert.Equal(100, c.SpeedFor(95));
    }

    [Fact]
    public void Curve_InterpolatesRoundingUp()
    {
        var c = new FanCurve(FanCurve.Default);
        Assert.Equal(75, c.SpeedFor(65));
        Assert.Equal(52, c.SpeedFor(51));
        Assert.Equal(54, c.SpeedFor(52)); // raw 53.33: Math.Round would give 53
    }

    [Fact]
    public void Curve_ClampsTo30()
    {
        var c = new FanCurve([new CurvePoint(40, 10), new CurvePoint(80, 100)]);
        Assert.Equal(30, c.SpeedFor(30));
        Assert.Equal(30, c.SpeedFor(40));
        var high = new FanCurve([new CurvePoint(40, 50), new CurvePoint(150, 150)]);
        Assert.Equal(100, high.SpeedFor(150));
        Assert.Equal(100, c.SpeedFor(double.NaN)); // unreadable temperature fails safe to 100
        Assert.Equal(100, c.SpeedFor(double.NegativeInfinity));
        Assert.Equal(100, c.SpeedFor(double.PositiveInfinity));
    }

    [Fact]
    public void Curve_SortsUnsorted()
    {
        var c = new FanCurve([new CurvePoint(80, 100), new CurvePoint(50, 50)]);
        Assert.Equal(75, c.SpeedFor(65));
    }

    [Fact]
    public void Curve_EmptyThrows()
    {
        Assert.Throws<ArgumentException>(() => new FanCurve([]));
    }
}
