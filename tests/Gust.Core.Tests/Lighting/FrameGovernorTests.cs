using Gust.Core.Lighting;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Lighting;

public class FrameGovernorTests
{
    private static void Run(FrameGovernor g, FakeClock clock, double cpu, int seconds)
    {
        for (var i = 0; i < seconds; i++)
        {
            g.ReportCpu(cpu);
            clock.Advance(TimeSpan.FromSeconds(1));
        }
    }

    [Fact]
    public void Governor_StartsAt20()
    {
        var g = new FrameGovernor(new FakeClock());
        Assert.Equal(20, g.FramesPerSecond);
        g.ReportCpu(double.NaN); // ignored, never throws or moves the level
        g.ReportCpu(double.PositiveInfinity);
        Assert.Equal(20, g.FramesPerSecond);
    }

    [Fact]
    public void Governor_HighCpu_StepsDownTo10Floor()
    {
        var clock = new FakeClock();
        var g = new FrameGovernor(clock);
        Run(g, clock, 5, 10); // reports at 0..9 s: window not yet a full 10 s
        Assert.Equal(20, g.FramesPerSecond);
        g.ReportCpu(double.NaN); // ignored: must not poison the average
        Run(g, clock, 5, 1); // report at 10 s: exactly 10 s since the first sample
        Assert.Equal(15, g.FramesPerSecond);
        Run(g, clock, 5, 10); // samples were cleared at the step: needs a fresh 10 s
        Assert.Equal(15, g.FramesPerSecond);
        Run(g, clock, 5, 1);
        Assert.Equal(10, g.FramesPerSecond);
        Run(g, clock, 5, 30);
        Assert.Equal(10, g.FramesPerSecond);

        // Cadence independent: reports 20 s apart still step once 10 s have elapsed.
        var clock2 = new FakeClock();
        var slow = new FrameGovernor(clock2);
        slow.ReportCpu(5);
        clock2.Advance(TimeSpan.FromSeconds(20));
        slow.ReportCpu(5);
        Assert.Equal(15, slow.FramesPerSecond);
    }

    [Fact]
    public void Governor_LowCpu_StepsBackUp()
    {
        var clock = new FakeClock();
        var g = new FrameGovernor(clock);
        Run(g, clock, 5, 11);
        Run(g, clock, 5, 11);
        Assert.Equal(10, g.FramesPerSecond);
        Run(g, clock, 0.1, 60); // reports at 0..59 s
        Assert.Equal(10, g.FramesPerSecond);
        Run(g, clock, 0.1, 1); // report at 60 s
        Assert.Equal(15, g.FramesPerSecond);
        Run(g, clock, 0.1, 60);
        Assert.Equal(15, g.FramesPerSecond);
        Run(g, clock, 0.1, 1);
        Assert.Equal(20, g.FramesPerSecond);
        Run(g, clock, 0.1, 130);
        Assert.Equal(20, g.FramesPerSecond);
    }
}
