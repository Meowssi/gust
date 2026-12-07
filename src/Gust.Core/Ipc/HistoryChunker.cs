using System.Text;
using Gust.Core.Telemetry;

namespace Gust.Core.Ipc;

/// <summary>
/// The service's answer to <c>getHistory</c>: every sample, oldest first, as encoded <c>historyChunk</c> lines that
/// the codec accepts: at most 200 samples and at most <see cref="MessageCodec.MaxLineBytes"/> bytes each. A chunk
/// that would be too long is halved until it fits; a single sample too long for any line is left out. Only the
/// last line has <c>final: true</c>; no samples gives one empty final line.
/// </summary>
public static class HistoryChunker
{
    public const int MaxSamplesPerLine = 200;

    /// <param name="readings">The reading columns; every line carries them.</param>
    /// <param name="groups">The group columns; every line carries them.</param>
    public static IReadOnlyList<string> Lines(IReadOnlyList<HistorySample> samples, IReadOnlyList<SeriesInfo>? readings = null, IReadOnlyList<SeriesInfo>? groups = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        readings ??= [];
        groups ??= [];
        var chunks = new List<List<HistoryChunkSample>>();
        var i = 0;
        var size = MaxSamplesPerLine; // starts each chunk at the last size that fitted, so it is not re-encoded from 200 every time
        while (i < samples.Count)
        {
            var n = Math.Min(size, samples.Count - i);
            while (true)
            {
                var chunk = samples.Skip(i).Take(n).Select(ToChunkSample).ToList();
                if (Fits(chunk, readings, groups)) { chunks.Add(chunk); size = n; break; }
                if (n == 1) break; // one sample too long for any line: left out
                n /= 2;
            }
            i += n;
        }
        if (chunks.Count == 0) chunks.Add([]);
        return chunks.Select((c, k) => Encode(c, final: k == chunks.Count - 1, readings, groups)).ToList();
    }

    private static HistoryChunkSample ToChunkSample(HistorySample s) => new(s.Utc, s.CpuC, s.GpuC, s.GroupRpm, s.Readings ?? []);

    /// <summary>Measured with final: false, the longer of the two spellings.</summary>
    private static bool Fits(List<HistoryChunkSample> chunk, IReadOnlyList<SeriesInfo> readings, IReadOnlyList<SeriesInfo> groups) =>
        Encoding.UTF8.GetByteCount(Encode(chunk, final: false, readings, groups)) <= MessageCodec.MaxLineBytes;

    private static string Encode(List<HistoryChunkSample> chunk, bool final, IReadOnlyList<SeriesInfo> readings, IReadOnlyList<SeriesInfo> groups) =>
        MessageCodec.Encode(new HistoryChunk(MessageCodec.ProtocolVersion, chunk, final, readings, groups));
}
