using Gust.Core.Devices;
using Gust.Core.Devices.Thermaltake;
using Gust.Core.Engine;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Engine;

/// <summary>Final review I1: a fan being given back stays under every fail-safe, and the release survives a restart.</summary>
public sealed partial class GustEngineTests
{
    [Fact]
    public async Task HandBack_ThenFinalBeforeTick_Gets100()
    {
        var (e, chip) = await BoardStarted(Manual(40) with { HandedOver = [Mb1] });
        Assert.Equal(40, chip.LastWrite(1)!.Value.Percent);

        e.Apply(new SetHandedOver(Pv, Mb1, false));          // no tick runs before the final fail-safe
        await e.EnterFinalFailSafeAsync("test").WaitAsync(Wait);
        for (var t = 1; t <= 3; t++) await Second(e);

        Assert.Equal((100, RequestPriority.Urgent), (chip.LastWrite(1)!.Value.Percent, chip.LastWrite(1)!.Value.Priority));
        Assert.Equal(0, chip.ReleaseAttempts);
        Assert.Equal([Mb1], _store.Load().ReleasingKeys);    // still to give back, after the restart
    }

    [Fact]
    public async Task HandBack_ThenLatchBeforeTick_Gets100()
    {
        var (e, chip) = await BoardStarted(Manual(40) with { HandedOver = [Mb1] });
        e.Apply(new SetHandedOver(Pv, Mb1, false));
        await e.LatchAllAsync("test").WaitAsync(Wait);

        Assert.Equal((100, RequestPriority.Urgent), (chip.LastWrite(1)!.Value.Percent, chip.LastWrite(1)!.Value.Priority));
        await Second(e);
        Assert.Equal(0, chip.ReleaseAttempts);               // never handed back while latched
    }

    [Fact]
    public async Task HandBack_Restart_ReleasingLoadedAnd100ThenReleased()
    {
        var (e, chip) = await BoardStarted(Manual(40) with { HandedOver = [Mb1] });
        chip.SetFailRelease(true);
        e.Apply(new SetHandedOver(Pv, Mb1, false));
        await Second(e);
        Assert.Equal(1, chip.ReleaseAttempts);
        Assert.Empty(_store.Load().HandedOver);
        Assert.Equal([Mb1], _store.Load().ReleasingKeys);

        // The service restarts: the header is still in software mode at its last speed.
        var mb2 = MotherboardChip();
        var e2 = new GustEngine([new ThermaltakeSource(_discovery), new FakeSource(mb2, "mb", FanSourceKind.Motherboard, 2)], _store, _log, _clock);
        await e2.StartAsync().WaitAsync(Wait);
        var chip2 = mb2.Get("mb-chip");
        Assert.Equal((100, RequestPriority.Urgent), (chip2.LastWrite(1)!.Value.Percent, chip2.LastWrite(1)!.Value.Priority));
        Assert.Null(chip2.LastWrite(2));                     // fan 2 is left alone
        var port = e2.BuildState().Controllers.Single(c => c.Key == "mb-chip").Ports.Single(p => p.Port == 1);
        Assert.Equal((true, true), (port.Controlled, port.Releasing));

        _clock.Advance(S(1));
        await Tick(e2);                                      // no temperatures yet: the start-up fail-safe holds it
        Assert.Equal(0, chip2.ReleaseAttempts);

        await Second(e2);                                    // temperatures normal: released
        Assert.Equal(1, chip2.ReleaseAttempts);
        Assert.Equal("release 1", chip2.Events[^1]);
        Assert.Empty(_store.Load().ReleasingKeys);
        Assert.Empty(_store.Load().HandedOver);
        await e2.EnterFinalFailSafeAsync("test").WaitAsync(Wait);
        Assert.Empty(SetsAfterRelease(chip2, 1));            // no longer controlled
    }

