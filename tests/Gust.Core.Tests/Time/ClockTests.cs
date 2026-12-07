using Gust.Core.Time;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Time;

public class ClockTests
{
    [Fact]
    public void SystemClock_NowIsMonotonic()
    {
        var clock = new SystemClock();
        var first = clock.Now;
        var second = clock.Now;
        Assert.True(second >= first);
    }

    [Fact]
    public void FakeClock_AdvanceMovesNow()
    {
        var clock = new FakeClock();
        var before = clock.Now;
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(TimeSpan.FromSeconds(5), clock.Now - before);
    }
}
