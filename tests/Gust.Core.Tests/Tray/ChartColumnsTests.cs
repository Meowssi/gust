using Gust.Core.Control;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Tests.Fakes;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Tray;

public class ChartColumnsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static State StateWith(params ReadingState[] readings)
    {
        var s = TestStates.Basic();
        return s with
        {
            CpuC = 61.5,
            GpuC = double.NaN,
            Controllers =
            [
                TestStates.Controller("a", TestStates.Port(1, 1500), TestStates.Port(2, 1602), TestStates.Port(3, 0, noFan: true), TestStates.Port(4, null)),
            ],
            Groups = [TestStates.Group("case", "Case fans", GroupKind.Case, FanMode.Manual, 70, "tt|a|1", "tt|a|2", "tt|a|3", "tt|a|4"), .. s.Groups.Skip(1)],
            Readings = readings,
        };
    }

    [Fact]
    public void SampleFrom_CpuGpu_GroupAverages_ReadingsByColumn()
    {
        var cols = new ChartColumns();
        var sample = cols.SampleFrom(StateWith(new ReadingState("lhm|a", "A", 40), new ReadingState("lhm|b", "B", null)), T0);
        Assert.Equal(T0, sample.Utc);
        Assert.Equal(61.5, sample.CpuC);
        Assert.Null(sample.GpuC); // not finite
        Assert.Equal(["case", "pump", "gpu"], cols.Groups.Items.Select(g => g.Key));
        Assert.Equal([1551, 0, 0], sample.AvgRpm);
        Assert.Equal(["lhm|a", "lhm|b"], cols.Readings.Items.Select(r => r.Key));
        Assert.Equal([40.0, null], sample.Readings);
    }

    [Fact]
    public void Map_ReordersTheServiceColumnsIntoOurs()
    {
        var cols = new ChartColumns();
        cols.SampleFrom(StateWith(new ReadingState("lhm|a", "A", 40), new ReadingState("lhm|b", "B", 30)), T0);
        // The service restarted and saw b first, then a new c; its groups came in another order too.
        var reply = new HistoryReply(
            [new HistoryChunkSample(T0, 50, 40, [1800, 1200], [31, 41, 51])],
            [new SeriesInfo("lhm|b", "B"), new SeriesInfo("lhm|a", "A"), new SeriesInfo("lhm|c", "C")],
            [new SeriesInfo("pump", "Pump"), new SeriesInfo("case", "Case fans")]);
        var mapped = cols.Map(reply).Single();
        Assert.Equal(["lhm|a", "lhm|b", "lhm|c"], cols.Readings.Items.Select(r => r.Key));
        Assert.Equal([41.0, 31.0, 51.0], mapped.Readings);
        Assert.Equal([1200, 1800, 0], mapped.AvgRpm); // case, pump, gpu
    }

    [Fact]
    public void Map_ShortRows_LeaveLaterColumnsEmpty()
    {
        var cols = new ChartColumns();
        var reply = new HistoryReply(
            [new HistoryChunkSample(T0, 50, 40, [1000], [20]), new HistoryChunkSample(T0.AddSeconds(10), 50, 40, [1000, 900], [21, 22])],
            [new SeriesInfo("lhm|a", "A"), new SeriesInfo("lhm|b", "B")],
            [new SeriesInfo("case", "Case fans"), new SeriesInfo("pump", "Pump")]);
        var mapped = cols.Map(reply);
        Assert.Equal([20.0, null], mapped[0].Readings);
        Assert.Equal([1000, 0], mapped[0].AvgRpm);
        Assert.Equal([21.0, 22.0], mapped[1].Readings);
    }
}
