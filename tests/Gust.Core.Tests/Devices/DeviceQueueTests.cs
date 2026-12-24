using System.Diagnostics;
using Gust.Core.Devices;
using Gust.Core.Devices.Thermaltake;
using Gust.Core.Tests.Fakes;
using Xunit;

namespace Gust.Core.Tests.Devices;

public class DeviceQueueTests
{
    private const int OutLen = 193;
    private const int InLen = 193;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Hands out prepared fakes in order (a fresh default fake when none is left); a null entry makes that
    /// open throw. <see cref="Count"/> counts every call, failed ones included.
    /// </summary>
    private sealed class Opener
    {
        private readonly object _lock = new();
        private readonly Queue<FakeHidTransport?> _prepared;
        private int _calls;

        public Opener(params FakeHidTransport?[] prepared) => _prepared = new(prepared);

        public int Count { get { lock (_lock) return _calls; } }

        public IHidTransport Open()
        {
            lock (_lock)
            {
                _calls++;
                var t = _prepared.Count > 0 ? _prepared.Dequeue() : new FakeHidTransport { Responder = Echo };
                return t ?? throw new IOException("fake open failure");
            }
        }
    }

    /// <summary>Opens t1, then asks for a reopen whose open fails, leaving the queue with no handle.</summary>
    private static void FailNextOpen(DeviceQueue q, Opener opener)
    {
        q.Reopen();
        WaitUntil(() => opener.Count == 2);
    }

    private static byte[] Pad(params byte[] head)
    {
        var b = new byte[InLen];
        head.CopyTo(b, 0);
        return b;
    }

    private static byte[] FanReply(int port) => Pad(0x00, TtProtocol.Get, TtProtocol.Fan, (byte)port, 0x00, 70, 0xE8, 0x03);

    private static byte[] Ack(byte function) => Pad(0x00, TtProtocol.Set, function, TtProtocol.Ok);

    private static byte[] Light(int port, byte tag = 0)
    {
        var b = new byte[OutLen];
        b[1] = TtProtocol.Set; b[2] = TtProtocol.Light; b[3] = (byte)port; b[4] = TtProtocol.DirectMode; b[5] = tag;
        return b;
    }

    /// <summary>Answers a fan read with that port's reading and a speed write with its ack; nothing else.</summary>
    private static IReadOnlyList<FakeRead> Echo(byte[] request)
    {
        if (request[1] == TtProtocol.Get && request[2] == TtProtocol.Fan) return [FakeRead.Reply(FanReply(request[3]), 2)];
        if (request[1] == TtProtocol.Set && request[2] == TtProtocol.Fan) return [FakeRead.Reply(Ack(TtProtocol.Fan), 2)];
        return [];
    }

    private static void WaitUntil(Func<bool> condition) =>
        Assert.True(SpinWait.SpinUntil(condition, Wait), "condition not met in time");

    [Fact]
    public async Task Queue_MatchesReplyToRequest()
    {
        var t = new FakeHidTransport();
        var clock = new FakeClock();
        var opener = new Opener(t);
        using var q = new DeviceQueue(opener.Open, clock, InLen);

        t.ScriptWrite(FakeRead.Failed());
        Assert.Null(await q.RequestAsync(TtProtocol.ReadFan(2, OutLen), RequestPriority.Fan, true, default));
        Assert.Equal(1, q.ConsecutiveFailures);
        Assert.Null(q.LastGoodRoundTrip);

        clock.Advance(TimeSpan.FromSeconds(5));
        var reply = FanReply(2);
        t.ScriptWrite(FakeRead.Reply(reply, 5));
        var result = await q.RequestAsync(TtProtocol.ReadFan(2, OutLen), RequestPriority.Fan, true, default);

        Assert.Equal(reply, result);
        Assert.Equal(0, q.ConsecutiveFailures);
        Assert.Equal(clock.Now, q.LastGoodRoundTrip);
    }

