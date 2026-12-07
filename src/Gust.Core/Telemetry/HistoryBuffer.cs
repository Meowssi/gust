namespace Gust.Core.Telemetry;

/// <summary>
/// One 10-second history sample (spec §8). <paramref name="GroupRpm"/> and <paramref name="GroupPercent"/> follow the engine's group
/// columns, <paramref name="Readings"/> its reading columns (<see cref="SeriesRegistry"/>); each list may be shorter than its columns
/// (columns first seen later). <paramref name="GroupPercent"/> is the speed Gust set the group to.
/// </summary>
public sealed record HistorySample(DateTimeOffset Utc, double? CpuC, double? GpuC, IReadOnlyList<int> GroupRpm,
    IReadOnlyList<double?>? Readings = null, IReadOnlyList<int?>? GroupPercent = null);

public sealed class HistoryBuffer
{
    private readonly HistorySample[] _ring;
    private readonly object _lock = new();
    private int _start;
    private int _count;

    public HistoryBuffer(int capacity = 8640)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _ring = new HistorySample[capacity];
    }

    public void Add(HistorySample s)
    {
        lock (_lock)
        {
            if (_count < _ring.Length)
                _ring[(_start + _count++) % _ring.Length] = s;
            else
            {
                _ring[_start] = s;
                _start = (_start + 1) % _ring.Length;
            }
        }
    }

    /// <summary>A copy, oldest first.</summary>
    public IReadOnlyList<HistorySample> Snapshot()
    {
        lock (_lock)
        {
            var result = new HistorySample[_count];
            for (var i = 0; i < _count; i++) result[i] = _ring[(_start + i) % _ring.Length];
            return result;
        }
    }
}
