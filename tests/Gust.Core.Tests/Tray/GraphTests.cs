using Gust.Core.Ipc;
using Gust.Core.Tests.Fakes;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Tray;

public class GraphTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    private static HistoryChunkSample At(TimeSpan offset, params int[] rpm) => new(T0 + offset, 50, 40, rpm, []);

    [Fact]
    public void Scale_RpmAxisRoundsUpTo500_AtLeast500()
    {
        Assert.Equal(500, GraphScale.RpmAxisMax([]));
        Assert.Equal(500, GraphScale.RpmAxisMax([At(TimeSpan.Zero, 0, 0)]));
        Assert.Equal(2000, GraphScale.RpmAxisMax([At(TimeSpan.Zero, 1529, 0), At(TimeSpan.FromSeconds(10), 1720)]));
        Assert.Equal(1500, GraphScale.RpmAxisMax([At(TimeSpan.Zero, 1500)]));
    }

    [Fact]
    public void History_Keeps24HoursAndCapsCount()
    {
        var h = new TrayHistory();
        h.Replace([At(TimeSpan.FromHours(-30), 1), At(TimeSpan.FromHours(-23), 2), At(TimeSpan.Zero, 3)]);
        Assert.Equal([2, 3], h.Samples.Select(s => s.AvgRpm[0]));

        h.Append(At(TimeSpan.FromHours(1.5), 4)); // the -23 h sample is now 24.5 h old
        Assert.Equal([3, 4], h.Samples.Select(s => s.AvgRpm[0]));

        var many = new TrayHistory();
        for (var i = 0; i < TrayHistory.MaxSamples + 50; i++) many.Append(At(TimeSpan.FromSeconds(i), i));
        Assert.Equal(TrayHistory.MaxSamples, many.Samples.Count);
        Assert.Equal(50, many.Samples[0].AvgRpm[0]);
        Assert.Equal(8640, TrayHistory.MaxSamples);

        many.Clear();
        Assert.Empty(many.Samples);
    }
}
