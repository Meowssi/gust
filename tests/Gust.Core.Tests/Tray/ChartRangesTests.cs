using Gust.Core.Ipc;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Tray;

public class ChartRangesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static HistoryChunkSample At(TimeSpan offset, double? cpu = 50, double? gpu = 40) => new(T0 + offset, cpu, gpu, [1600], []);

    [Theory]
    [InlineData(ChartRange.Live, 5)]
    [InlineData(ChartRange.Minutes30, 30)]
    [InlineData(ChartRange.Hour1, 60)]
    [InlineData(ChartRange.Hours24, 1440)]
    public void Span_IsTheRangeInMinutes(ChartRange r, int minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), ChartRanges.Span(r));

    [Fact]
    public void All_ListsEveryRangeOnceInPickerOrder()
    {
        Assert.Equal([ChartRange.Live, ChartRange.Minutes30, ChartRange.Hour1, ChartRange.Hours24], ChartRanges.All);
        Assert.Equal(Enum.GetValues<ChartRange>().Length, ChartRanges.All.Count);
        foreach (var r in ChartRanges.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(ChartRanges.Label(r)));
            Assert.False(string.IsNullOrWhiteSpace(ChartRanges.StartLabel(r)));
        }
    }

    [Fact]
    public void GapBreak_LiveIsTighterThanHistory()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), ChartRanges.GapBreak(ChartRange.Live));
        Assert.Equal(TimeSpan.FromSeconds(30), ChartRanges.GapBreak(ChartRange.Hour1));
    }

    [Fact]
    public void Visible_KeepsOnlyTheSpanEndingNow_BothEndsIncluded()
    {
        var now = T0 + TimeSpan.FromMinutes(60);
        var samples = new[]
        {
            At(TimeSpan.FromMinutes(29)), // 31 min before now: outside 30 min
            At(TimeSpan.FromMinutes(30)), // exactly 30 min before now: inside
            At(TimeSpan.FromMinutes(59)),
            At(TimeSpan.FromMinutes(60)), // now: inside
            At(TimeSpan.FromMinutes(61)), // after now: outside
        };
        var visible = ChartRanges.Visible(samples, now, ChartRange.Minutes30);
        Assert.Equal([samples[1], samples[2], samples[3]], visible);
    }

    [Fact]
    public void Peak_IgnoresMissingAndNonFiniteReadings()
    {
        var samples = new[]
        {
            At(TimeSpan.Zero, 70, null),
            At(TimeSpan.FromSeconds(1), double.NaN, 55),
            At(TimeSpan.FromSeconds(2), 99, double.PositiveInfinity),
            At(TimeSpan.FromSeconds(3), 80, 60),
        };
        Assert.Equal((99.0, 60.0), ChartRanges.Peak(samples));
        Assert.Equal(((double?)null, (double?)null), ChartRanges.Peak([At(TimeSpan.Zero, null, null)]));
        Assert.Equal(((double?)null, (double?)null), ChartRanges.Peak([]));
    }

    [Theory]
    [InlineData("Live", true, ChartRange.Live)]
    [InlineData("Hours24", true, ChartRange.Hours24)]
    [InlineData("hours24", false, ChartRange.Live)]
    [InlineData("7", false, ChartRange.Live)]
    [InlineData("", false, ChartRange.Live)]
    [InlineData(null, false, ChartRange.Live)]
    public void TryParse_OnlyKnownNames(string? text, bool ok, ChartRange expected)
    {
        Assert.Equal(ok, ChartRanges.TryParse(text, out var r));
        if (ok) Assert.Equal(expected, r);
    }

    [Fact]
    public void LiveHistory_KeepsFiveMinutes()
    {
        var live = new LiveHistory();
        for (var s = 0; s <= 400; s++) live.Append(At(TimeSpan.FromSeconds(s)));
        Assert.Equal(T0 + TimeSpan.FromSeconds(100), live.Samples[0].Utc);
        Assert.Equal(T0 + TimeSpan.FromSeconds(400), live.Samples[^1].Utc);
        Assert.Equal(301, live.Samples.Count);
    }

    [Fact]
    public void LiveHistory_ClockGoingBack_StartsOver()
    {
        var live = new LiveHistory();
        live.Append(At(TimeSpan.FromSeconds(10)));
        live.Append(At(TimeSpan.FromSeconds(11)));
        live.Append(At(TimeSpan.FromSeconds(5)));
        Assert.Single(live.Samples);
        Assert.Equal(T0 + TimeSpan.FromSeconds(5), live.Samples[0].Utc);
    }
}
