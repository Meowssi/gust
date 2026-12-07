using Gust.Core.Devices;
using Gust.Core.Devices.Thermaltake;
using Gust.Core.Engine;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Settings;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Engine;

public sealed partial class GustEngineTests
{
    private const int Pv = MessageCodec.ProtocolVersion;
    private const string Mb1 = "mb|mb-chip|1";

    /// <summary>The Thermaltake controllers plus one motherboard chip (fans 1..<paramref name="fans"/>), started, temperatures read, one tick run.</summary>
    private async Task<(GustEngine E, FakeController Chip)> BoardStarted(GustSettings s, int fans = 2, int? likelyPump = null)
    {
        var mb = MotherboardChip();
        var e = NewEngine([new ThermaltakeSource(_discovery), new FakeSource(mb, "mb", FanSourceKind.Motherboard, fans) { LikelyPumpFan = likelyPump }], s);
        await e.StartAsync().WaitAsync(Wait);
        Temps(e);
        await Tick(e);
        return (e, mb.Get("mb-chip"));
    }

    /// <summary>The device events on <paramref name="port"/> after its last release ("set ..." lines).</summary>
    private static IEnumerable<string> SetsAfterRelease(FakeController c, int port)
    {
        var events = c.Events.ToList();
        var last = events.LastIndexOf($"release {port}");
        Assert.True(last >= 0, $"port {port} was never released");
        return events.Skip(last + 1).Where(x => x.StartsWith($"set {port} ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task HandBack_NotHandedOver_NoRelease()
    {
        var (e, chip) = await BoardStarted(Manual(40));
        var saved = File.GetLastWriteTimeUtc(Path.Combine(_dir, "settings.json"));
        var savedText = File.ReadAllText(Path.Combine(_dir, "settings.json"));
        e.Apply(new SetHandedOver(Pv, Mb1, false));
        for (var t = 1; t <= 3; t++) await Second(e);

        Assert.Equal(0, chip.ReleaseAttempts);
        Assert.Empty(chip.Attempts);
        Assert.Equal(1, LogCount("ERROR Ignored setHandedOver: fan mb|mb-chip|1 is not handed over"));
        Assert.Equal(0, LogCount("INFO Fan mb|mb-chip|1 handed back to its own control"));
        Assert.Equal(saved, File.GetLastWriteTimeUtc(Path.Combine(_dir, "settings.json")));
        Assert.Equal(savedText, File.ReadAllText(Path.Combine(_dir, "settings.json")));
    }

    [Fact]
    public async Task HandBack_FinalBetweenWritesAndRelease_NoRelease()
    {
        var (e, chip) = await BoardStarted(Manual(40) with { HandedOver = [Mb1, "mb|mb-chip|2"] });
        e.Apply(new SetHandedOver(Pv, Mb1, false));
        e.Apply(new SetAllManual(Pv, 60)); // port 2 is written this tick
        chip.AfterFanWrite = port => { if (port == 2) e.EnterFinalFailSafeAsync("test").GetAwaiter().GetResult(); };
        await Second(e);

        Assert.Equal(60, chip.Writes.Last(w => w.Priority == RequestPriority.Fan).Percent); // the write ran, then Final
        Assert.Equal(0, chip.ReleaseAttempts);
        Assert.DoesNotContain("release 1", chip.Events);
    }

    [Fact]
    public async Task HandOver_ThenTick_WritesGroupSpeed()
    {
        var (e, chip) = await BoardStarted(Manual(40));
        Assert.Empty(chip.Attempts);

        e.Apply(new SetHandedOver(Pv, Mb1, true));
        await Second(e);

        Assert.Equal((40, RequestPriority.Fan), (chip.LastWrite(1)!.Value.Percent, chip.LastWrite(1)!.Value.Priority));
        Assert.DoesNotContain(chip.Attempts, w => w.Port == 2);
        Assert.Equal([Mb1], _store.Load().HandedOver);
        Assert.Equal(1, LogCount("INFO Fan mb|mb-chip|1 handed over to Gust"));

        e.Apply(new SetHandedOver(Pv, Mb1, true)); // again: no duplicate
        Assert.Equal([Mb1], _store.Load().HandedOver);
    }

    [Fact]
    public async Task HandOver_UsbKey_RejectedByCodec()
    {
        Assert.Null(MessageCodec.Decode($$"""{"type":"setHandedOver","v":{{Pv}},"fanKey":"tt|quad-1|1","on":false}""", out var error));
        Assert.StartsWith("setHandedOver: ", error);

        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e);
        var before = C("quad-1").Attempts.Count;
        e.Apply(new SetHandedOver(Pv, "tt|quad-1|1", false));
        e.Apply(new SetHandedOver(Pv, "not a key", true));
        for (var t = 1; t <= 3; t++) await Second(e);

        Assert.Equal(0, C("quad-1").ReleaseAttempts);
        Assert.Equal(before, C("quad-1").Attempts.Count);                  // still controlled, nothing new to write
        Assert.Equal(2, LogText().Split(Environment.NewLine).Count(l => l.Contains("ERROR Ignored setHandedOver: ", StringComparison.Ordinal)));
        Assert.Empty(_store.Load().HandedOver);
    }

    [Fact]
    public async Task HandOver_UnknownFan_Ignored()
    {
        var (e, chip) = await BoardStarted(Manual(40));
        e.Apply(new SetHandedOver(Pv, "mb|mb-chip|9", true));  // no such fan
        e.Apply(new SetHandedOver(Pv, "mb|other-chip|1", true)); // no such device
        await Second(e);

        Assert.Empty(chip.Attempts);
        Assert.Empty(_store.Load().HandedOver);
        Assert.Equal(1, LogCount("ERROR Ignored setHandedOver: no present fan mb|mb-chip|9 that Gust can set"));
        Assert.Equal(1, LogCount("ERROR Ignored setHandedOver: no present fan mb|other-chip|1 that Gust can set"));
    }

    [Fact]
    public async Task HandBack_ReleasesOnNextTick_AfterNoWrite()
    {
        var (e, chip) = await BoardStarted(Manual(40) with { HandedOver = [Mb1] });
        Assert.Equal(40, chip.LastWrite(1)!.Value.Percent);

        e.Apply(new SetHandedOver(Pv, Mb1, false));
        e.Apply(new SetAllManual(Pv, 60)); // a controlled fan would now be written 60
        await Second(e);

        Assert.Equal("release 1", chip.Events[^1]);
        Assert.DoesNotContain("set 1 60", chip.Events);
        Assert.Empty(_store.Load().HandedOver);

        for (var t = 1; t <= 12; t++) await Second(e);    // past the 10 s stuck time
        await e.LatchAllAsync("test").WaitAsync(Wait);        // a fan handed back is not written by a fail-safe either
        await e.EnterFinalFailSafeAsync("test").WaitAsync(Wait);
        Assert.Empty(SetsAfterRelease(chip, 1));
        Assert.Equal(1, chip.ReleaseAttempts);
        Assert.Equal(1, LogCount("INFO Fan mb|mb-chip|1 handed back to its own control"));
        Assert.Equal(1, LogCount("INFO Fan mb|mb-chip|1 is given back to its own control; if it does not return to its own speed, restart the PC"));
        Assert.DoesNotContain("Alarm:", LogText()); // the board is no longer watched: no stuck or gone alarm
    }

    [Fact]
    public async Task HandBack_DuringTickRead_NoWriteThenRelease()
    {
        var (e, chip) = await BoardStarted(Manual(40) with { HandedOver = [Mb1] });
        e.Apply(new SetAllManual(Pv, 60));
        _clock.Advance(S(2)); // the next tick reads every port
        Temps(e);
        var (entered, release) = chip.BlockNextRead(1);
        var tick = e.TickAsync();
        await entered.Task.WaitAsync(Wait);
        e.Apply(new SetHandedOver(Pv, Mb1, false)); // while the tick waits in its read, before it decides
        release.SetResult(true);
        await tick.WaitAsync(Wait);

        Assert.Equal("release 1", chip.Events[^1]);
        Assert.DoesNotContain("set 1 60", chip.Events);
    }

    [Fact]
    public async Task HandBack_AfterFinal_NoRelease()
    {
        var (e, chip) = await BoardStarted(Manual(40) with { HandedOver = [Mb1] });
        await e.EnterFinalFailSafeAsync("test").WaitAsync(Wait);
        e.Apply(new SetHandedOver(Pv, Mb1, false));
        for (var t = 1; t <= 3; t++) await Second(e);

        Assert.Equal(0, chip.ReleaseAttempts);
        Assert.Equal((100, RequestPriority.Urgent), (chip.LastWrite(1)!.Value.Percent, chip.LastWrite(1)!.Value.Priority));
        Assert.Empty(_store.Load().HandedOver);   // it leaves the controlled set
        Assert.Equal(0, LogCount("INFO Fan mb|mb-chip|1 is given back to its own control; if it does not return to its own speed, restart the PC"));
    }

    [Fact]
    public async Task HandBack_ReleaseFails_RetriedEachTick_UntilOk()
    {
        var (e, chip) = await BoardStarted(Manual(40) with { HandedOver = [Mb1] });
        chip.SetFailRelease(true);
        e.Apply(new SetHandedOver(Pv, Mb1, false));
        for (var t = 1; t <= 3; t++) await Second(e);
        Assert.Equal(3, chip.ReleaseAttempts);
        Assert.Equal(1, LogCount("INFO Could not give fan mb|mb-chip|1 back to its own control; holding it at 100% and retrying every second"));

        chip.SetFailRelease(false);
        await Second(e);
        Assert.Equal(4, chip.ReleaseAttempts);
        Assert.Equal("release 1", chip.Events[^1]);
        for (var t = 1; t <= 3; t++) await Second(e);
        Assert.Equal(4, chip.ReleaseAttempts);
        Assert.Empty(SetsAfterRelease(chip, 1));
        Assert.Equal(1, LogCount("INFO Fan mb|mb-chip|1 is given back to its own control; if it does not return to its own speed, restart the PC"));
    }

    [Fact]
    public async Task HandBack_ThenHandOver_CancelsPendingRelease()
    {
        var (e, chip) = await BoardStarted(Manual(40) with { HandedOver = [Mb1] });
        chip.SetFailRelease(true);
        e.Apply(new SetHandedOver(Pv, Mb1, false));
        await Second(e);
        Assert.Equal(1, chip.ReleaseAttempts);

        chip.SetFailRelease(false);
        e.Apply(new SetHandedOver(Pv, Mb1, true));
        for (var t = 1; t <= 3; t++) await Second(e);

        Assert.Equal(1, chip.ReleaseAttempts);
        Assert.DoesNotContain(chip.Events, x => x.StartsWith("release", StringComparison.Ordinal));
        Assert.Equal((40, RequestPriority.Fan), (chip.LastWrite(1)!.Value.Percent, chip.LastWrite(1)!.Value.Priority));
        Assert.Equal([Mb1], _store.Load().HandedOver);
    }

    [Fact]
    public async Task FanGroup_ToPump_RaisesFloorTo70()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e);
        e.Apply(new SetGroupManual(Pv, GustSettings.PumpId, 70));
        e.Apply(new SetFanGroup(Pv, "tt|quad-1|1", GustSettings.PumpId));
        await Second(e);

        Assert.Equal(70, C("quad-1").LastWrite(1)!.Value.Percent);
        Assert.Equal(40, C("quad-1").LastWrite(2)!.Value.Percent);
        Assert.Equal(GustSettings.PumpId, _store.Load().Assignments["tt|quad-1|1"]);
        Assert.Equal(1, LogCount("INFO Fan tt|quad-1|1 moved to group Pump"));
        Assert.Contains("tt|quad-1|1", e.BuildState().Groups.Single(g => g.Id == GustSettings.PumpId).FanKeys);
    }

