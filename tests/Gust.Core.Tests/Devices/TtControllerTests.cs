using System.Diagnostics;
using Gust.Core.Devices;
using Gust.Core.Devices.Thermaltake;
using Gust.Core.Tests.Fakes;
using Xunit;

namespace Gust.Core.Tests.Devices;

public class TtControllerTests
{
    private const int QuadOut = 193;
    private const int TrioOut = 65;
    private const int InLen = 65;

    private static ControllerInfo Quad => new("HID\\VID_264A&PID_2260\\1", "path", 0x2260, ControllerFamily.RiingQuad, true, QuadOut, InLen);
    private static ControllerInfo Trio => new("HID\\VID_264A&PID_2137\\1", "path", 0x2137, ControllerFamily.RiingTrio, true, TrioOut, InLen);

    private static TtController Open(ControllerInfo info, FakeHidTransport fake, bool sendInit) =>
        new(info, new DeviceQueue(() => fake, new FakeClock(), info.InputReportLength), sendInit);

    private static byte[] Pad(params byte[] head)
    {
        var b = new byte[InLen];
        head.CopyTo(b, 0);
        return b;
    }

    private static byte[] FanReply(int port, int percent) =>
        Pad(0x00, TtProtocol.Get, TtProtocol.Fan, (byte)port, 0xFF, (byte)percent, 0xB7, 0x06);

    private static byte[] NoPortReply() => Pad(0x00, TtProtocol.Get, TtProtocol.Fan, TtProtocol.NoPort);

    private static byte[] Ack(byte function) => Pad(0x00, TtProtocol.Set, function, TtProtocol.Ok);

    private static bool IsSave(byte[] w) => w[1] == TtProtocol.Set && w[2] == TtProtocol.SaveFn;