    [Fact]
    public async Task HandBack_DuringAllFansFailSafe_ReleaseDeferred()
    {
        var (e, chip) = await BoardStarted(Manual(40) with { HandedOver = [Mb1] });
        e.Apply(new SetHandedOver(Pv, Mb1, false));
        await Second(e, cpu: 100);                           // emergency (one read at the backstop): every controlled fan to 100%

        Assert.Equal(0, chip.ReleaseAttempts);
        Assert.Equal((100, RequestPriority.Fan), (chip.LastWrite(1)!.Value.Percent, chip.LastWrite(1)!.Value.Priority));
        for (var t = 1; t <= 3; t++) await Second(e, cpu: 92);
        Assert.Equal(0, chip.ReleaseAttempts);

        await Second(e, cpu: 50);                            // the emergency is over
        Assert.Equal(1, chip.ReleaseAttempts);
        Assert.Equal("release 1", chip.Events[^1]);
        Assert.Empty(_store.Load().ReleasingKeys);
    }

    [Fact]
    public async Task HandBack_StuckBoard_ReleaseDeferred()
    {
        var (e, chip) = await BoardStarted(Manual(40) with { HandedOver = [Mb1] });
        chip.SetStuck(true);
        e.Apply(new SetHandedOver(Pv, Mb1, false));
        for (var t = 1; t <= 2; t++) await Second(e);
        Assert.Equal(0, chip.ReleaseAttempts);               // the board is still watched while a fan is being given back
        Assert.Equal(100, chip.LastWrite(1)!.Value.Percent);

        chip.SetStuck(false);
        await Second(e);
        Assert.Equal(1, chip.ReleaseAttempts);
    }

    [Fact]
    public async Task HandBack_ReleasingFan_NoGroupSpeedWrite()
    {
        var (e, chip) = await BoardStarted(Manual(40) with { HandedOver = [Mb1, "mb|mb-chip|2"] });
        chip.SetFailRelease(true);
        e.Apply(new SetHandedOver(Pv, Mb1, false));
        e.Apply(new SetAllManual(Pv, 60));
        for (var t = 1; t <= 4; t++) await Second(e);

        Assert.Equal(4, chip.ReleaseAttempts);
        Assert.DoesNotContain("set 1 60", chip.Events);
        Assert.Equal(60, chip.LastWrite(2)!.Value.Percent);
        var state = e.BuildState();
        var port = state.Controllers.Single(c => c.Key == "mb-chip").Ports.Single(p => p.Port == 1);
        Assert.Equal((true, true), (port.Controlled, port.Releasing));
        Assert.DoesNotContain("Alarm:", LogText());          // not watched as a fan: no stalled or not-obeying alarm
    }

    [Fact]
    public async Task HandOverAgain_WhileReleasing_Cancels()
    {
        var (e, chip) = await BoardStarted(Manual(40) with { HandedOver = [Mb1] });
        chip.SetFailRelease(true);
        e.Apply(new SetHandedOver(Pv, Mb1, false));
        await Second(e);
        Assert.Equal([Mb1], _store.Load().ReleasingKeys);

        chip.SetFailRelease(false);
        e.Apply(new SetHandedOver(Pv, Mb1, true));
        Assert.Empty(_store.Load().ReleasingKeys);
        Assert.Equal([Mb1], _store.Load().HandedOver);
        for (var t = 1; t <= 3; t++) await Second(e);

        Assert.Equal(1, chip.ReleaseAttempts);
        Assert.Equal((40, RequestPriority.Fan), (chip.LastWrite(1)!.Value.Percent, chip.LastWrite(1)!.Value.Priority));
        Assert.False(e.BuildState().Controllers.Single(c => c.Key == "mb-chip").Ports.Single(p => p.Port == 1).Releasing);
    }

    [Fact]
    public async Task HandOverAgain_DuringInFlightRelease_GroupSpeedWrittenNextTick()
    {
        var (e, chip) = await BoardStarted(Manual(40) with { HandedOver = [Mb1] });
        e.Apply(new SetHandedOver(Pv, Mb1, false));
        chip.DuringNextRelease(() => e.Apply(new SetHandedOver(Pv, Mb1, true))); // the board takes it back, then it is handed over again
        await Second(e);
        Assert.Equal("release 1", chip.Events[^1]);
        Assert.Equal([Mb1], _store.Load().HandedOver);
        Assert.Empty(_store.Load().ReleasingKeys);

        await Second(e);                                     // same target as before, but the board had it: written again
        Assert.Equal("set 1 40", chip.Events[^1]);
        Assert.DoesNotContain("another app may be writing", LogText());
    }

