using Gust.Core.Devices;
using Gust.Core.Devices.Thermaltake;
using Gust.Core.Engine;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Settings;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Engine;

/// <summary>Task 4: the engine's safety rules for fans that are not on a USB controller (piece 2).</summary>
public sealed partial class GustEngineTests
{
    /// <summary>The Thermaltake controllers plus a motherboard source over <paramref name="mb"/>, started, temperatures read, one tick run.</summary>
    private async Task<(GustEngine E, FakeSource Source)> NonUsb(GustSettings s, FakeDiscovery mb, int fans = 3, bool lit = false)
    {
        var source = new FakeSource(mb, "mb", FanSourceKind.Motherboard, fans) { Lit = lit };
        var e = NewEngine([new ThermaltakeSource(_discovery), source], s);
        await e.StartAsync().WaitAsync(Wait);
        Temps(e);
        await Tick(e);
        return (e, source);
    }

    private static PortState Port(State s, string key, int port) => s.Controllers.Single(c => c.Key == key).Ports.Single(p => p.Port == port);

    private static HeartbeatSource MbSource(GustEngine e) => e.BuildHeartbeat().Sources!.Single(x => x.Id == "mb");

    [Fact]
    public async Task StuckBoard_AllControlledFansTo100()
    {
        var mb = MotherboardChip();
        var (e, _) = await NonUsb(Manual(50) with { HandedOver = [Mb1] }, mb);
        var chip = mb.Get("mb-chip");
        AssertPorts(50, RequestPriority.Fan);
        Assert.Equal((50, RequestPriority.Fan), (chip.LastWrite(1)!.Value.Percent, chip.LastWrite(1)!.Value.Priority));

        chip.SetStuck(true);
        await Second(e);

        AssertPorts(100, RequestPriority.Fan); // every USB fan, though no USB controller is stuck
        Assert.Equal((100, RequestPriority.Fan), (chip.LastWrite(1)!.Value.Percent, chip.LastWrite(1)!.Value.Priority));
        Assert.Contains("[Gust] INFO Fan source not answering: mb-chip 100% (", LogText());

        chip.SetStuck(false);
        await Second(e);
        AssertPorts(50, RequestPriority.Fan);
        Assert.Equal(50, chip.LastWrite(1)!.Value.Percent);
    }

    [Fact]
    public async Task StuckBoard_LeftAloneFans_NeverWritten()
    {
        var mb = MotherboardChip();
        var (e, _) = await NonUsb(Manual(50) with { HandedOver = [Mb1] }, mb);
        var chip = mb.Get("mb-chip");
        chip.SetStuck(true);
        for (var t = 1; t <= 12; t++) await Second(e);
        await e.ReopenAsync("mb-chip").WaitAsync(Wait);
        await e.LatchAllAsync("test").WaitAsync(Wait);
        await e.EnterFinalFailSafeAsync("test").WaitAsync(Wait);

        Assert.NotEmpty(chip.Attempts);
        Assert.All(chip.Attempts, w => Assert.Equal(1, w.Port)); // fans 2 and 3 are left alone
    }

    [Fact]
    public async Task StuckBoard_LeftAloneDevice_NoForceNoAlarm()
    {
        var mb = MotherboardChip();
        var (e, _) = await NonUsb(Manual(50), mb);
        var chip = mb.Get("mb-chip");
        chip.SetStuck(true);
        for (var t = 1; t <= 12; t++) await Second(e);

        AssertPorts(50, RequestPriority.Fan); // a left-alone device is not watched: its being stuck forces nothing
        Assert.Empty(chip.Attempts);
        Assert.DoesNotContain("Alarm:", LogText());
        Assert.Empty(e.BuildState().Alarms);
    }

