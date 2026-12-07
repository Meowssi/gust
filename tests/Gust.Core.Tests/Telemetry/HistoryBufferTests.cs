using Gust.Core.Telemetry;

namespace Gust.Core.Tests.Telemetry;

public class HistoryBufferTests
{
    [Fact]
    public void History_DropsOldestBeyondCapacity()
    {
        var buf = new HistoryBuffer(3);
        for (var i = 1; i <= 5; i++)
            buf.Add(new HistorySample(DateTimeOffset.UnixEpoch.AddSeconds(i), i, null, [i]));
        var snap = buf.Snapshot();
        Assert.Equal([3.0, 4.0, 5.0], snap.Select(s => s.CpuC!.Value));
    }
}
