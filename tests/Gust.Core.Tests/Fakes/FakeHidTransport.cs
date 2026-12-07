using System.Diagnostics;
using Gust.Core.Devices;

namespace Gust.Core.Tests.Fakes;

/// <summary>One scripted read outcome: a reply (Data), or a Failed or Stuck read, available DelayMs after its write.</summary>
public sealed record FakeRead(ReadResultKind Kind, byte[]? Data, int DelayMs)
{
    public static FakeRead Reply(byte[] data, int delayMs = 0) => new(ReadResultKind.Data, data, delayMs);
    public static FakeRead Failed(int delayMs = 0) => new(ReadResultKind.Failed, null, delayMs);
    public static FakeRead Stuck(int delayMs = 0) => new(ReadResultKind.Stuck, null, delayMs);
}

/// <summary>What one write does: its result, the reads it schedules, and an optional gate that holds the write mid-call.</summary>
public sealed class FakeWriteScript
{
    public bool Ok { get; init; } = true;
    public IReadOnlyList<FakeRead> Reads { get; init; } = [];
    public ManualResetEventSlim? Hold { get; init; }

    /// <summary>Set when the write using this script has started (before any hold).</summary>
    public ManualResetEventSlim Entered { get; } = new(false);
}

/// <summary>
/// Scriptable, thread-safe HID transport. Each write takes the next queued script; with none queued it
/// succeeds and schedules whatever <see cref="Responder"/> returns. Reads return scheduled outcomes in
/// arrival order, in real time; a read with nothing due waits up to its timeout. Flush drops replies
/// that have already arrived (like a real input buffer), not ones still on their way.
/// </summary>
public sealed class FakeHidTransport : IHidTransport
{
    private sealed record Pending(long DueTicks, long Seq, FakeRead Read);

    private readonly object _lock = new();
    private readonly Queue<FakeWriteScript> _scripts = new();
    private readonly List<Pending> _pending = [];
    private readonly List<byte[]> _writes = [];
    private readonly List<string> _calls = [];
    private long _seq;
    private int _flushCount;
    private int _readCount;
    private bool _disposed;

    /// <summary>Replies for writes that have no script. Null means no replies.</summary>
    public Func<byte[], IReadOnlyList<FakeRead>>? Responder { get; set; }

    public FakeWriteScript ScriptWrite(bool ok = true, ManualResetEventSlim? hold = null, params FakeRead[] reads)
    {
        var s = new FakeWriteScript { Ok = ok, Hold = hold, Reads = reads };
        lock (_lock) _scripts.Enqueue(s);
        return s;
    }

    public FakeWriteScript ScriptWrite(params FakeRead[] reads) => ScriptWrite(true, null, reads);

    /// <summary>Every write attempt, in order, including failed ones.</summary>
    public IReadOnlyList<byte[]> Writes { get { lock (_lock) return _writes.ToArray(); } }

    /// <summary>Call order: "flush", "write", "read".</summary>
    public IReadOnlyList<string> Calls { get { lock (_lock) return _calls.ToArray(); } }

    public int WriteCount { get { lock (_lock) return _writes.Count; } }
    public int FlushCount { get { lock (_lock) return _flushCount; } }
    public int ReadCount { get { lock (_lock) return _readCount; } }
    public bool IsDisposed { get { lock (_lock) return _disposed; } }

    public bool Write(ReadOnlySpan<byte> report)
    {
        var copy = report.ToArray();
        FakeWriteScript? script;
        lock (_lock)
        {
            _calls.Add("write");
            _writes.Add(copy);
            script = _scripts.Count > 0 ? _scripts.Dequeue() : null;
        }

        script?.Entered.Set();
        script?.Hold?.Wait();

        lock (_lock)
        {
            if (_disposed) return false;
            bool ok = script?.Ok ?? true;
            if (!ok) return false;
            var reads = script?.Reads ?? Responder?.Invoke(copy) ?? [];
            long now = Stopwatch.GetTimestamp();
            foreach (var r in reads)
                _pending.Add(new Pending(now + MsToTicks(r.DelayMs), _seq++, r));
            Monitor.PulseAll(_lock);
            return true;
        }
    }

    public ReadResult Read(Span<byte> buffer, int timeoutMs)
    {
        lock (_lock)
        {
            _readCount++;
            _calls.Add("read");
            long deadline = Stopwatch.GetTimestamp() + MsToTicks(timeoutMs);
            while (true)
            {
                if (_disposed) return new ReadResult(ReadResultKind.Failed, 0);
                long now = Stopwatch.GetTimestamp();
                var next = Earliest();
                if (next is not null && next.DueTicks <= now)
                {
                    _pending.Remove(next);
                    if (next.Read.Kind != ReadResultKind.Data) return new ReadResult(next.Read.Kind, 0);
                    var data = next.Read.Data!;
                    int n = Math.Min(data.Length, buffer.Length);
                    data.AsSpan(0, n).CopyTo(buffer);
                    return new ReadResult(ReadResultKind.Data, n);
                }
                if (now >= deadline) return new ReadResult(ReadResultKind.Timeout, 0);
                long wakeAt = next is null ? deadline : Math.Min(next.DueTicks, deadline);
                int waitMs = (int)Math.Ceiling((wakeAt - now) * 1000.0 / Stopwatch.Frequency);
                Monitor.Wait(_lock, Math.Max(1, waitMs));
            }
        }
    }

    public void Flush()
    {
        lock (_lock)
        {
            _flushCount++;
            _calls.Add("flush");
            long now = Stopwatch.GetTimestamp();
            _pending.RemoveAll(p => p.Read.Kind == ReadResultKind.Data && p.DueTicks <= now);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            Monitor.PulseAll(_lock);
        }
    }

    private Pending? Earliest()
    {
        Pending? best = null;
        foreach (var p in _pending)
            if (best is null || p.DueTicks < best.DueTicks || (p.DueTicks == best.DueTicks && p.Seq < best.Seq))
                best = p;
        return best;
    }

    private static long MsToTicks(int ms) => ms * Stopwatch.Frequency / 1000;
}
