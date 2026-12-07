using Gust.Core.Control;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Control;

public class PeakHoldSmootherTests
{
    [Fact]
    public void Smoother_HoldsPeakWithinWindow()
    {
        var clock = new FakeClock();
        var s = new PeakHoldSmoother(clock, TimeSpan.FromSeconds(10));
        Assert.Equal(50, s.Push(50));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(90, s.Push(90));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(90, s.Push(60));
    }

    [Fact]
    public void Smoother_DropsAfterWindow()
    {
        var clock = new FakeClock();
        var s = new PeakHoldSmoother(clock, TimeSpan.FromSeconds(10));
        s.Push(50);
        clock.Advance(TimeSpan.FromSeconds(1));
        s.Push(90);
        clock.Advance(TimeSpan.FromSeconds(1));
        s.Push(60);
        clock.Advance(TimeSpan.FromSeconds(9.5));
        Assert.Equal(60, s.Push(55)); // t=11.5: 50 and 90 dropped, the t=2 sample of 60 kept
        clock.Advance(TimeSpan.FromSeconds(0.5));
        Assert.Equal(60, s.Push(55)); // t=12.0: t=2 sample is exactly 10 s old, kept
        clock.Advance(TimeSpan.FromSeconds(0.001));
        Assert.Equal(55, s.Push(55)); // older than 10 s, dropped
    }

    [Fact]
    public void Smoother_ResetClears()
    {
        var clock = new FakeClock();
        var s = new PeakHoldSmoother(clock, TimeSpan.FromSeconds(10));
        s.Push(90);
        s.Reset();
        Assert.Equal(40, s.Push(40));
    }
}
