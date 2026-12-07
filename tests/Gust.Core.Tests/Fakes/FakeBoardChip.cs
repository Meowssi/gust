using Gust.Core.Devices.Board;

namespace Gust.Core.Tests.Fakes;

public sealed class FakeBoardChip : IBoardChip
{
    private readonly object _lock = new();
    public List<string> Calls { get; } = [];
    public List<BoardHeader> Headers { get; set; } = [new BoardHeader(1, "Pump Fan", 1807, true, 100, 0)];
    public volatile bool Throw;
    public volatile bool ThrowOnRefresh;
    /// <summary>When set, every chip call waits on it first.</summary>
    public ManualResetEventSlim? Block;
    public ManualResetEventSlim Entered { get; } = new(false);

    public string Id { get; init; } = "/lpc/fake/0";
    public string Name => "Fake";

    public int Count(string prefix) { lock (_lock) return Calls.Count(c => c.StartsWith(prefix)); }
    public string[] Snapshot() { lock (_lock) return [.. Calls]; }

    private void Enter(string call)
    {
        lock (_lock) Calls.Add(call);
        Entered.Set();
        Block?.Wait();
        if (Throw) throw new InvalidOperationException("fake chip failure");
    }

    public IReadOnlyList<BoardHeader> Refresh() { Enter("Refresh"); if (ThrowOnRefresh) throw new InvalidOperationException("refresh"); return Headers.ToList(); }
    public void SetSoftware(int index, int percent) => Enter($"SetSoftware({index},{percent})");
    public void SetDefault(int index) => Enter($"SetDefault({index})");
}