    private static void WaitUntil(Func<bool> condition)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("condition not met");
            Thread.Sleep(5);
        }
    }

    /// <summary>Acks every set-speed and save; answers every fan read with <paramref name="read"/>(port).</summary>
    private static Func<byte[], IReadOnlyList<FakeRead>> Device(Func<int, byte[]> read) => w =>
    {
        if (w[1] == TtProtocol.Set && w[2] == TtProtocol.Fan) return [FakeRead.Reply(Ack(TtProtocol.Fan))];
        if (w[1] == TtProtocol.Set && w[2] == TtProtocol.SaveFn) return [FakeRead.Reply(Ack(TtProtocol.SaveFn))];
        if (w[1] == TtProtocol.Get && w[2] == TtProtocol.Fan) return [FakeRead.Reply(read(w[3]))];
        return [];
    };

    [Fact]
    public async Task ReadFan_ParsesReply()
    {
        var fake = new FakeHidTransport();
        fake.ScriptWrite(FakeRead.Reply(Pad(0x00, 0x33, 0x51, 0x02, 0xFF, 0x64, 0x8D, 0x06)));
        using var c = Open(Quad, fake, sendInit: false);

        var reading = await c.ReadFanAsync(2, RequestPriority.Fan, CancellationToken.None);

        Assert.Equal(new FanReading(2, 100, 0x068D), reading);
        Assert.Equal(TtProtocol.ReadFan(2, QuadOut), fake.Writes[0]);
    }

    [Fact]
    public async Task SetSpeed_TrueOnlyOnAck()
    {
        var fake = new FakeHidTransport();
        fake.ScriptWrite(FakeRead.Reply(Ack(TtProtocol.Fan)));
        fake.ScriptWrite(FakeRead.Reply(Pad(0x00, TtProtocol.Set, TtProtocol.Fan, 0xFE))); // echoed, not FC
        fake.ScriptWrite(); // no reply at all
        using var c = Open(Quad, fake, sendInit: false);

        Assert.True(await c.SetSpeedAsync(1, 60, RequestPriority.Fan, CancellationToken.None));
        Assert.False(await c.SetSpeedAsync(1, 60, RequestPriority.Fan, CancellationToken.None));
        Assert.False(await c.SetSpeedAsync(1, 60, RequestPriority.Fan, CancellationToken.None));
        Assert.Equal(TtProtocol.SetSpeed(1, 60, QuadOut), fake.Writes[0]);
    }

    private static Task<SpeedWrite> Explained(IFanController c) =>
        c.SetSpeedExplainedAsync(1, 100, RequestPriority.Urgent, CancellationToken.None);

    [Fact]
    public async Task SetSpeedExplained_Acked_NoReason()
    {
        var fake = new FakeHidTransport();
        fake.ScriptWrite(FakeRead.Reply(Ack(TtProtocol.Fan)));
        using var c = Open(Quad, fake, sendInit: false);

        Assert.Equal(new SpeedWrite(true), await Explained(c));
    }

    [Fact]
    public async Task SetSpeedExplained_NoReply()
    {
        var fake = new FakeHidTransport();
        fake.ScriptWrite(); // no reply at all
        using var c = Open(Quad, fake, sendInit: false);

        Assert.Equal(new SpeedWrite(false, "no reply within 250 ms"), await Explained(c));
    }

    [Fact]
    public async Task SetSpeedExplained_OnlyOtherReplies_CountsThem()
    {
        var fake = new FakeHidTransport();
        fake.ScriptWrite(FakeRead.Reply(Ack(TtProtocol.Light)), FakeRead.Reply(Ack(TtProtocol.Light)));
        using var c = Open(Quad, fake, sendInit: false);

        Assert.Equal(new SpeedWrite(false, "no reply within 250 ms, 2 other replies ignored"), await Explained(c));
    }

    [Fact]
    public async Task SetSpeedExplained_RefusedByController()
    {
        var fake = new FakeHidTransport();
        fake.ScriptWrite(FakeRead.Reply(Pad(0x00, TtProtocol.Set, TtProtocol.Fan, 0xFE)));
        using var c = Open(Quad, fake, sendInit: false);

        Assert.Equal(new SpeedWrite(false, "the controller answered FE, not OK"), await Explained(c));
    }

    [Fact]
    public async Task SetSpeedExplained_WriteFails()
    {
        var fake = new FakeHidTransport();
        fake.ScriptWrite(ok: false);
        using var c = Open(Quad, fake, sendInit: false);

        var result = await Explained(c);

        Assert.False(result.Acked);
        Assert.Matches("^the write failed after \\d+ ms$", result.Why);
    }

    [Theory]
    [InlineData(ReadResultKind.Failed, "reading the reply failed")]
    [InlineData(ReadResultKind.Stuck, "the read hung; the handle was abandoned")]
    public async Task SetSpeedExplained_ReadGoesWrong(ReadResultKind kind, string why)
    {
        var fake = new FakeHidTransport();
        fake.ScriptWrite(kind == ReadResultKind.Stuck ? FakeRead.Stuck() : FakeRead.Failed());
        using var c = Open(Quad, fake, sendInit: false);

        Assert.Equal(new SpeedWrite(false, why), await Explained(c));
    }

    [Fact]
    public async Task SetSpeedExplained_Sealed_FanWrite_NotSent()
    {
        var fake = new FakeHidTransport();
        using var c = Open(Quad, fake, sendInit: false);
        c.Seal();

        var result = await ((IFanController)c).SetSpeedExplainedAsync(1, 60, RequestPriority.Fan, CancellationToken.None);

        Assert.Equal(new SpeedWrite(false, "not sent: the controller is sealed"), result);
        Assert.Empty(fake.Writes);
    }

    [Fact]
    public async Task SetSpeedExplained_StillWaitingWhenClosed_SaysClosed()
    {
        var fake = new FakeHidTransport();
        using var hold = new ManualResetEventSlim(false);
        var first = fake.ScriptWrite(ok: true, hold: hold);
        var c = Open(Quad, fake, sendInit: false);
        var running = Explained(c);
        Assert.True(first.Entered.Wait(2000));
        var waiting = Explained(c);

        var closing = Task.Run(c.Dispose);

        Assert.Equal(new SpeedWrite(false, "not sent: the controller was closed"), await waiting);
        hold.Set();
        await closing;
        await running;
    }

    [Fact]
    public async Task SetSpeedExplained_CannotOpen()
    {
        var fake = new FakeHidTransport();
        var opens = 0;
        using var queue = new DeviceQueue(() => opens++ == 0 ? fake : throw new IOException("gone"), new FakeClock(), InLen);
        using var c = new TtController(Quad, queue, sendInit: false);
        queue.Reopen(); // the fresh handle cannot be opened

        Assert.Equal(new SpeedWrite(false, "not sent: the controller could not be opened"), await Explained(c));
    }

    [Fact]
    public void TrioLighting_SendsThreeChunks()
    {
        var fake = new FakeHidTransport();
        using var c = Open(Trio, fake, sendInit: false);
        var leds = Enumerable.Repeat(new Rgb(255, 0, 0), TtFamilies.LedsPerPort(ControllerFamily.RiingTrio)).ToArray();

        c.SubmitLighting(1, leds);

        WaitUntil(() => fake.WriteCount == 3);
        var writes = fake.Writes;
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(TrioOut, writes[i].Length);
            Assert.Equal(new byte[] { 0x00, 0x32, 0x52, 0x01, 0x24, 0x03, (byte)(i + 1), 0x00 }, writes[i][..8]);
            Assert.Equal(new byte[] { 0x00, 0xFF, 0x00 }, writes[i][8..11]); // first LED as G R B
        }
        Thread.Sleep(50);
        Assert.Equal(3, fake.WriteCount);
    }

    [Fact]
    public async Task Open_WithInit_SendsInitFirst()
    {
        var fake = new FakeHidTransport();
        fake.ScriptWrite(); // Init: no reply
        fake.ScriptWrite(FakeRead.Reply(FanReply(1, 100)));
        using var c = Open(Quad, fake, sendInit: true);

        var reading = await c.ReadFanAsync(1, RequestPriority.Fan, CancellationToken.None);

        Assert.NotNull(reading);
        Assert.Equal(TtProtocol.Init(QuadOut), fake.Writes[0]);
        Assert.Equal(TtProtocol.ReadFan(1, QuadOut), fake.Writes[1]);
        Assert.Equal(2, fake.WriteCount);
    }

    [Fact]
    public async Task Open_WithoutInit_SendsNoInit()
    {
        var fake = new FakeHidTransport();
        fake.ScriptWrite(FakeRead.Reply(FanReply(1, 100)));
        using var c = Open(Quad, fake, sendInit: false);

        var reading = await c.ReadFanAsync(1, RequestPriority.Fan, CancellationToken.None);

        Assert.NotNull(reading);
        Assert.Equal(1, fake.WriteCount);
        Assert.DoesNotContain(fake.Writes, w => w[1] == TtProtocol.InitCmd);
    }

    [Fact]
    public async Task SaveAllAt100_RiingQuad_RefusedWithoutSending()
    {
        // Live (2026-12-05): both Riing Quads froze on the save, twice, and needed a USB restart. The save is
        // never sent to a Riing Quad, and nothing else is written or sealed either.
        var fake = new FakeHidTransport { Responder = Device(port => FanReply(port, 100)) };
        using var c = Open(Quad, fake, sendInit: false);

        Assert.False(await c.SaveAllAt100Async(CancellationToken.None));
        Assert.Empty(fake.Writes);
        Assert.True(await c.SetSpeedAsync(1, 60, RequestPriority.Fan, CancellationToken.None)); // not sealed
    }

    [Fact]
    public async Task SaveAllAt100_RefusesIfAnyPortNot100()
    {
        var fake = new FakeHidTransport { Responder = Device(port => FanReply(port, port == 3 ? 60 : 100)) };
        using var c = Open(Trio, fake, sendInit: false);

        Assert.False(await c.SaveAllAt100Async(CancellationToken.None));

        var writes = fake.Writes;
        for (int port = 1; port <= 5; port++)
            Assert.Contains(writes, w => w.AsSpan().SequenceEqual(TtProtocol.SetSpeed(port, 100, TrioOut)));
        Assert.DoesNotContain(writes, IsSave);
    }

    [Fact]
    public async Task SaveAllAt100_SlowSaveAck_StillSaved()
    {
        // Live (Riing Quad, 2026-12-05): the save ack did not come within the 250 ms fan budget, and the
        // controller stopped answering once Gust moved on. The save waits longer for its ack.
        var fake = new FakeHidTransport
        {
            Responder = w => IsSave(w)
                ? [FakeRead.Reply(Ack(TtProtocol.SaveFn), delayMs: 1200)]
                : Device(port => FanReply(port, 100))(w),
        };
        using var c = Open(Trio, fake, sendInit: false);

        Assert.True(await c.SaveAllAt100Async(CancellationToken.None));
        Assert.Single(fake.Writes, IsSave); // waited for the ack, never re-sent the save
    }

    [Fact]
    public async Task SaveAllAt100_FanReadsKeepShortBudget()
    {
        // Only the save waits long: a fan read reply later than 250 ms is still a timeout.
        var fake = new FakeHidTransport
        {
            Responder = w => w[1] == TtProtocol.Get && w[2] == TtProtocol.Fan
                ? [FakeRead.Reply(FanReply(w[3], 100), delayMs: 600)]
                : Device(port => FanReply(port, 100))(w),
        };
        using var c = Open(Trio, fake, sendInit: false);

        Assert.False(await c.SaveAllAt100Async(CancellationToken.None));
        Assert.DoesNotContain(fake.Writes, IsSave);
    }

    [Fact]
    public async Task SaveAllAt100_SavesWhenAll100()
    {
        // Port 5 answers "no such port" (nothing plugged in): that does not block the save (ruled).
        var fake = new FakeHidTransport { Responder = Device(port => port == 5 ? NoPortReply() : FanReply(port, 100)) };
        using var c = Open(Trio, fake, sendInit: false);

        Assert.True(await c.SaveAllAt100Async(CancellationToken.None));

        var writes = fake.Writes;
        Assert.Equal(11, writes.Count); // 5 sets, 5 reads, 1 save
        for (int port = 1; port <= 5; port++)
        {
            Assert.Equal(TtProtocol.SetSpeed(port, 100, TrioOut), writes[port - 1]);
            Assert.Equal(TtProtocol.ReadFan(port, TrioOut), writes[port + 4]);
        }
        Assert.Equal(TtProtocol.Save(TrioOut), writes[10]);
        Assert.Single(writes, IsSave);
        // Priority: the fake cannot see it directly. The save seals the queue first, and a sealed queue
        // writes only Urgent requests, so all 11 writes above landing proves every one was Urgent.
    }

    [Fact]
    public async Task SaveAllAt100_SealsQueue_FanWriteNotSentBeforeSave()
    {
        var fake = new FakeHidTransport { Responder = Device(port => FanReply(port, 100)) };
        var hold = new ManualResetEventSlim(false);
        var first = fake.ScriptWrite(true, hold, FakeRead.Reply(Ack(TtProtocol.Fan))); // the save's first set-speed
        using var c = Open(Trio, fake, sendInit: false);

        var save = c.SaveAllAt100Async(CancellationToken.None);
        Assert.True(first.Entered.Wait(TimeSpan.FromSeconds(5)));
        var fanWrite = c.SetSpeedAsync(1, 50, RequestPriority.Fan, CancellationToken.None);
        hold.Set();

        Assert.False(await fanWrite);
        Assert.True(await save);
        Assert.DoesNotContain(fake.Writes, w => w.AsSpan().SequenceEqual(TtProtocol.SetSpeed(1, 50, TrioOut)));
        Assert.Equal(TtProtocol.Save(TrioOut), fake.Writes[^1]);
    }

    [Fact]
    public async Task SaveAllAt100_RefusesIfSetNotAcked()
    {
        var device = Device(port => FanReply(port, 100));
        var fake = new FakeHidTransport
        {
            // Port 2's set-speed is echoed without FC.
            Responder = w => w[1] == TtProtocol.Set && w[2] == TtProtocol.Fan && w[3] == 2
                ? [FakeRead.Reply(Pad(0x00, TtProtocol.Set, TtProtocol.Fan, 0xFE))]
                : device(w),
        };
        using var c = Open(Trio, fake, sendInit: false);

        Assert.False(await c.SaveAllAt100Async(CancellationToken.None));
        Assert.DoesNotContain(fake.Writes, IsSave);
    }

    [Fact]
    public async Task SaveAllAt100_RefusesIfReadTimesOut()
    {
        var device = Device(port => FanReply(port, 100));
        var fake = new FakeHidTransport
        {
            // Port 4's read gets no reply at all.
            Responder = w => w[1] == TtProtocol.Get && w[2] == TtProtocol.Fan && w[3] == 4 ? [] : device(w),
        };
        using var c = Open(Trio, fake, sendInit: false);

        Assert.False(await c.SaveAllAt100Async(CancellationToken.None));
        Assert.DoesNotContain(fake.Writes, IsSave);
    }

    [Fact]
    public async Task SaveAllAt100_FalseIfSaveNotAcked()
    {
        var device = Device(port => FanReply(port, 100));
        var fake = new FakeHidTransport
        {
            // The save is echoed without FC.
            Responder = w => IsSave(w) ? [FakeRead.Reply(Pad(0x00, TtProtocol.Set, TtProtocol.SaveFn, 0xFE))] : device(w),
        };
        using var c = Open(Trio, fake, sendInit: false);

        Assert.False(await c.SaveAllAt100Async(CancellationToken.None));
        Assert.Single(fake.Writes, IsSave);
    }
}
