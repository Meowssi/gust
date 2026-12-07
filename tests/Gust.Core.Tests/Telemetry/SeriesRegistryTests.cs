using Gust.Core.Ipc;
using Gust.Core.Telemetry;

namespace Gust.Core.Tests.Telemetry;

public class SeriesRegistryTests
{
    [Fact]
    public void Column_AppendsInFirstSeenOrder_AndKeepsColumns()
    {
        var r = new SeriesRegistry();
        Assert.Equal(0, r.Column("a", "A"));
        Assert.Equal(1, r.Column("b", "B"));
        Assert.Equal(0, r.Column("a", "A"));
        Assert.Equal([new SeriesInfo("a", "A"), new SeriesInfo("b", "B")], r.Items);
    }

    [Fact]
    public void Column_NameFollowsLatest()
    {
        var r = new SeriesRegistry();
        r.Column("a", "Old");
        Assert.Equal(0, r.Column("a", "New"));
        Assert.Equal("New", r.Items[0].Name);
    }

    [Fact]
    public void Column_Full_RefusesNewKeys_ButKeepsKnownOnes()
    {
        var r = new SeriesRegistry();
        for (var i = 0; i < SeriesRegistry.MaxReadings; i++) Assert.Equal(i, r.Column($"k{i}", $"K{i}"));
        Assert.Equal(64, r.Items.Count);
        Assert.Null(r.Column("extra", "Extra"));
        Assert.Null(r.Find("extra"));
        Assert.Equal(5, r.Column("k5", "K5"));
        Assert.Equal(64, r.Items.Count);
    }

    [Fact]
    public void Find_AddsNothing()
    {
        var r = new SeriesRegistry();
        Assert.Null(r.Find("a"));
        Assert.Empty(r.Items);
    }

    [Fact]
    public void Snapshot_IsACopy()
    {
        var r = new SeriesRegistry();
        r.Column("a", "A");
        var snap = r.Snapshot();
        r.Column("b", "B");
        Assert.Single(snap);
    }

    [Fact]
    public void Capacity_BelowOne_Throws() => Assert.Throws<ArgumentOutOfRangeException>(() => new SeriesRegistry(0));
}