    [Fact]
    public async Task StuckBoard_NoUsbRestart()
    {
        var mb = MotherboardChip();
        var (e, source) = await NonUsb(Manual(50) with { HandedOver = [Mb1] }, mb);
        var chip = mb.Get("mb-chip");
        chip.SetStuck(true);
        chip.SetFailWrites(true); // the fresh handle takes no write: a USB controller would be restarted now
        await e.ReopenAsync("mb-chip").WaitAsync(Wait);

        Assert.Equal(1, chip.ReopenCount);
        Assert.Equal((1, 100, RequestPriority.Urgent), (chip.Attempts[^1].Port, chip.Attempts[^1].Percent, chip.Attempts[^1].Priority));
        await Task.Delay(300); // the restart would run in the background
        Assert.Equal(0, source.RestartCount);
        Assert.DoesNotContain("still not answering after a reopen", LogText());
    }

    [Fact]
    public async Task Resume_DoesNotReopenLeftAloneDevice()
    {
        var mb = MotherboardChip();
        var (e, _) = await NonUsb(Manual(50), mb);
        await e.OnResumeAsync().WaitAsync(Wait);

        Assert.Equal(0, mb.Get("mb-chip").ReopenCount);
        Assert.All(Keys, k => Assert.Equal(1, C(k).ReopenCount));
    }

    [Fact]
    public async Task Resume_ReopensBoardWithHandedOverFan()
    {
        var mb = MotherboardChip();
        var (e, _) = await NonUsb(Manual(50) with { HandedOver = [Mb1] }, mb);
        await e.OnResumeAsync().WaitAsync(Wait);

        Assert.Equal(1, mb.Get("mb-chip").ReopenCount);
        Assert.Equal((100, RequestPriority.Urgent), (mb.Get("mb-chip").LastWrite(1)!.Value.Percent, mb.Get("mb-chip").LastWrite(1)!.Value.Priority));
    }

    [Fact]
    public async Task Lighting_SkipsLeftAloneFans()
    {
        var mb = MotherboardChip();
        var (e, _) = await NonUsb(Manual(50) with { HandedOver = [Mb1] }, mb, fans: 3, lit: true);
        e.SubmitLightingFrame(TimeSpan.Zero);

        Assert.Equal(1, mb.Get("mb-chip").LightingCount); // fan 1 only
        Assert.All(Keys, k => Assert.Equal(5, C(k).LightingCount));
    }

    [Fact]
    public async Task Heartbeat_CountsWatchedOnly()
    {
        var mb = MotherboardChip();
        var (e, _) = await NonUsb(Manual(50), mb);
        var chip = mb.Get("mb-chip");
        Assert.Equal(new HeartbeatSource("mb", 0, true), MbSource(e));
        Assert.Equal(new HeartbeatSource("tt", 3, true), e.BuildHeartbeat().Sources!.Single(x => x.Id == "tt"));

        chip.SetStuck(true);
        await Second(e);
        Assert.Equal(new HeartbeatSource("mb", 0, true), MbSource(e)); // left alone: not counted, not a reason to rescue

        e.Apply(new SetHandedOver(Pv, Mb1, true));
        await Second(e);
        Assert.Equal(new HeartbeatSource("mb", 1, false), MbSource(e));

        chip.SetStuck(false);
        await Second(e);
        Assert.Equal(new HeartbeatSource("mb", 1, true), MbSource(e));
    }

    [Fact]
    public async Task NewBoardDevice_WithHandedOverFan_Gets100UrgentFirst()
    {
        var mb = new FakeDiscovery(_clock); // the board is not there yet
        var (e, _) = await NonUsb(Manual(40) with { HandedOver = [Mb1] }, mb, fans: 2);
        AssertPorts(40, RequestPriority.Fan);

        mb.Add(FakeDiscovery.Quad("mb-chip", 0x2260));
        for (var t = 1; t <= 5; t++) await Second(e); // t = 5: re-enumeration

        var chip = mb.Get("mb-chip");
        Assert.Equal([(1, 100, RequestPriority.Urgent), (1, 40, RequestPriority.Fan)], chip.Writes.Select(w => (w.Port, w.Percent, w.Priority)));
        Assert.DoesNotContain(chip.Attempts, w => w.Port == 2);
        // The live script proves the board's 100% first write from this line.
        Assert.Equal(1, LogCount("INFO Controller mb-chip found with fans Gust controls: 1 of 1 writes at 100% acknowledged"));
    }