    [Fact]
    public async Task HandOverAgain_WhileReleasing_DeviceGone_Allowed()
    {
        var mb = MotherboardChip();
        var (e, _) = await NonUsb(Manual(40) with { HandedOver = [Mb1] }, mb, fans: 2);
        mb.Get("mb-chip").SetFailRelease(true);
        e.Apply(new SetHandedOver(Pv, Mb1, false));
        await Second(e);
        mb.Remove("mb-chip");
        for (var t = 1; t <= 5; t++) await Second(e);         // re-enumerated: gone

        e.Apply(new SetHandedOver(Pv, Mb1, true));           // only cancels the release: no new fan is written
        Assert.Equal([Mb1], _store.Load().HandedOver);
        Assert.Empty(_store.Load().ReleasingKeys);
    }

    [Fact]
    public async Task HandBack_ReleaseKeepsFailing_FanWrittenAt100_UntilReleased()
    {
        var (e, chip) = await BoardStarted(Manual(40) with { HandedOver = [Mb1] });
        chip.SetFailRelease(true);
        e.Apply(new SetHandedOver(Pv, Mb1, false));
        await Second(e);                                     // first attempt fails; reads still work, so the board never turns stuck
        Assert.Equal(1, chip.ReleaseAttempts);
        Assert.Equal(40, chip.LastWrite(1)!.Value.Percent);
        Assert.Equal(40, Port(e.BuildState(), "mb-chip", 1).TargetPercent); // its last real target

        await Second(e);                                     // the failure makes its target 100: written at Fan priority
        Assert.Equal((100, RequestPriority.Fan), (chip.LastWrite(1)!.Value.Percent, chip.LastWrite(1)!.Value.Priority));
        Assert.Equal(100, Port(e.BuildState(), "mb-chip", 1).TargetPercent);
        var writes = chip.Writes.Count(w => w.Port == 1);
        for (var t = 1; t <= 4; t++) await Second(e);
        Assert.Equal(6, chip.ReleaseAttempts);               // still retried every tick
        Assert.Equal(writes, chip.Writes.Count(w => w.Port == 1)); // at 100 already: no rewrite while the reading matches
        chip.SetReportedOverride(1, 60);
        for (var t = 1; t <= 2; t++) await Second(e);        // a read tick: the mismatch is rewritten, as for any fan
        Assert.Equal(100, chip.LastWrite(1)!.Value.Percent);
        Assert.True(chip.Writes.Count(w => w.Port == 1) > writes);
        chip.SetReportedOverride(1, null);

        chip.SetFailRelease(false);
        await Second(e);
        Assert.Equal("release 1", chip.Events[^1]);
        Assert.Empty(_store.Load().ReleasingKeys);
        for (var t = 1; t <= 3; t++) await Second(e);
        Assert.Empty(SetsAfterRelease(chip, 1));
    }

    [Fact]
    public async Task HandBack_ReleaseFailed_ThenHandOverAgain_BackToGroupSpeed()
    {
        var (e, chip) = await BoardStarted(Manual(40) with { HandedOver = [Mb1] });
        chip.SetFailRelease(true);
        e.Apply(new SetHandedOver(Pv, Mb1, false));
        for (var t = 1; t <= 2; t++) await Second(e);
        Assert.Equal(100, chip.LastWrite(1)!.Value.Percent);

        e.Apply(new SetHandedOver(Pv, Mb1, true));
        await Second(e);
        Assert.Equal((40, RequestPriority.Fan), (chip.LastWrite(1)!.Value.Percent, chip.LastWrite(1)!.Value.Priority));
    }
}
