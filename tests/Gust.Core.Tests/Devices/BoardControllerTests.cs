using Gust.Core.Devices;
using Gust.Core.Devices.Board;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Devices;

public sealed class BoardControllerTests : IDisposable
{
    private readonly FakeBoardChip _chip = new();
    private readonly FakeClock _clock = new();
    private readonly object _gate = new();
    private readonly BoardController _c;

    public BoardControllerTests()
    {
        _c = Make(_chip);
    }

    private BoardController Make(FakeBoardChip chip) =>
        new(new ControllerInfo("k", chip.Id, 0, ControllerFamily.Motherboard, true, 0, 0), chip, _gate, _clock);

    public void Dispose()
    {
        _chip.Block?.Set();
        _c.Dispose();
    }

    private Task<bool> Set(int p, int pct, RequestPriority pr = RequestPriority.Fan) => _c.SetSpeedAsync(p, pct, pr, default);

    [Fact]
    public async Task Write_InRange_CallsSetSoftware_ReturnsTrue()
    {
        Assert.True(await Set(1, 70));
        Assert.Contains("SetSoftware(1,70)", _chip.Snapshot());
    }

    [Fact]
    public async Task Write_Below30_Refused_NothingSent()
    {
        Assert.False(await Set(1, 29));
        Assert.Equal(0, _chip.Count("SetSoftware"));
    }

    [Fact]
    public async Task Write_HeaderWithoutControl_Refused()
    {
        _chip.Headers = [new BoardHeader(1, "Sensor only", 900, false, null, 0)];
        Assert.False(await Set(1, 70));
        Assert.Equal(0, _chip.Count("SetSoftware"));
    }

    [Fact]
    public async Task Sealed_FanWrite_Refused_Urgent100_Runs()
    {
        _c.Seal();
        Assert.False(await Set(1, 80));
        Assert.True(await Set(1, 100, RequestPriority.Urgent));
        Assert.False(await Set(1, 80, RequestPriority.Urgent));
        Assert.Equal(["SetSoftware(1,100)"], _chip.Snapshot().Where(c => c.StartsWith("SetSoftware")).ToArray());
    }

    [Fact]
    public async Task Sealed_CheckedAtExecution()
    {
        _chip.Block = new ManualResetEventSlim(false);
        var read = _c.ReadFanAsync(1, RequestPriority.Fan, default);
        Assert.True(_chip.Entered.Wait(2000));
        var write = Set(1, 80);
        _c.Seal();
        _chip.Block.Set();
        await read;
        Assert.False(await write);
        Assert.Equal(0, _chip.Count("SetSoftware"));
    }

    private Task<SpeedWrite> Explained(int port) =>
        ((IFanController)_c).SetSpeedExplainedAsync(port, 100, RequestPriority.Urgent, default);

    [Fact]
    public async Task Explained_Acked_NoReason() => Assert.Equal(new SpeedWrite(true), await Explained(1));

    [Fact]
    public async Task Explained_NoSuchHeader() => Assert.Equal(new SpeedWrite(false, "not sent: no such header"), await Explained(9));

    [Fact]
    public async Task Explained_HeaderWithoutControl()
    {
        _chip.Headers = [new BoardHeader(1, "Sensor only", 900, false, null, 0)];
        Assert.Equal(new SpeedWrite(false, "not sent: the header has no speed control"), await Explained(1));
    }

    [Fact]
    public async Task Explained_ChipThrows()
    {
        _chip.Throw = true;
        Assert.Equal(new SpeedWrite(false, "chip error: fake chip failure"), await Explained(1));
    }

    [Fact]
    public async Task Explained_ChipDoesNotAnswer()
    {
        _chip.Block = new ManualResetEventSlim(false);
        Assert.Equal(new SpeedWrite(false, "no answer within 1000 ms"), await Explained(1));
    }

    [Fact]
    public async Task Explained_WaitingBehindAHungCall_SaysNotSentYet()
    {
        _chip.Headers = [new BoardHeader(1, "Pump Fan", 1807, true, 100, 0), new BoardHeader(2, "Case Fan", 900, true, 100, 0)];
        _chip.Block = new ManualResetEventSlim(false);
        var first = Explained(1);
        Assert.True(_chip.Entered.Wait(2000));

        Assert.Equal(new SpeedWrite(false, "not sent yet: still waiting after 1000 ms"), await Explained(2));
        Assert.Equal(new SpeedWrite(false, "no answer within 1000 ms"), await first);
    }