    [Fact]
    public async Task Queue_LateReplyForOtherPort_NotTaken()
    {
        var t = new FakeHidTransport();
        using var q = new DeviceQueue(new Opener(t).Open, new FakeClock(), InLen);
        var port1Reply = FanReply(1);
        var port2Reply = FanReply(2);
        t.ScriptWrite(FakeRead.Reply(port1Reply, 300));
        t.ScriptWrite(FakeRead.Reply(port2Reply, 100));

        var r1 = q.RequestAsync(TtProtocol.ReadFan(1, OutLen), RequestPriority.Fan, true, default);
        var r2 = q.RequestAsync(TtProtocol.ReadFan(2, OutLen), RequestPriority.Fan, true, default);

        Assert.Null(await r1);
        Assert.Equal(port2Reply, await r2);
        Assert.NotEqual(port1Reply, await r2);

        var calls = t.Calls;
        Assert.Equal(2, calls.Count(c => c == "write"));
        for (int i = 0; i < calls.Count; i++)
            if (calls[i] == "write") Assert.Equal("flush", calls[i - 1]);
    }

    [Fact]
    public async Task Queue_IgnoresForeignAck()
    {
        var t = new FakeHidTransport();
        using var q = new DeviceQueue(new Opener(t).Open, new FakeClock(), InLen);
        var port2Reply = FanReply(2);
        t.ScriptWrite(FakeRead.Reply(Ack(TtProtocol.Fan), 5), FakeRead.Reply(port2Reply, 20));

        var result = await q.RequestAsync(TtProtocol.ReadFan(2, OutLen), RequestPriority.Fan, true, default);

        Assert.Equal(port2Reply, result);
        Assert.Equal(2, t.ReadCount);
        Assert.Equal(0, q.ConsecutiveFailures);
    }

    [Fact]
    public async Task Queue_TimeoutReturnsNull()
    {
        var t = new FakeHidTransport();
        using var q = new DeviceQueue(new Opener(t).Open, new FakeClock(), InLen);

        var sw = Stopwatch.StartNew();
        var result = await q.RequestAsync(TtProtocol.ReadFan(1, OutLen), RequestPriority.Fan, true, default);
        sw.Stop();

        Assert.Null(result);
        Assert.InRange(sw.Elapsed.TotalMilliseconds, 250, 399.999);
        Assert.Equal(1, q.ConsecutiveFailures);
        Assert.Null(q.LastGoodRoundTrip);
    }

    [Fact]
    public async Task Queue_FailedWriteCountsTowardReopen()
    {
        var t1 = new FakeHidTransport();
        var t2 = new FakeHidTransport { Responder = Echo };
        var opener = new Opener(t1, t2);
        using var q = new DeviceQueue(opener.Open, new FakeClock(), InLen);
        for (int i = 0; i < 3; i++) t1.ScriptWrite(ok: false);

        Assert.Null(await q.RequestAsync(TtProtocol.ReadFan(1, OutLen), RequestPriority.Fan, true, default));
        Assert.Equal(1, q.ConsecutiveFailures);
        Assert.Null(await q.RequestAsync(TtProtocol.ReadFan(1, OutLen), RequestPriority.Fan, true, default));
        Assert.Equal(2, q.ConsecutiveFailures);
        Assert.Equal(1, opener.Count);
        Assert.Null(await q.RequestAsync(TtProtocol.ReadFan(1, OutLen), RequestPriority.Fan, true, default));

        Assert.Equal(2, opener.Count);
        Assert.Equal(0, q.ConsecutiveFailures);
        WaitUntil(() => t1.IsDisposed);
        Assert.Equal(FanReply(1), await q.RequestAsync(TtProtocol.ReadFan(1, OutLen), RequestPriority.Fan, true, default));
        Assert.Single(t2.Writes);
    }

