using Gust.Core.Lighting;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Lighting;

public sealed class CpuMeterTests
{
    [Fact]
    public void Sample_TooSoon_IsNaN_ThenMachinePercentOverTheWholeWindow()
    {
        var clock = new FakeClock();
        var cpu = TimeSpan.Zero;
        var meter = new CpuMeter(clock, () => cpu, processorCount: 8);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        cpu += TimeSpan.FromMilliseconds(1);
        Assert.True(double.IsNaN(meter.Sample())); // microseconds of wall time: no figure, baseline kept

        clock.Advance(TimeSpan.FromMilliseconds(999));
        cpu += TimeSpan.FromMilliseconds(79);
        Assert.Equal(1.0, meter.Sample(), 6); // 80 ms CPU / (1 s x 8) = 1%

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(0.0, meter.Sample(), 6); // a new window from the last sample
    }
}
