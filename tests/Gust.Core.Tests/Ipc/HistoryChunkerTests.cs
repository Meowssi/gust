using System.Text;
using Gust.Core.Ipc;
using Gust.Core.Telemetry;

namespace Gust.Core.Tests.Ipc;

public sealed class HistoryChunkerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static List<HistorySample> Samples(int count, int controllers) =>
        Enumerable.Range(0, count)
            .Select(i => new HistorySample(T0.AddSeconds(10 * i), 40.5 + i % 7, null, Enumerable.Repeat(1234567, controllers).ToList()))
            .ToList();

    private static List<HistoryChunk> Decode(IReadOnlyList<string> lines) =>
        lines.Select(l =>
        {
            Assert.True(Encoding.UTF8.GetByteCount(l) <= MessageCodec.MaxLineBytes);
            var m = MessageCodec.Decode(l, out var error);
            Assert.True(m is HistoryChunk, error);
            return (HistoryChunk)m!;
        }).ToList();

    [Fact]
    public void Lines_SplitsBy200_LastOnlyIsFinal_EmptyIsOneFinalLine()
    {
        var chunks = Decode(HistoryChunker.Lines(Samples(450, 2)));
        Assert.Equal([200, 200, 50], chunks.Select(c => c.Samples.Count));
        Assert.Equal([false, false, true], chunks.Select(c => c.Final));
        Assert.Equal(T0.AddSeconds(10 * 449), chunks[2].Samples[^1].Utc);

        var empty = Decode(HistoryChunker.Lines([]));
        Assert.Single(empty);
        Assert.Empty(empty[0].Samples);
        Assert.True(empty[0].Final);
    }

    [Fact]
    public void Lines_WideSamples_SplitBelowMaxLineBytes_KeepEverySampleInOrder()
    {
        var samples = Samples(450, 60); // 200 of these would be far over 64 KB
        var chunks = Decode(HistoryChunker.Lines(samples));
        Assert.True(chunks.Count > 3);
        Assert.All(chunks, c => Assert.InRange(c.Samples.Count, 1, 200));
        Assert.Equal(samples.Select(s => s.Utc), chunks.SelectMany(c => c.Samples).Select(s => s.Utc));
        Assert.Equal(chunks.Count - 1, chunks.FindIndex(c => c.Final));
    }

    [Fact]
    public void Lines_SampleTooBigForAnyLine_IsLeftOut()
    {
        var samples = Samples(3, 2);
        samples[1] = samples[1] with { GroupRpm = Enumerable.Repeat(1234567, 10000).ToList() };
        var chunks = Decode(HistoryChunker.Lines(samples));
        Assert.Equal([samples[0].Utc, samples[2].Utc], chunks.SelectMany(c => c.Samples).Select(s => s.Utc));
        Assert.True(chunks[^1].Final);
    }
}