    [Fact]
    public async Task Queue_StuckReadAbandonedAndReopened()
    {
        var t1 = new FakeHidTransport();
        var t2 = new FakeHidTransport { Responder = Echo };
        var opener = new Opener(t1, t2);
        using var q = new DeviceQueue(opener.Open, new FakeClock(), InLen);
        var holdT1 = new ManualResetEventSlim(false);
        var stuckScript = t1.ScriptWrite(true, holdT1, FakeRead.Stuck(20));
        var hold = new ManualResetEventSlim(false);
        var urgentScript = t2.ScriptWrite(true, hold, FakeRead.Reply(Ack(TtProtocol.Fan), 2));

        var stuckRead = q.RequestAsync(TtProtocol.ReadFan(1, OutLen), RequestPriority.Fan, true, default);
        Assert.True(stuckScript.Entered.Wait(Wait));
        var urgentWrite = TtProtocol.SetSpeed(1, 100, OutLen);
        var urgent = q.RequestAsync(urgentWrite, RequestPriority.Urgent, true, default);
        var waitingFan = q.RequestAsync(TtProtocol.ReadFan(2, OutLen), RequestPriority.Fan, true, default);
        holdT1.Set();

        Assert.Null(await stuckRead);
        Assert.True(q.IsStuck);
        Assert.Equal(2, opener.Count);
        Assert.Null(await waitingFan);
        Assert.True(urgentScript.Entered.Wait(Wait));
        Assert.True(q.IsStuck);

        hold.Set();
        Assert.Equal(Ack(TtProtocol.Fan), await urgent);
        Assert.False(q.IsStuck);
        Assert.Equal([urgentWrite], t2.Writes);
        Assert.Single(t1.Writes);
        WaitUntil(() => t1.IsDisposed);
    }

    [Fact]
    public async Task Queue_FanRequestsGoAheadOfLighting()
    {
        var t = new FakeHidTransport { Responder = Echo };
        using var q = new DeviceQueue(new Opener(t).Open, new FakeClock(), InLen);
        var hold = new ManualResetEventSlim(false);
        var busy = t.ScriptWrite(true, hold);

        var blocker = q.RequestAsync(TtProtocol.Init(OutLen), RequestPriority.Fan, false, default);
        Assert.True(busy.Entered.Wait(Wait));
        for (int p = 1; p <= 10; p++) q.SubmitLightingFrame(p, [Light(p)]);
        var fanRead = TtProtocol.ReadFan(1, OutLen);
        var fan = q.RequestAsync(fanRead, RequestPriority.Fan, true, default);
        var urgentWrite = TtProtocol.SetSpeed(1, 100, OutLen);
        var urgent = q.RequestAsync(urgentWrite, RequestPriority.Urgent, true, default);
        hold.Set();

        Assert.NotNull(await blocker);
        Assert.NotNull(await urgent);
        Assert.NotNull(await fan);
        WaitUntil(() => t.WriteCount == 13);

        var writes = t.Writes;
        Assert.Equal(urgentWrite, writes[1]);
        Assert.Equal(fanRead, writes[2]);
        for (int p = 1; p <= 10; p++) Assert.Equal(Light(p), writes[2 + p]);
    }

    [Fact]
    public async Task Queue_UrgentSpeed_DropsOlderSpeedForThatPortOnly()
    {
        var t = new FakeHidTransport { Responder = Echo };
        using var q = new DeviceQueue(new Opener(t).Open, new FakeClock(), InLen);
        var hold = new ManualResetEventSlim(false);
        var busy = t.ScriptWrite(true, hold);
        var blocker = q.RequestAsync(TtProtocol.Init(OutLen), RequestPriority.Fan, false, default);
        Assert.True(busy.Entered.Wait(Wait));

        var stale = TtProtocol.SetSpeed(1, 45, OutLen);
        var other = TtProtocol.SetSpeed(2, 50, OutLen);
        var read = TtProtocol.ReadFan(1, OutLen);
        var full = TtProtocol.SetSpeed(1, 100, OutLen);
        var staleTask = q.RequestAsync(stale, RequestPriority.Fan, true, default);
        var again = TtProtocol.SetSpeed(1, 100, OutLen);
        var againTask = q.RequestAsync(again, RequestPriority.Fan, true, default); // an emergency's own 100%: not older news, so it stays
        var otherTask = q.RequestAsync(other, RequestPriority.Fan, true, default);
        var readTask = q.RequestAsync(read, RequestPriority.Fan, true, default);
        var fullTask = q.RequestAsync(full, RequestPriority.Urgent, true, default);

        try { Assert.Null(await staleTask.WaitAsync(Wait)); } // answered at once, while the device is still busy
        finally { hold.Set(); }
        await blocker;
        Assert.NotNull(await fullTask);
        Assert.NotNull(await againTask);
        Assert.NotNull(await otherTask);
        Assert.NotNull(await readTask);
        Assert.Equal([full, again, other, read], t.Writes.Skip(1));
    }