    [Fact]
    public async Task NewBoardDevice_FirstWriteMissed_NamesIt()
    {
        var mb = new FakeDiscovery(_clock);
        var (e, _) = await NonUsb(Manual(40) with { HandedOver = [Mb1] }, mb, fans: 2);
        mb.Add(FakeDiscovery.Quad("mb-chip", 0x2260));
        mb.FailWrites("mb-chip", true);

        for (var t = 1; t <= 5; t++) await Second(e); // t = 5: re-enumeration

        Assert.Equal(1, LogCount("INFO Controller mb-chip found with fans Gust controls: 0 of 1 writes at 100% acknowledged; not acknowledged: mb-chip port 1 (no reason given)"));
    }

    [Fact]
    public async Task NewBoardDevice_AfterFinal_SealedAnd100()
    {
        var mb = new FakeDiscovery(_clock);
        var (e, _) = await NonUsb(Manual(40) with { HandedOver = [Mb1] }, mb, fans: 2);
        for (var t = 1; t <= 4; t++) await Second(e);
        mb.Add(FakeDiscovery.Quad("mb-chip", 0x2260));
        var (entered, release) = mb.BlockNextOpen("mb-chip");
        _clock.Advance(S(1)); // t = 5: a re-enumeration tick
        Temps(e);
        var tick = Task.Run(() => e.TickAsync());
        Assert.True(entered.Wait(Wait), "the tick is opening mb-chip");
        await e.EnterFinalFailSafeAsync("stop").WaitAsync(Wait);
        release.Set();
        await tick.WaitAsync(Wait);

        var chip = mb.Get("mb-chip");
        Assert.True(chip.Sealed);
        Assert.NotEmpty(chip.Writes);
        Assert.All(chip.Attempts, w => Assert.Equal((1, 100, RequestPriority.Urgent), (w.Port, w.Percent, w.Priority)));
        Assert.Equal((100, RequestPriority.Urgent), (chip.LastWrite(1)!.Value.Percent, chip.LastWrite(1)!.Value.Priority));
    }

    [Fact]
    public async Task OtherWriter_FlaggedAndLogged_ClearsWhenMatching()
    {
        var mb = MotherboardChip();
        var (e, _) = await NonUsb(Manual(40) with { HandedOver = [Mb1] }, mb);
        var chip = mb.Get("mb-chip");
        chip.SetReportedOverride(1, 70);
        C("quad-1").SetReportedOverride(1, 70);
        for (var t = 1; t <= 4; t++) await Second(e); // two reads

        Assert.Equal(1, LogCount("INFO Fan mb|mb-chip|1 reports 70%, target 40%; another app may be writing this fan; rewriting"));
        Assert.Equal(1, LogCount("INFO Controller quad-1 port 1 reports 70%, target 40%; rewriting")); // USB keeps the v1 text
        Assert.Equal((40, RequestPriority.Fan), (chip.LastWrite(1)!.Value.Percent, chip.LastWrite(1)!.Value.Priority));
        Assert.True(chip.Writes.Count(w => w.Port == 1 && w.Percent == 40) >= 2); // rewritten
        var state = e.BuildState();
        Assert.True(Port(state, "mb-chip", 1).OtherWriter);
        Assert.False(Port(state, "mb-chip", 2).OtherWriter);
        Assert.False(Port(state, "quad-1", 1).OtherWriter); // a USB fan never sets the flag

        chip.SetReportedOverride(1, null);
        for (var t = 1; t <= 2; t++) await Second(e);
        Assert.False(Port(e.BuildState(), "mb-chip", 1).OtherWriter);

        chip.SetReportedOverride(1, 70); // again: flagged and logged again
        for (var t = 1; t <= 2; t++) await Second(e);
        Assert.True(Port(e.BuildState(), "mb-chip", 1).OtherWriter);
        Assert.Equal(2, LogCount("INFO Fan mb|mb-chip|1 reports 70%, target 40%; another app may be writing this fan; rewriting"));

        e.Apply(new SetAllManual(Pv, 60)); // the target changes: cleared until a reading differs again
        _clock.Advance(S(1));
        Temps(e);
        await Tick(e);
        Assert.False(Port(e.BuildState(), "mb-chip", 1).OtherWriter);
    }

