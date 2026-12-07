using Gust.Core.Ipc;

namespace Gust.Core.Tray;

/// <summary>
/// The window graph's data: the service's history (from <c>getHistory</c>), then one sample appended from
/// <c>state</c> every 10 s. Holds at most 24 hours (measured back from the newest sample) and at most
/// <see cref="MaxSamples"/> samples. Not thread-safe: the UI thread owns it.
/// </summary>
public sealed class TrayHistory
{
    public const int MaxSamples = HistoryAssembler.DaySamples;
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    private readonly List<HistoryChunkSample> _samples = [];

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<HistoryChunkSample> Samples => _samples;

    public void Replace(IEnumerable<HistoryChunkSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        _samples.Clear();
        _samples.AddRange(samples);
        Trim();
    }

    public void Append(HistoryChunkSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        _samples.Add(sample);
        Trim();
    }

    public void Clear() => _samples.Clear();

    private void Trim()
    {
        if (_samples.Count == 0) return;
        var cutoff = _samples[^1].Utc - Window;
        var old = 0;
        while (old < _samples.Count && _samples[old].Utc < cutoff) old++;
        if (_samples.Count - old > MaxSamples) old = _samples.Count - MaxSamples;
        if (old > 0) _samples.RemoveRange(0, old);
    }
}