    [Fact]
    public async Task Queue_LightingDoesNotFlush_RequestsDo()
    {
        var t = new FakeHidTransport { Responder = Echo };
        using var q = new DeviceQueue(new Opener(t).Open, new FakeClock(), InLen);
        q.SubmitLightingFrame(1, [Light(1), Light(1, 1)]);
        WaitUntil(() => t.WriteCount == 2);
        Assert.Equal(0, t.FlushCount);
        Assert.NotNull(await q.RequestAsync(TtProtocol.ReadFan(1, OutLen), RequestPriority.Fan, true, default));
        Assert.Equal(1, t.FlushCount);
    }

    [Fact]
    public async Task Queue_LightingCoalescesPerPort()
    {
        var t = new FakeHidTransport();
        using var q = new DeviceQueue(new Opener(t).Open, new FakeClock(), InLen);
        var hold = new ManualResetEventSlim(false);
        var busy = t.ScriptWrite(true, hold);

        var blocker = q.RequestAsync(TtProtocol.Init(OutLen), RequestPriority.Fan, false, default);
        Assert.True(busy.Entered.Wait(Wait));
        for (byte i = 1; i <= 5; i++) q.SubmitLightingFrame(1, [Light(1, i)]);
        hold.Set();

        Assert.NotNull(await blocker);
        WaitUntil(() => t.WriteCount == 2);
        Thread.Sleep(100);
        var writes = t.Writes;
        Assert.Equal(2, writes.Count);
        Assert.Equal(Light(1, 5), writes[1]);
    }

    [Fact]
    public async Task Queue_InitExpectsNoReply_CountsNothing()
    {
        var t = new FakeHidTransport();
        var opener = new Opener(t);
        using var q = new DeviceQueue(opener.Open, new FakeClock(), InLen);

        var init = TtProtocol.Init(OutLen);
        Assert.Same(init, await q.RequestAsync(init, RequestPriority.Fan, false, default));

        for (int i = 0; i < 3; i++) t.ScriptWrite(ok: false);
        for (int i = 0; i < 3; i++)
            Assert.Null(await q.RequestAsync(TtProtocol.Init(OutLen), RequestPriority.Fan, false, default));

        Assert.Equal(0, t.ReadCount);
        Assert.Equal(0, q.ConsecutiveFailures);
        Assert.Null(q.LastGoodRoundTrip);
        Assert.Equal(1, opener.Count);
    }

    [Fact]
    public async Task Queue_LightingNeverCountsTowardReopen()
    {
        var t = new FakeHidTransport { Responder = Echo };
        var opener = new Opener(t);
        using var q = new DeviceQueue(opener.Open, new FakeClock(), InLen);
        for (int i = 0; i < 10; i++) t.ScriptWrite(ok: false);

        for (int p = 1; p <= 10; p++)
        {
            q.SubmitLightingFrame(p, [Light(p)]);
            int expected = p;
            WaitUntil(() => t.WriteCount == expected);
        }

        Assert.Equal(0, q.ConsecutiveFailures);
        Assert.Equal(0, t.ReadCount);
        Assert.Equal(1, opener.Count);
        Assert.Equal(FanReply(3), await q.RequestAsync(TtProtocol.ReadFan(3, OutLen), RequestPriority.Fan, true, default));
        Assert.Equal(1, opener.Count);
    }

