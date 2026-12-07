using Gust.Core.Ipc;
using Gust.Core.Telemetry;

namespace Gust.Core.Tray;

/// <summary>
/// The window graph's own column tables (readings and groups), append-only for the window's life. The service's history reply and the
/// live samples made from each state are mapped into them by key, so every sample the graph holds is indexed the same way, even after
/// the service restarted with its columns in another order. Not thread-safe: the UI thread owns it.
/// </summary>
public sealed class ChartColumns
{
    public SeriesRegistry Readings { get; } = new();
    public SeriesRegistry Groups { get; } = new();

    /// <summary>The reply's samples, their readings and group speeds moved into this table's columns (a column it has no room for is dropped).</summary>
    public List<HistoryChunkSample> Map(HistoryReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var readings = reply.Readings.Select(r => Readings.Column(r.Key, r.Name)).ToArray();
        var groups = reply.Groups.Select(g => Groups.Column(g.Key, g.Name)).ToArray();
        return [.. reply.Samples.Select(s => Map(s, readings, groups))];
    }

    private HistoryChunkSample Map(HistoryChunkSample s, int?[] readings, int?[] groups)
    {
        var values = new double?[Readings.Items.Count];
        for (var i = 0; i < s.Readings.Count && i < readings.Length; i++)
            if (readings[i] is { } col) values[col] = Finite(s.Readings[i]);
        var rpm = new int[Groups.Items.Count];
        for (var i = 0; i < s.AvgRpm.Count && i < groups.Length; i++)
            if (groups[i] is { } col) rpm[col] = s.AvgRpm[i];
        return s with { Readings = values, AvgRpm = rpm };
    }

    /// <summary>
    /// One live sample from a state, indexed by this table's columns: CPU and GPU, every reading's value, and each group's average rpm by
    /// the service's rule (<see cref="GroupAverages"/>).
    /// </summary>
    public HistoryChunkSample SampleFrom(State state, DateTimeOffset utc)
    {
        ArgumentNullException.ThrowIfNull(state);
        var cols = state.Readings.Select(r => (Col: Readings.Column(r.Key, r.Name), r.C)).ToList();
        var averages = GroupAverages.From(state);
        var groupCols = state.Groups.Select(g => (Col: Groups.Column(g.Id, g.Name), Rpm: averages.GetValueOrDefault(g.Id))).ToList();
        var values = new double?[Readings.Items.Count];
        foreach (var (col, c) in cols)
            if (col is { } i) values[i] = Finite(c);
        var rpm = new int[Groups.Items.Count];
        foreach (var (col, r) in groupCols)
            if (col is { } i) rpm[i] = r;
        return new HistoryChunkSample(utc, Finite(state.CpuC), Finite(state.GpuC), rpm, values);
    }

    private static double? Finite(double? c) => c is { } v && double.IsFinite(v) ? v : null;
}