    [Fact]
    public async Task Explained_ClosedWhileWaiting_SaysClosed()
    {
        _chip.Block = new ManualResetEventSlim(false);
        var running = Explained(1);
        Assert.True(_chip.Entered.Wait(2000));
        var waiting = Explained(1);

        _c.Dispose();

        Assert.Equal(new SpeedWrite(false, "not sent: the controller was closed"), await waiting);
        _chip.Block.Set();
        // The first write was reading the headers when the controller closed: that is not the chip's fault.
        Assert.Equal(new SpeedWrite(false, "not sent: the controller was closed"), await running);
    }

    [Fact]
    public async Task Release_CallsSetDefault()
    {
        Assert.True(await _c.ReleaseAsync(1, default));
        Assert.Contains("SetDefault(1)", _chip.Snapshot());
    }

    [Fact]
    public async Task Release_AfterSeal_Refused()
    {
        _c.Seal();
        Assert.False(await _c.ReleaseAsync(1, default));
        Assert.Equal(0, _chip.Count("SetDefault"));
    }

    [Fact]
    public async Task Read_ReturnsPercentAndRpm()
    {
        var r = await _c.ReadFanAsync(1, RequestPriority.Fan, default);
        Assert.Equal(new FanReading(1, 100, 1807), r);
    }

    [Fact]
    public async Task Read_MissingHeader_ReturnsNull()
    {
        Assert.Null(await _c.ReadFanAsync(9, RequestPriority.Fan, default));
    }

    [Fact]
    public async Task Read_ReusesRefreshWithin500ms()
    {
        await _c.ReadFanAsync(1, RequestPriority.Fan, default);
        _clock.Advance(TimeSpan.FromMilliseconds(400));
        await _c.ReadFanAsync(1, RequestPriority.Fan, default);
        Assert.Equal(1, _chip.Count("Refresh"));
        _clock.Advance(TimeSpan.FromMilliseconds(200));
        await _c.ReadFanAsync(1, RequestPriority.Fan, default);
        Assert.Equal(2, _chip.Count("Refresh"));
    }

    [Fact]
    public async Task Reopen_ClearsReuseCache_WritesNothing()
    {
        await _c.ReadFanAsync(1, RequestPriority.Fan, default);
        _c.Reopen();
        await _c.ReadFanAsync(1, RequestPriority.Fan, default);
        Assert.Equal(2, _chip.Count("Refresh"));
        Assert.Equal(0, _chip.Count("Set"));
    }

    [Fact]
    public async Task Read_RefreshThrows_ReturnsNull()
    {
        _chip.Throw = true;
        Assert.Null(await _c.ReadFanAsync(1, RequestPriority.Fan, default));
    }