    [Fact]
    public async Task Queue_Reopen_FailsWaitingNonUrgent_UrgentRunsOnNewHandle()
    {
        var t1 = new FakeHidTransport { Responder = Echo };
        var t2 = new FakeHidTransport { Responder = Echo };
        var opener = new Opener(t1, t2);
        using var q = new DeviceQueue(opener.Open, new FakeClock(), InLen);
        var hold = new ManualResetEventSlim(false);
        var busy = t1.ScriptWrite(true, hold);

        var blockerWrite = TtProtocol.Init(OutLen);
        var blocker = q.RequestAsync(blockerWrite, RequestPriority.Fan, false, default);
        Assert.True(busy.Entered.Wait(Wait));
        var fan = q.RequestAsync(TtProtocol.ReadFan(1, OutLen), RequestPriority.Fan, true, default);
        var urgentWrite = TtProtocol.SetSpeed(1, 100, OutLen);
        var urgent = q.RequestAsync(urgentWrite, RequestPriority.Urgent, true, default);

        q.Reopen();
        Assert.Null(await fan);
        hold.Set();

        Assert.Same(blockerWrite, await blocker);
        Assert.Equal(Ack(TtProtocol.Fan), await urgent);
        Assert.Equal(2, opener.Count);
        Assert.Equal([blockerWrite], t1.Writes);
        Assert.Equal([urgentWrite], t2.Writes);
        WaitUntil(() => t1.IsDisposed);
    }

    [Fact]
    public async Task Queue_CancelledWhileWaiting_ReturnsNullUnwritten()
    {
        var t = new FakeHidTransport { Responder = Echo };
        using var q = new DeviceQueue(new Opener(t).Open, new FakeClock(), InLen);
        var hold = new ManualResetEventSlim(false);
        var busy = t.ScriptWrite(true, hold);

        var blockerWrite = TtProtocol.Init(OutLen);
        var blocker = q.RequestAsync(blockerWrite, RequestPriority.Fan, false, default);
        Assert.True(busy.Entered.Wait(Wait));
        using var cts = new CancellationTokenSource();
        var cancelled = q.RequestAsync(TtProtocol.ReadFan(1, OutLen), RequestPriority.Fan, true, cts.Token);
        cts.Cancel();

        Assert.Null(await cancelled);
        hold.Set();
        Assert.Same(blockerWrite, await blocker);
        Thread.Sleep(100);
        Assert.Equal([blockerWrite], t.Writes);
        Assert.Equal(0, q.ConsecutiveFailures);
    }

    [Fact]
    public async Task Queue_LightingWithoutTransport_DoesNotOpen()
    {
        var opener = new Opener(new FakeHidTransport(), null);
        using var q = new DeviceQueue(opener.Open, new FakeClock(), InLen);
        FailNextOpen(q, opener);
        Thread.Sleep(1100); // past the retry interval, so only the work type can keep the opener idle

        q.SubmitLightingFrame(1, [Light(1)]);
        var light = q.RequestAsync(Light(2), RequestPriority.Lighting, false, default);
        var init = q.RequestAsync(TtProtocol.Init(OutLen), RequestPriority.Fan, false, default);

        Assert.Null(await init);
        Assert.Null(await light);
        Assert.Equal(2, opener.Count);
        Assert.Equal(0, q.ConsecutiveFailures);
    }