    [Fact]
    public async Task FanGroup_UnknownGroup_Ignored()
    {
        var e = await Started(Manual(40));
        e.Apply(new SetFanGroup(Pv, "tt|quad-1|1", "nope"));
        Assert.Equal(1, LogCount("ERROR Ignored setFanGroup: no group nope"));
        Assert.Empty(_store.Load().Assignments);

        e.Apply(new SetFanGroup(Pv, "mb|absent|3", GustSettings.PumpId)); // the fan need not be present
        Assert.Equal(GustSettings.PumpId, _store.Load().Assignments["mb|absent|3"]);
    }

    [Fact]
    public async Task LikelyPump_DefaultsToPumpGroup()
    {
        var (e, chip) = await BoardStarted(Manual(40) with { HandedOver = [Mb1, "mb|mb-chip|2"] }, likelyPump: 1);
        e.Apply(new SetGroupManual(Pv, GustSettings.PumpId, 75));
        await Second(e);

        Assert.Equal(75, chip.LastWrite(1)!.Value.Percent);
        Assert.Equal(40, chip.LastWrite(2)!.Value.Percent);
        var groups = e.BuildState().Groups;
        Assert.Contains(Mb1, groups.Single(g => g.Id == GustSettings.PumpId).FanKeys);
        Assert.DoesNotContain(Mb1, groups.Single(g => g.Id == GustSettings.CaseId).FanKeys);

        e.Apply(new SetFanGroup(Pv, Mb1, GustSettings.CaseId)); // an assignment wins
        await Second(e);
        Assert.Equal(40, chip.LastWrite(1)!.Value.Percent);
    }

    [Fact]
    public async Task State_PortHasNameAndCanControl()
    {
        var (e, _) = await BoardStarted(Manual(40));
        var controllers = e.BuildState().Controllers;

        var tt = controllers.Single(c => c.Key == "quad-1").Ports.Single(p => p.Port == 1);
        Assert.Equal(("Port 1", true, false, true), (tt.Name, tt.CanControl, tt.OtherWriter, tt.Controlled));
        var board = controllers.Single(c => c.Key == "mb-chip").Ports.Single(p => p.Port == 2);
        Assert.Equal(("Fan 2", true, false, false), (board.Name, board.CanControl, board.OtherWriter, board.Controlled));
    }

    [Fact]
    public async Task State_ControllerHasSourceId()
    {
        var (e, _) = await BoardStarted(Manual(40));
        var controllers = e.BuildState().Controllers;

        Assert.Equal("tt", controllers.Single(c => c.Key == "quad-1").Source);
        Assert.Equal("mb", controllers.Single(c => c.Key == "mb-chip").Source);
    }
}