    [Fact]
    public async Task OtherWriter_ClearedWhenReadingIsNull()
    {
        var mb = MotherboardChip();
        var (e, _) = await NonUsb(Manual(40) with { HandedOver = [Mb1] }, mb);
        var chip = mb.Get("mb-chip");
        chip.SetReportedOverride(1, 70);
        for (var t = 1; t <= 2; t++) await Second(e);
        Assert.True(Port(e.BuildState(), "mb-chip", 1).OtherWriter);

        chip.SetFailReads(true); // the next read tick has no reading for the fan: nothing says another app writes it now
        for (var t = 1; t <= 2; t++) await Second(e);
        Assert.False(Port(e.BuildState(), "mb-chip", 1).OtherWriter);
    }

    [Fact]
    public async Task OtherWriter_ClearedWhenHandedBackOrGone()
    {
        var mb = MotherboardChip();
        var (e, _) = await NonUsb(Manual(40) with { HandedOver = [Mb1, "mb|mb-chip|2"] }, mb);
        var chip = mb.Get("mb-chip");
        chip.SetReportedOverride(1, 70);
        chip.SetReportedOverride(2, 70);
        for (var t = 1; t <= 2; t++) await Second(e);
        Assert.True(Port(e.BuildState(), "mb-chip", 1).OtherWriter);
        Assert.True(Port(e.BuildState(), "mb-chip", 2).OtherWriter);

        e.Apply(new SetHandedOver(Pv, Mb1, false));
        await Second(e);
        Assert.False(Port(e.BuildState(), "mb-chip", 1).OtherWriter);

        mb.Remove("mb-chip");
        for (var t = 1; t <= 5; t++) await Second(e);
        Assert.True(e.BuildState().Controllers.Single(c => c.Key == "mb-chip").Gone);
        Assert.False(Port(e.BuildState(), "mb-chip", 2).OtherWriter);
        mb.Add(FakeDiscovery.Quad("mb-chip", 0x2260));
        for (var t = 1; t <= 5; t++) await Second(e);
        Assert.False(Port(e.BuildState(), "mb-chip", 2).OtherWriter); // a fresh handle reports 100, then the target: no other writer
    }

    [Fact]
    public async Task HandedOverFan_DeviceMissing_NothingWritten_OthersNormal()
    {
        var mb = new FakeDiscovery(_clock); // PawnIO missing, board not found, or not ready yet
        var (e, _) = await NonUsb(Manual(40) with { HandedOver = [Mb1] }, mb, fans: 2);
        for (var t = 1; t <= 12; t++) await Second(e);

        AssertPorts(40, RequestPriority.Fan);
        Assert.Equal(15 + 15, TotalWrites()); // start 100%, then 40% once: nothing forced by the missing board
        var state = e.BuildState();
        Assert.DoesNotContain(state.Controllers, c => c.Key == "mb-chip");
        Assert.Empty(state.Alarms);
        Assert.Equal(new HeartbeatSource("mb", 0, true), MbSource(e));
        Assert.Equal([Mb1], _store.Load().HandedOver); // still handed over, waiting for its board

        mb.Add(FakeDiscovery.Quad("mb-chip", 0x2260));
        for (var t = 1; t <= 3; t++) await Second(e); // t = 15: re-enumeration
        var chip = mb.Get("mb-chip");
        Assert.Equal((1, 100, RequestPriority.Urgent), (chip.Writes[0].Port, chip.Writes[0].Percent, chip.Writes[0].Priority));
        Assert.Equal((40, RequestPriority.Fan), (chip.LastWrite(1)!.Value.Percent, chip.LastWrite(1)!.Value.Priority));
        AssertPorts(40, RequestPriority.Fan);
    }
}