    [Fact]
    public async Task Queue_FailedOpen_FanRetryWaits1s()
    {
        var opener = new Opener(new FakeHidTransport(), null, new FakeHidTransport { Responder = Echo });
        using var q = new DeviceQueue(opener.Open, new FakeClock(), InLen);
        FailNextOpen(q, opener);
        var sinceFailedOpen = Stopwatch.StartNew();

        Assert.Null(await q.RequestAsync(TtProtocol.ReadFan(1, OutLen), RequestPriority.Fan, true, default));
        Assert.Null(await q.RequestAsync(TtProtocol.ReadFan(1, OutLen), RequestPriority.Fan, true, default));
        Assert.True(sinceFailedOpen.Elapsed < TimeSpan.FromSeconds(1), "the two reads must land inside the interval");
        Assert.Equal(2, opener.Count);
        Assert.Equal(2, q.ConsecutiveFailures);

        Thread.Sleep(TimeSpan.FromMilliseconds(1100) - sinceFailedOpen.Elapsed);
        Assert.Equal(FanReply(1), await q.RequestAsync(TtProtocol.ReadFan(1, OutLen), RequestPriority.Fan, true, default));
        Assert.Equal(3, opener.Count);
    }

    [Fact]
    public async Task Queue_UrgentAfterFailedOpen_OpensAgain()
    {
        var t3 = new FakeHidTransport { Responder = Echo };
        var opener = new Opener(new FakeHidTransport(), null, t3);
        using var q = new DeviceQueue(opener.Open, new FakeClock(), InLen);
        FailNextOpen(q, opener);
        var sinceFailedOpen = Stopwatch.StartNew();

        var urgentWrite = TtProtocol.SetSpeed(1, 100, OutLen);
        Assert.Equal(Ack(TtProtocol.Fan), await q.RequestAsync(urgentWrite, RequestPriority.Urgent, true, default));

        Assert.True(sinceFailedOpen.Elapsed < TimeSpan.FromSeconds(1), "the urgent write must land inside the interval");
        Assert.Equal(3, opener.Count);
        Assert.Equal([urgentWrite], t3.Writes);
    }

    [Fact]
    public async Task Queue_UrgentNoReply_OpensWhenNoTransport()
    {
        var t3 = new FakeHidTransport();
        var opener = new Opener(new FakeHidTransport(), null, t3);
        using var q = new DeviceQueue(opener.Open, new FakeClock(), InLen);
        FailNextOpen(q, opener);

        var urgentWrite = TtProtocol.SetSpeed(1, 100, OutLen);
        Assert.Same(urgentWrite, await q.RequestAsync(urgentWrite, RequestPriority.Urgent, false, default));

        Assert.Equal(3, opener.Count);
        Assert.Equal([urgentWrite], t3.Writes);
        Assert.Equal(0, t3.ReadCount);
    }

    [Fact]
    public async Task Queue_Sealed_RefusesNonUrgent()
    {
        var t = new FakeHidTransport { Responder = Echo };
        using var q = new DeviceQueue(new Opener(t).Open, new FakeClock(), InLen);
        var hold = new ManualResetEventSlim(false);
        var midWrite = t.ScriptWrite(true, hold, FakeRead.Reply(Ack(TtProtocol.Fan), 2));

        var fanWrite = TtProtocol.SetSpeed(1, 70, OutLen);
        var inFlight = q.RequestAsync(fanWrite, RequestPriority.Fan, true, default);
        Assert.True(midWrite.Entered.Wait(Wait));
        var waiting = q.RequestAsync(TtProtocol.SetSpeed(2, 70, OutLen), RequestPriority.Fan, true, default);

        q.Seal();
        var urgentWrite = TtProtocol.SetSpeed(1, 100, OutLen);
        var urgent = q.RequestAsync(urgentWrite, RequestPriority.Urgent, true, default);
        var after = q.RequestAsync(TtProtocol.SetSpeed(3, 70, OutLen), RequestPriority.Fan, true, default);
        Assert.True(after.IsCompleted);
        q.SubmitLightingFrame(1, [Light(1)]);
        hold.Set();

        Assert.Null(await after);
        Assert.Null(await waiting);
        Assert.NotNull(await inFlight);
        Assert.NotNull(await urgent);
        Thread.Sleep(100);
        Assert.Equal([fanWrite, urgentWrite], t.Writes);
    }
}
