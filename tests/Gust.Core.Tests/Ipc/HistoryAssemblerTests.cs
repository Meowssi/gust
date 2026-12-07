using Gust.Core.Ipc;

namespace Gust.Core.Tests.Ipc;

public class HistoryAssemblerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 0, 0, 0, TimeSpan.Zero);

    private static HistoryChunkSample S(int i) => new(T0.AddSeconds(10 * i), 40 + i, 30, [1000], []);

    private static HistoryChunk Chunk(int from, int count, bool final) =>
        new(MessageCodec.ProtocolVersion, Enumerable.Range(from, count).Select(S).ToList(), final,
            [new SeriesInfo("lhm|a", "A")], [new SeriesInfo("case", "Case fans")]);

    [Fact]
    public void Assembler_ReplyCarriesTheColumns()
    {
        var reply = new HistoryAssembler().Add(Chunk(0, 1, final: true));
        Assert.NotNull(reply);
        Assert.Equal([new SeriesInfo("lhm|a", "A")], reply.Readings);
        Assert.Equal([new SeriesInfo("case", "Case fans")], reply.Groups);
    }

    /// <summary>The sample numbers, read back from the timestamps (the reply must be complete).</summary>
    private static int[] Ids(HistoryReply? reply)
    {
        Assert.NotNull(reply);
        return reply.Samples.Select(s => (int)((s.Utc - T0).TotalSeconds / 10)).ToArray();
    }

    [Fact]
    public void Assembler_CollectsChunksUntilFinal_ThenStartsOver()
    {
        var a = new HistoryAssembler();
        Assert.Null(a.Add(Chunk(0, 3, final: false)));
        Assert.Null(a.Add(Chunk(3, 2, final: false)));
        Assert.Equal([0, 1, 2, 3, 4, 5], Ids(a.Add(Chunk(5, 1, final: true))));

        Assert.Equal([100], Ids(a.Add(Chunk(100, 1, final: true))));
    }

    [Fact]
    public void Assembler_KeepsAtMostMax_NewestWin_ResetDropsPartial()
    {
        var a = new HistoryAssembler(maxSamples: 4);
        Assert.Null(a.Add(Chunk(0, 3, final: false)));
        Assert.Equal([2, 3, 4, 5], Ids(a.Add(Chunk(3, 3, final: true))));

        Assert.Null(a.Add(Chunk(10, 2, final: false)));
        a.Reset();
        Assert.Equal([20], Ids(a.Add(Chunk(20, 1, final: true))));
        Assert.Equal(8640, HistoryAssembler.DaySamples);
    }
}