    [Fact]
    public async Task HungChip_RequestTimesOutAfter1s()
    {
        _chip.Block = new ManualResetEventSlim(false);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await _c.ReadFanAsync(1, RequestPriority.Fan, default);
        Assert.Null(r);
        Assert.InRange(sw.ElapsedMilliseconds, 900, 2500);
        Assert.False(await Set(1, 70).WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task Stuck_After10sOfFailures()
    {
        _chip.Throw = true;
        Assert.Null(await _c.ReadFanAsync(1, RequestPriority.Fan, default));
        Assert.False(_c.IsStuck);
        _clock.Advance(TimeSpan.FromSeconds(9));
        Assert.False(_c.IsStuck);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(_c.IsStuck);
        _chip.Throw = false;
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.NotNull(await _c.ReadFanAsync(1, RequestPriority.Fan, default));
        Assert.False(_c.IsStuck);
        Assert.Equal(_clock.Now, _c.LastGoodRoundTrip);
    }

    [Fact]
    public async Task Urgent_JumpsAheadOfQueuedFanWrites()
    {
        _chip.Headers.Add(new BoardHeader(2, "Case", 800, true, 50, 0));
        _chip.Block = new ManualResetEventSlim(false);
        var first = _c.ReadFanAsync(1, RequestPriority.Fan, default);
        Assert.True(_chip.Entered.Wait(2000));
        var fan = Set(2, 50);
        var urgent = Set(1, 100, RequestPriority.Urgent);
        _chip.Block.Set();
        await first;
        Assert.True(await fan);
        Assert.True(await urgent);
        var sets = _chip.Snapshot().Where(c => c.StartsWith("SetSoftware")).ToArray();
        Assert.Equal(["SetSoftware(1,100)", "SetSoftware(2,50)"], sets);
    }

    [Fact]
    public async Task Release_And_Writes_KeepFifoOrder()
    {
        _chip.Block = new ManualResetEventSlim(false);
        var first = _c.ReadFanAsync(1, RequestPriority.Fan, default);
        Assert.True(_chip.Entered.Wait(2000));
        var write = Set(1, 60);
        var release = _c.ReleaseAsync(1, default);
        _chip.Block.Set();
        await first;
        Assert.True(await write);
        Assert.True(await release);
        var calls = _chip.Snapshot().Where(c => c.StartsWith("Set")).ToArray();
        Assert.Equal(["SetSoftware(1,60)", "SetDefault(1)"], calls);
    }

    [Fact]
    public async Task Dispose_NeverCallsSetDefault()
    {
        await Set(1, 60);
        _c.Dispose();
        Assert.Equal(0, _chip.Count("SetDefault"));
        Assert.False(await Set(1, 60));
    }

    [Fact]
    public async Task Timeout_NonUrgent_RemovedNeverRuns()
    {
        _chip.Block = new ManualResetEventSlim(false);
        var hang = _c.ReadFanAsync(1, RequestPriority.Fan, default); // the worker blocks on this
        Assert.True(_chip.Entered.Wait(2000));
        Assert.False(await Set(1, 50)); // times out while queued
        _chip.Block.Set();
        await hang;
        Assert.True(await Set(1, 60)); // flushes the worker past anything left behind
        Assert.DoesNotContain("SetSoftware(1,50)", _chip.Snapshot());
    }

    [Fact]
    public async Task Timeout_Urgent_StillRunsLater()
    {
        _chip.Block = new ManualResetEventSlim(false);
        var hang = _c.ReadFanAsync(1, RequestPriority.Fan, default);
        Assert.True(_chip.Entered.Wait(2000));
        Assert.False(await Set(1, 100, RequestPriority.Urgent)); // caller gave up
        _chip.Block.Set();
        await hang;
        Assert.True(await Set(1, 60));
        Assert.Contains("SetSoftware(1,100)", _chip.Snapshot());
    }

    [Fact]
    public async Task Timeout_UrgentRepeatedLater_OnePerFanStays()
    {
        _chip.Headers.Add(new BoardHeader(2, "Case", 800, true, 50, 0));
        _chip.Block = new ManualResetEventSlim(false);
        var hang = _c.ReadFanAsync(1, RequestPriority.Fan, default);
        Assert.True(_chip.Entered.Wait(2000));
        // One after the other, as the watchdog does: each caller has given up before the next write comes.
        for (var i = 0; i < 3; i++)
            foreach (var ok in await Task.WhenAll(Set(1, 100, RequestPriority.Urgent), Set(2, 100, RequestPriority.Urgent))) Assert.False(ok);
        _chip.Block.Set();
        await hang;
        Assert.True(await Set(1, 60));
        Assert.Equal(1, _chip.Count("SetSoftware(1,100)"));
        Assert.Equal(1, _chip.Count("SetSoftware(2,100)"));
    }

    [Theory]
    [InlineData(false)] // the second write comes after the first caller gave up
    [InlineData(true)]  // or while it still waits
    public async Task Timeout_UrgentReplaced_ReplacementCancelled_StillLands(bool overlap)
    {
        _chip.Block = new ManualResetEventSlim(false);
        var hang = _c.ReadFanAsync(1, RequestPriority.Fan, default);
        Assert.True(_chip.Entered.Wait(2000));
        using var cts = new CancellationTokenSource();
        var first = Set(1, 100, RequestPriority.Urgent);
        if (!overlap) Assert.False(await first);
        else await Task.Delay(300);
        var second = _c.SetSpeedAsync(1, 100, RequestPriority.Urgent, cts.Token);
        Assert.False(await first);
        cts.Cancel();
        Assert.False(await second);
        _chip.Block.Set();
        await hang;
        Assert.True(await Set(1, 60));
        Assert.Equal(1, _chip.Count("SetSoftware(1,100)"));
    }

    [Fact]
    public async Task Timeout_UrgentRepeated_OnePerFanStays()
    {
        _chip.Block = new ManualResetEventSlim(false);
        var hang = _c.ReadFanAsync(1, RequestPriority.Fan, default);
        Assert.True(_chip.Entered.Wait(2000));
        // The watchdog repeats its 100% while the chip hangs: every caller gives up, the last write still lands.
        var tries = Enumerable.Range(0, 4).Select(_ => Set(1, 100, RequestPriority.Urgent)).ToList();
        foreach (var t in tries) Assert.False(await t);
        _chip.Block.Set();
        await hang;
        Assert.True(await Set(1, 60));
        Assert.Equal(1, _chip.Count("SetSoftware(1,100)"));
    }

    [Fact]
    public async Task Urgent_DropsQueuedFanWritesSamePort()
    {
        _chip.Block = new ManualResetEventSlim(false);
        var first = _c.ReadFanAsync(1, RequestPriority.Fan, default);
        Assert.True(_chip.Entered.Wait(2000));
        var stale = Set(1, 40);
        var other = Set(2, 45);
        var urgent = Set(1, 100, RequestPriority.Urgent);
        Assert.False(await stale);
        _chip.Block.Set();
        await first;
        Assert.True(await urgent);
        await other;
        Assert.DoesNotContain("SetSoftware(1,40)", _chip.Snapshot());
        Assert.Contains("SetSoftware(1,100)", _chip.Snapshot());
    }

    [Fact]
    public async Task Urgent_DropsQueuedReleaseSamePort()
    {
        _chip.Block = new ManualResetEventSlim(false);
        var first = _c.ReadFanAsync(1, RequestPriority.Fan, default);
        Assert.True(_chip.Entered.Wait(2000));
        var release = _c.ReleaseAsync(1, default);
        var otherRelease = _c.ReleaseAsync(2, default);
        var urgent = Set(1, 100, RequestPriority.Urgent);
        Assert.False(await release);                         // a hand-back never lands after a fail-safe 100%
        _chip.Block.Set();
        await first;
        Assert.True(await urgent);
        Assert.True(await otherRelease);
        Assert.DoesNotContain("SetDefault(1)", _chip.Snapshot());
        Assert.Contains("SetDefault(2)", _chip.Snapshot());
    }

    [Fact]
    public async Task Dispose_DuringQueuedRequest_NoChipCallAfter()
    {
        _chip.Block = new ManualResetEventSlim(false);
        var first = _c.ReadFanAsync(1, RequestPriority.Fan, default);
        Assert.True(_chip.Entered.Wait(2000));
        var queued = Set(1, 70);
        var urgent = Set(1, 100, RequestPriority.Urgent);
        _c.Dispose();
        var before = _chip.Snapshot().Length;
        _chip.Block.Set();
        await Task.Delay(200);
        Assert.Equal(before, _chip.Snapshot().Length);
        Assert.False(await queued);
        Assert.False(await urgent);
        await first;
    }

    [Fact]
    public async Task AlreadyCancelled_ReturnsAtOnce_NothingQueued_NoFailure()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.False(await _c.SetSpeedAsync(1, 70, RequestPriority.Fan, cts.Token));
        Assert.Null(await _c.ReadFanAsync(1, RequestPriority.Fan, cts.Token));
        Assert.Empty(_chip.Snapshot());
        _clock.Advance(TimeSpan.FromSeconds(20));
        Assert.False(_c.IsStuck);
    }

    [Fact]
    public async Task CancelledWhileWaiting_RemovesRequest_NoFailure()
    {
        _chip.Block = new ManualResetEventSlim(false);
        var hang = _c.ReadFanAsync(1, RequestPriority.Fan, default);
        Assert.True(_chip.Entered.Wait(2000));
        using var cts = new CancellationTokenSource();
        var w = _c.SetSpeedAsync(1, 50, RequestPriority.Fan, cts.Token);
        cts.Cancel();
        Assert.False(await w);
        _chip.Block.Set();
        await hang;
        Assert.True(await Set(1, 60));
        Assert.DoesNotContain("SetSoftware(1,50)", _chip.Snapshot());
    }

    [Fact]
    public async Task HungChip_BecomesStuckAfter10s()
    {
        _chip.Block = new ManualResetEventSlim(false);
        Assert.Null(await _c.ReadFanAsync(1, RequestPriority.Fan, default));
        Assert.False(_c.IsStuck);
        _clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(_c.IsStuck);
    }

    [Fact]
    public async Task UnknownHeaders_OnlyUrgent100Attempted()
    {
        _chip.ThrowOnRefresh = true;
        Assert.False(await Set(1, 70));
        Assert.Equal(0, _chip.Count("SetSoftware"));
        Assert.True(await Set(1, 100, RequestPriority.Urgent));
        Assert.Contains("SetSoftware(1,100)", _chip.Snapshot());
    }

    [Fact]
    public async Task Write_Above100_Refused()
    {
        Assert.False(await Set(1, 101));
        Assert.Equal(0, _chip.Count("SetSoftware"));
    }
}
