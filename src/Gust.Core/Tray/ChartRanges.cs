using Gust.Core.Ipc;

namespace Gust.Core.Tray;

/// <summary>How far back the window's graph looks.</summary>
public enum ChartRange
{
    /// <summary>Last 5 minutes, one sample per second from the live state.</summary>
    Live,
    Minutes30,
    Hour1,
    Hours24,
}

/// <summary>The graph's ranges: their spans, names, what is visible in each, and the peak in view.</summary>
public static class ChartRanges
{
    public static IReadOnlyList<ChartRange> All { get; } = [ChartRange.Live, ChartRange.Minutes30, ChartRange.Hour1, ChartRange.Hours24];

    public static TimeSpan Span(ChartRange r) => r switch
    {
        ChartRange.Live => TimeSpan.FromMinutes(5),
        ChartRange.Minutes30 => TimeSpan.FromMinutes(30),
        ChartRange.Hour1 => TimeSpan.FromHours(1),
        ChartRange.Hours24 => TimeSpan.FromHours(24),
        _ => throw new ArgumentOutOfRangeException(nameof(r)),
    };

    /// <summary>The picker's text.</summary>
    public static string Label(ChartRange r) => r switch
    {
        ChartRange.Live => "Live",
        ChartRange.Minutes30 => "30 min",
        ChartRange.Hour1 => "1 hour",
        ChartRange.Hours24 => "24 hours",
        _ => throw new ArgumentOutOfRangeException(nameof(r)),
    };

    /// <summary>Text for the left end of the time axis.</summary>
    public static string StartLabel(ChartRange r) => r switch
    {
        ChartRange.Live => "5 min ago",
        ChartRange.Minutes30 => "30 min ago",
        ChartRange.Hour1 => "1 hour ago",
        ChartRange.Hours24 => "24 hours ago",
        _ => throw new ArgumentOutOfRangeException(nameof(r)),
    };

    /// <summary>
    /// A gap between samples longer than this breaks the line (PC asleep, service restarting): live samples come
    /// every second, history samples every 10 s.
    /// </summary>
    public static TimeSpan GapBreak(ChartRange r) => r == ChartRange.Live ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(30);

    /// <summary>The samples from <paramref name="now"/> minus the span up to <paramref name="now"/>, oldest first.</summary>
    public static IReadOnlyList<HistoryChunkSample> Visible(IReadOnlyList<HistoryChunkSample> samples, DateTimeOffset now, ChartRange r)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var from = now - Span(r);
        return samples.Where(s => s.Utc >= from && s.Utc <= now).ToList();
    }

    /// <summary>The hottest CPU and GPU readings among the samples (null where none read).</summary>
    public static (double? Cpu, double? Gpu) Peak(IEnumerable<HistoryChunkSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        double? cpu = null, gpu = null;
        foreach (var s in samples)
        {
            if (s.CpuC is { } c && double.IsFinite(c) && (cpu is null || c > cpu)) cpu = c;
            if (s.GpuC is { } g && double.IsFinite(g) && (gpu is null || g > gpu)) gpu = g;
        }
        return (cpu, gpu);
    }

    /// <summary>Reads a saved range name; anything unknown is false (the caller keeps its default).</summary>
    public static bool TryParse(string? text, out ChartRange range) =>
        Enum.TryParse(text, ignoreCase: false, out range) && Enum.IsDefined(range);
}

/// <summary>
/// The live graph's data: one sample per state (about one a second), the last 5 minutes only. Lives in the window
/// and goes with it when the window closes. Not thread-safe: the UI thread owns it.
/// </summary>
public sealed class LiveHistory
{
    private readonly List<HistoryChunkSample> _samples = [];

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<HistoryChunkSample> Samples => _samples;

    public void Append(HistoryChunkSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (_samples.Count > 0 && sample.Utc < _samples[^1].Utc) _samples.Clear(); // the clock went back: start over
        _samples.Add(sample);
        var cutoff = sample.Utc - ChartRanges.Span(ChartRange.Live);
        var old = 0;
        while (old < _samples.Count && _samples[old].Utc < cutoff) old++;
        if (old > 0) _samples.RemoveRange(0, old);
    }

    public void Clear() => _samples.Clear();
}
