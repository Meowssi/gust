using Gust.Core.Engine;
using Gust.Core.Sensors;
using Gust.Core.Settings;
using Gust.Core.Telemetry;

namespace Gust.Core.Tests.Engine;

public sealed partial class GustEngineTests
{
    private static TemperatureReading R(string key, double? c) => new("lhm|" + key, "Name " + key, c);

    private static void TempsWith(GustEngine e, params TemperatureReading[] readings) =>
        e.OnTemperatures(new TemperatureSnapshot(50, 45, true, [], false, true, readings));

    [Fact]
    public async Task Readings_History_ColumnsInFirstSeenOrder_ValuesByColumn()
    {
        var e = await Started(GustSettings.Default);
        TempsWith(e, R("a", 40), R("b", null)); // b has never read: no column yet
        await Tick(e);
        var (samples, readings, _) = e.GetHistoryWithColumns();
        Assert.Equal(["lhm|a"], readings.Select(r => r.Key));
        Assert.Equal([40.0], samples[^1].Readings!.ToArray());

        _clock.Advance(S(11)); // the t = 0 reads have left the 10 s average
        TempsWith(e, R("b", 30), R("a", 41));
        await Tick(e);
        (samples, readings, _) = e.GetHistoryWithColumns();
        Assert.Equal(["lhm|a", "lhm|b"], readings.Select(r => r.Key));
        Assert.Equal([41.0, 30.0], samples[^1].Readings!.ToArray());
        Assert.Equal([40.0], samples[0].Readings!.ToArray()); // older samples keep their shorter row
    }

    [Fact]
    public async Task Readings_OlderThan10s_AreNone()
    {
        var e = await Started(GustSettings.Default);
        TempsWith(e, R("a", 40));
        await Tick(e);
        _clock.Advance(S(11));
        await Tick(e);
        var (samples, _, _) = e.GetHistoryWithColumns();
        Assert.Equal([(double?)null], samples[^1].Readings!.ToArray());
        Assert.Null(e.BuildState().Readings[0].C);
    }

    [Fact]
    public async Task Readings_Capped64_InHistory_AllInTheLogRow()
    {
        var e = await Started(GustSettings.Default);
        TempsWith(e, [.. Enumerable.Range(0, 70).Select(i => R($"k{i:00}", 30 + i * 0.5))]);
        await Tick(e);
        var (samples, readings, _) = e.GetHistoryWithColumns();
        Assert.Equal(SeriesRegistry.MaxReadings, readings.Count);
        Assert.Equal(64, samples[^1].Readings!.Count);
        Assert.Equal(64, e.BuildState().Readings.Count);
        var row = e.LogRow();
        Assert.Equal(70, row.Readings.Count);
        Assert.Equal(64.5, row.Readings[^1].C);
    }

    [Fact]
    public async Task Readings_State_CarriesCurrentValues()
    {
        var e = await Started(GustSettings.Default);
        TempsWith(e, R("a", 40), R("b", 33.5));
        var s = e.BuildState();
        Assert.Equal(["Name a", "Name b"], s.Readings.Select(r => r.Name));
        Assert.Equal([40.0, 33.5], s.Readings.Select(r => r.C!.Value));
    }

    [Fact]
    public async Task History_GroupColumns_OnePerGroup_WithSpeed()
    {
        var e = await Started(GustSettings.Default);
        Temps(e);
        await Tick(e);
        var (samples, _, groups) = e.GetHistoryWithColumns();
        var state = e.BuildState();
        Assert.Equal(state.Groups.Select(g => g.Id), groups.Select(g => g.Key));
        Assert.Equal(state.Groups.Select(g => g.Name), groups.Select(g => g.Name));
        Assert.Equal(groups.Count, samples[^1].GroupRpm.Count);
        Assert.Equal(state.Groups.Select(g => (int?)g.TargetPercent), samples[^1].GroupPercent!);
    }

    [Fact]
    public async Task LogRow_ControlTemps_ReadingsAndGroups()
    {
        var e = await Started(GustSettings.Default);
        TempsWith(e, R("a", 40));
        var row = e.LogRow();
        Assert.Equal(50, row.CpuC);
        Assert.Equal(45, row.GpuC);
        Assert.Equal(40, row.Readings.Single().C);
        Assert.Equal(e.BuildState().Groups.Select(g => g.Id), row.Groups.Select(g => g.Id));

        _clock.Advance(S(11));
        row = e.LogRow();
        Assert.Null(row.CpuC);
        Assert.Null(row.Readings.Single().C);
        Assert.Equal("lhm|a", row.Readings.Single().Key); // the column stays, empty
    }

    [Fact]
    public async Task Readings_StateAndHistory_AreAverages_LogRowRaw()
    {
        var e = await Started(GustSettings.Default);
        TempsWith(e, R("a", 40));
        _clock.Advance(S(2));
        TempsWith(e, R("a", 50));
        await Tick(e);
        Assert.Equal(45.0, e.BuildState().Readings.Single().C);
        Assert.Equal([45.0], e.GetHistoryWithColumns().Samples[^1].Readings!.ToArray());
        Assert.Equal(50.0, e.LogRow().Readings.Single().C); // the CSV keeps single reads
    }
}
