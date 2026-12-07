namespace Gust.Core.Ipc;

/// <summary>One whole <c>getHistory</c> reply: the samples (oldest first) and the column tables their rows are indexed by.</summary>
public sealed record HistoryReply(IReadOnlyList<HistoryChunkSample> Samples, IReadOnlyList<SeriesInfo> Readings, IReadOnlyList<SeriesInfo> Groups);

/// <summary>
/// Joins the <c>historyChunk</c> lines of one <c>getHistory</c> reply (spec §8 Logs: 24 h at one sample per
/// 10 s). Keeps at most <c>maxSamples</c>, dropping the oldest, so a misbehaving sender cannot grow it
/// without limit. Not thread-safe: the pipe client's reader uses it.
/// </summary>
public sealed class HistoryAssembler(int maxSamples = HistoryAssembler.DaySamples)
{
    /// <summary>24 hours at one sample every 10 s.</summary>
    public const int DaySamples = 8640;

    private readonly List<HistoryChunkSample> _samples = [];

    /// <summary>
    /// Adds one chunk; returns the whole reply once the final chunk arrives, else null. Every chunk carries the same column tables
    /// (the service takes them once per reply); the final chunk's are used.
    /// </summary>
    public HistoryReply? Add(HistoryChunk chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        _samples.AddRange(chunk.Samples);
        if (_samples.Count > maxSamples) _samples.RemoveRange(0, _samples.Count - maxSamples);
        if (!chunk.Final) return null;
        var all = _samples.ToArray();
        _samples.Clear();
        return new HistoryReply(all, chunk.Readings, chunk.Groups);
    }

    /// <summary>Drops a reply in progress (the connection ended).</summary>
    public void Reset() => _samples.Clear();
}
