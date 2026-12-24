using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Devices.Thermaltake;
using Gust.Core.Engine;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Sensors;
using Gust.Core.Settings;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Engine;

public sealed partial class GustEngineTests
{
    private const string Ctrl1InputAlarm = "Group Controller 1: its temperature input is not reading; its fans are at 100%";

    private static GustSettings WithGroup(GustSettings s, string id, Func<GroupSettings, GroupSettings> change) =>
        s with { Groups = [.. s.Groups.Select(g => g.Id == id ? change(g) : g)] };

    /// <summary>The graphics card group on its curve (40% at 50 °C, 100% at 80 °C), read at the card.</summary>
    private static GustSettings CardAuto(GustSettings s) => WithGroup(s, GustSettings.GpuId, g => g with { Mode = FanMode.Auto });

    private static Dictionary<string, string> AllPorts(string controller, string group) =>
        Enumerable.Range(1, 5).ToDictionary(p => new FanKey("tt", controller, p).ToString(), _ => group);

    /// <summary>A sensor read where the graphics card is optional (no discrete GPU required).</summary>
    private static void OptionalGpu(GustEngine e, double? cpu, double? gpu) =>
        e.OnTemperatures(new TemperatureSnapshot(cpu, gpu, false, [], false, true));

    private async Task SecondOptionalGpu(GustEngine e, double? cpu, double? gpu)
    {
        _clock.Advance(S(1));
        OptionalGpu(e, cpu, gpu);
        await Tick(e);
    }

    private GustEngine WithMotherboard(FakeDiscovery mb, GustSettings s, int fans = 2) =>
        NewEngine([new ThermaltakeSource(_discovery), new FakeSource(mb, "mb", FanSourceKind.Motherboard, fans)], s);

    [Fact]
    public async Task Groups_DefaultSingleGroup_WritesLikeV1()
    {
        var e = await Started(GustSettings.Default);
        for (var t = 1; t <= 60; t++) await Second(e);
        Assert.Equal(15, TotalWrites()); // Manual 100: the start's 100% Urgent writes stand, nothing more
        AssertPorts(100, RequestPriority.Urgent);

        e.Apply(new SetAllManual(MessageCodec.ProtocolVersion, 40));
        await Second(e);
        AssertPorts(40, RequestPriority.Fan);
        Assert.Equal(30, TotalWrites());
    }

    [Fact]
    public async Task SpeedChoice_SetsEveryGroupAtOnce_IsSaved_AndFollowsTheHotterTemperature()
    {
        var e = await Started(WithGroup(Manual(40, new() { ["quad-2"] = 70 }), "ctrl-1", g => g with { Mode = FanMode.Auto, Input = GroupInput.Gpu }));
        e.Apply(new MaxNow(MessageCodec.ProtocolVersion, true));
        e.Apply(new SetSpeedChoice(MessageCodec.ProtocolVersion, SpeedChoice.Quiet));
        for (var t = 0; t < 12; t++) await SecondOptionalGpu(e, 45, 40);
        AssertPorts(30, RequestPriority.Fan);
        Assert.False(e.BuildState().MaxNow);
        var saved = _store.Load();
        Assert.All(saved.Groups, g => Assert.Equal(SpeedChoiceRules.Apply(g, SpeedChoice.Quiet).Mode, g.Mode));
        Assert.Equal((FanMode.Manual, 100), (saved.Group("pump").Mode, saved.Group("pump").ManualSpeed));
        Assert.Equal((FanMode.Auto, GroupInput.CpuGpuHotter), (saved.Group("gpu").Mode, saved.Group("gpu").Input));

        for (var t = 0; t < 12; t++) await SecondOptionalGpu(e, 45, 70); // only the card is hot: halfway from 60 to 80
        AssertPorts(65, RequestPriority.Fan);

        e.Apply(new SetSpeedChoice(MessageCodec.ProtocolVersion, SpeedChoice.Full));
        await SecondOptionalGpu(e, 45, 40);
        AssertPorts(100, RequestPriority.Fan);

        e.Apply(new SetSpeedChoice(MessageCodec.ProtocolVersion, (SpeedChoice)9)); // refused
        Assert.Equal((FanMode.Manual, 100), (_store.Load().Group("case").Mode, _store.Load().Group("case").ManualSpeed));
    }

    [Fact]
    public async Task Groups_AssignedController_FollowsItsOwnGroup()
    {
        var e = await Started(Manual(40, new() { ["quad-2"] = 70 }));
        Temps(e);
        await Tick(e);
        AssertPorts(70, RequestPriority.Fan, "quad-2");
        AssertPorts(40, RequestPriority.Fan, "quad-1", "trio-1");

        e.Apply(new SetGroupManual(MessageCodec.ProtocolVersion, "ctrl-1", 55));
        await Second(e);
        AssertPorts(55, RequestPriority.Fan, "quad-2");
        AssertPorts(40, RequestPriority.Fan, "quad-1", "trio-1");
        Assert.Equal(10, C("quad-1").Writes.Count);
        Assert.Equal(10, C("trio-1").Writes.Count);
    }

    [Fact]
    public async Task Groups_UnassignedOrUnknownGroup_FallsBackToCase()
    {
        var e = await Started(Manual(40));
        e.SetSettingsForTest(Manual(40) with { Assignments = new() { ["tt|quad-1|1"] = "nope" } }); // not validated
        Temps(e);
        await Tick(e);
        AssertPorts(40, RequestPriority.Fan); // quad-1 port 1 follows the case group like its neighbours
        Assert.Contains("tt|quad-1|1", e.BuildState().Groups.Single(g => g.Id == "case").FanKeys);
    }

    [Fact]
    public async Task Groups_PumpGroup_NeverBelow70_AnyMode()
    {
        var s = WithGroup(Manual(30), "pump", g => g with { ManualSpeed = 70 }) with { Assignments = AllPorts("quad-1", "pump") };
        var e = await Started(s);
        Temps(e, 40, 40);
        await Tick(e);
        AssertPorts(70, RequestPriority.Fan, "quad-1");
        AssertPorts(30, RequestPriority.Fan, "quad-2", "trio-1");

        e.Apply(new SetAllManual(MessageCodec.ProtocolVersion, 30));
        await Second(e, 40, 40);
        e.Apply(new SetMode(MessageCodec.ProtocolVersion, FanMode.Auto));
        await Second(e, 40, 40);
        var pump = e.BuildState().Groups.Single(g => g.Id == "pump");
        Assert.Equal((FanMode.Manual, 70), (pump.Mode, pump.ManualSpeed)); // the global commands left the pump alone
        AssertPorts(70, RequestPriority.Fan, "quad-1");
        AssertPorts(50, RequestPriority.Fan, "quad-2", "trio-1"); // the case curve at 40 °C

        e.Apply(new SetGroupMode(MessageCodec.ProtocolVersion, "pump", FanMode.Auto)); // the pump curve at 40 °C is 70
        for (var t = 0; t < 30; t++) await Second(e, 40, 40);

        // A pump curve below the floor (never accepted by Apply or the validator; set directly) still gives 70: the engine clamps too.
        e.SetSettingsForTest(WithGroup(s, "pump", g => g with { Mode = FanMode.Auto, Curve = [new CurvePoint(30, 30), new CurvePoint(80, 100)] }));
        for (var t = 0; t < 12; t++) await Second(e, 40, 40); // the curve at 40 °C is 44; past the smoother's 10 s hold of 70

        var fanWrites = C("quad-1").Writes.Where(w => w.Priority == RequestPriority.Fan).ToList();
        Assert.NotEmpty(fanWrites);
        Assert.All(fanWrites, w => Assert.True(w.Percent >= 70, $"port {w.Port} written {w.Percent}%"));
        AssertPorts(70, RequestPriority.Fan, "quad-1");
    }

    [Fact]
    public async Task Groups_ApplyBelowFloor_RejectedAndLogged()
    {
        var e = await Started(Manual(40));
        e.Apply(new SetGroupManual(MessageCodec.ProtocolVersion, "pump", 60));
        e.Apply(new SetGroupManual(MessageCodec.ProtocolVersion, "nope", 50));
        e.Apply(new SetGroupCurve(MessageCodec.ProtocolVersion, "pump", [new CurvePoint(50, 60), new CurvePoint(80, 100)]));

        var saved = _store.Load();
        Assert.Equal(100, saved.Group("pump").ManualSpeed);
        Assert.Equal(GustSettings.Default.Group("pump").Curve, saved.Group("pump").Curve);
        Assert.Equal(100, e.BuildState().Groups.Single(g => g.Id == "pump").ManualSpeed);
        Assert.Equal(1, LogCount("ERROR Ignored setGroupManual: group pump: speed 60 is outside 70-100"));
        Assert.Equal(1, LogCount("ERROR Ignored setGroupManual: no group nope"));
        Assert.Equal(1, LogCount("ERROR Ignored setGroupCurve: group pump: curve speed 60 is outside 70-100"));
    }

    [Fact]
    public async Task Groups_SourceMinPercentAboveFloor_Honoured()
    {
        var usb2 = new FakeDiscovery(_clock, FakeDiscovery.Quad("usb2-ctl", 0x2262));
        var e = NewEngine([new ThermaltakeSource(_discovery), new FakeSource(usb2, "usb2", FanSourceKind.UsbController, 3, minPercent: 45)], Manual(30));
        await e.StartAsync().WaitAsync(Wait);
        Temps(e);
        await Tick(e);

        AssertPorts(30, RequestPriority.Fan);
        var ctl = usb2.Get("usb2-ctl");
        Assert.All(Enumerable.Range(1, 3), p => Assert.Equal((45, RequestPriority.Fan), (ctl.LastWrite(p)!.Value.Percent, ctl.LastWrite(p)!.Value.Priority)));
        Assert.DoesNotContain(ctl.Attempts, w => w.Percent < 45);
    }

    [Fact]
    public async Task Groups_InputMissing_OnlyThatGroupGoesTo100AndRecovers()
    {
        var e = await Started(Manual(100, new() { ["quad-2"] = 70 }));
        e.Apply(new SetMode(MessageCodec.ProtocolVersion, FanMode.Auto));
        e.Apply(new SetGroupInput(MessageCodec.ProtocolVersion, "ctrl-1", GroupInput.Gpu));
        OptionalGpu(e, 60, null);
        await Tick(e); // t = 0
        AssertPorts(67, RequestPriority.Fan, "quad-1", "trio-1"); // the case group follows the curve (CPU 60 °C)
        AssertPorts(100, RequestPriority.Urgent, "quad-2");      // still the start's 100%: its target never left 100
        var state = e.BuildState();
        Assert.Contains(Ctrl1InputAlarm, state.Alarms);
        var ctrl1 = state.Groups.Single(g => g.Id == "ctrl-1");
        Assert.Equal((true, 100), (ctrl1.InputMissing, ctrl1.TargetPercent));
        Assert.Equal(1, LogCount("ERROR Alarm: " + Ctrl1InputAlarm));

        await SecondOptionalGpu(e, 60, 45); // t = 1: the GPU reads
        AssertPorts(50, RequestPriority.Fan, "quad-2");
        AssertPorts(67, RequestPriority.Fan, "quad-1", "trio-1");
        Assert.DoesNotContain(Ctrl1InputAlarm, e.BuildState().Alarms);
        Assert.Equal(1, LogCount("INFO Alarm cleared: " + Ctrl1InputAlarm));
    }

    [Fact]
    public async Task Groups_InputStaleOver10s_GroupGoesTo100()
    {
        var e = await Started(Manual(100, new() { ["quad-2"] = 70 }));
        e.Apply(new SetMode(MessageCodec.ProtocolVersion, FanMode.Auto));
        e.Apply(new SetGroupInput(MessageCodec.ProtocolVersion, "ctrl-1", GroupInput.Gpu));
        OptionalGpu(e, 60, 45);
        await Tick(e); // t = 0: the only GPU reading
        AssertPorts(50, RequestPriority.Fan, "quad-2");

        for (var t = 1; t <= 10; t++) await SecondOptionalGpu(e, 60, null);
        AssertPorts(50, RequestPriority.Fan, "quad-2"); // t = 10: 10 s old, still good
        Assert.DoesNotContain(Ctrl1InputAlarm, e.BuildState().Alarms);

        await SecondOptionalGpu(e, 60, null); // t = 11: older than 10 s
        AssertPorts(100, RequestPriority.Fan, "quad-2");
        AssertPorts(67, RequestPriority.Fan, "quad-1", "trio-1"); // the case group (hotter of the two) keeps using the CPU
        Assert.Contains(Ctrl1InputAlarm, e.BuildState().Alarms);
    }

    [Fact]
    public async Task Groups_InputMissingAlarm_NotRaisedWhileWaitingOrGloballyFailSafe()
    {
        var e = await Started(WithGroup(Auto(), "case", g => g with { Input = GroupInput.Cpu }));
        await Tick(e); // no reading yet: the start-up wait, not a group alarm
        Assert.DoesNotContain(e.BuildState().Alarms, a => a.Contains("its temperature input", StringComparison.Ordinal));
        Assert.DoesNotContain("its temperature input", LogText());

        Temps(e, 60, 45);
        await Tick(e); // t = 0: the last reading
        for (var t = 1; t <= 11; t++) await Second(e, temps: false); // t = 11: the CPU reading and the case input are both stale

        var alarms = e.BuildState().Alarms;
        Assert.Equal(["CPU temperature not read for 11 s", "GPU temperature not read for 11 s"], alarms);
        Assert.Equal(1, LogCount("ERROR Alarm: Temperatures not fresh: all fans 100%"));
        Assert.DoesNotContain("its temperature input", LogText());
        AssertPorts(100, RequestPriority.Fan);
    }

    [Fact]
    public async Task Groups_GlobalModeAndAllManual_SkipPumpGroup()
    {
        var e = await Started(Manual(40) with { Assignments = AllPorts("trio-1", "pump") });
        Temps(e);
        await Tick(e);
        e.Apply(new SetMode(MessageCodec.ProtocolVersion, FanMode.Auto));
        e.Apply(new SetAllManual(MessageCodec.ProtocolVersion, 50));
        await Second(e);

        var groups = e.BuildState().Groups;
        var pump = groups.Single(g => g.Id == "pump");
        var caseGroup = groups.Single(g => g.Id == "case");
        Assert.Equal((FanMode.Manual, 100), (pump.Mode, pump.ManualSpeed));
        Assert.Equal((FanMode.Auto, 50), (caseGroup.Mode, caseGroup.ManualSpeed));
        Assert.Equal((FanMode.Manual, 100), (_store.Load().Group("pump").Mode, _store.Load().Group("pump").ManualSpeed));
        Assert.Equal(1, LogCount("INFO Mode set to Auto"));
    }

    [Fact]
    public async Task Groups_GlobalMode_SkipsEmptyGpuGroupOnly()
    {
        // v1 speeds for "ghost" (not connected: ctrl-1 has no fans) and quad-2 (ctrl-2). The gpu group has no fans either.
        // The empty gpu group keeps its own Auto; the empty custom group ctrl-1 follows the global commands like v1 did.
        var e = await Started(CardAuto(Manual(40, new() { ["ghost"] = 60, ["quad-2"] = 70 })));
        Temps(e);
        await Tick(e);
        e.Apply(new SetMode(MessageCodec.ProtocolVersion, FanMode.Auto));
        e.Apply(new SetAllManual(MessageCodec.ProtocolVersion, 50));
        e.Apply(new SetMode(MessageCodec.ProtocolVersion, FanMode.Manual));
        await Second(e);

        var saved = _store.Load();
        Assert.Equal((FanMode.Auto, 100), (saved.Group("gpu").Mode, saved.Group("gpu").ManualSpeed));     // untouched
        Assert.Equal((FanMode.Manual, 50), (saved.Group("ctrl-1").Mode, saved.Group("ctrl-1").ManualSpeed));
        Assert.Equal((FanMode.Manual, 50), (saved.Group("case").Mode, saved.Group("case").ManualSpeed));
        Assert.Equal((FanMode.Manual, 50), (saved.Group("ctrl-2").Mode, saved.Group("ctrl-2").ManualSpeed));
        Assert.Equal((FanMode.Manual, 100), (saved.Group("pump").Mode, saved.Group("pump").ManualSpeed));
        AssertPorts(50, RequestPriority.Fan);
    }

    [Fact]
    public async Task Groups_GlobalCommand_ReachesGroupWhoseControllerIsGone()
    {
        var e = await Started(Manual(100, new() { ["quad-2"] = 40 })); // ctrl-1: Manual 40, quad-2's 5 ports
        Temps(e);
        await Tick(e); // t = 0
        AssertPorts(40, RequestPriority.Fan, "quad-2");
        _discovery.Remove("quad-2");
        for (var t = 1; t <= 5; t++) await Second(e); // t = 5: re-enumeration finds quad-2 gone
        Assert.True(e.BuildState().Controllers.Single(c => c.Key == "quad-2").Gone);

        e.Apply(new SetAllManual(MessageCodec.ProtocolVersion, 70));
        var groups = e.BuildState().Groups;
        Assert.Equal(70, groups.Single(g => g.Id == "ctrl-1").ManualSpeed);
        Assert.Equal(70, _store.Load().Group("ctrl-1").ManualSpeed);
        var pump = groups.Single(g => g.Id == "pump");
        Assert.Equal((FanMode.Manual, 100), (pump.Mode, pump.ManualSpeed));

        // It comes back at the next 5 s re-enumeration and follows the global speed, not its old 40.
        _discovery.Add(FakeDiscovery.Quad("quad-2", 0x2261));
        for (var t = 6; t <= 10; t++) await Second(e);
        AssertPorts(70, RequestPriority.Fan, "quad-2");
        AssertPorts(70, RequestPriority.Fan, "quad-1", "trio-1");
    }

    [Fact]
    public async Task Groups_Smoothing_IsPerGroup()
    {
        var s = WithGroup(WithGroup(Manual(40, new() { ["quad-2"] = 70 }), "case", g => g with { Mode = FanMode.Auto, Input = GroupInput.Cpu }),
            "ctrl-1", g => g with { Mode = FanMode.Auto, Input = GroupInput.Gpu });
        var e = await Started(s);
        Temps(e, 85, 45);
        await Tick(e); // t = 0
        AssertPorts(100, RequestPriority.Urgent, "quad-1", "trio-1"); // the curve at 85 °C is 100: still the start's writes
        AssertPorts(50, RequestPriority.Fan, "quad-2");               // the GPU curve, at once

        for (var t = 1; t <= 10; t++) await Second(e, 60, 45);
        AssertPorts(100, RequestPriority.Urgent, "quad-1", "trio-1"); // the 100 from t = 0 is held for 10 s
        // The CPU average falls over 10 s (85 leaves it at t = 11), then the smoother holds each step for 10 s more.
        for (var t = 11; t <= 21; t++) await Second(e, 60, 45);
        AssertPorts(67, RequestPriority.Fan, "quad-1", "trio-1");
        Assert.All(C("quad-2").Writes.Where(w => w.Priority == RequestPriority.Fan), w => Assert.Equal(50, w.Percent));
    }

    [Fact]
    public async Task Groups_Emergency_ForcesEveryGroupTo100()
    {
        var e = await Started(Manual(40, new() { ["quad-2"] = 70 }));
        Temps(e, 60, 45);
        await Tick(e);
        await Second(e, 100, 45); // one read at the backstop
        AssertPorts(100, RequestPriority.Fan);

        await Second(e, 79, 45); // average (60 + 100 + 79) / 3 = 79.7: clear
        AssertPorts(40, RequestPriority.Fan, "quad-1", "trio-1");
        AssertPorts(70, RequestPriority.Fan, "quad-2");
    }

    [Fact]
    public async Task Groups_HandedOverFan_WrittenAndSealedByFailSafe_OthersLeftAlone()
    {
        var mb = MotherboardChip();
        var e = WithMotherboard(mb, Manual(40) with { HandedOver = ["mb|mb-chip|1"] });
        await e.StartAsync().WaitAsync(Wait);
        var chip = mb.Get("mb-chip");
        Assert.Equal([(1, 100, RequestPriority.Urgent)], chip.Writes.Select(w => (w.Port, w.Percent, w.Priority)));

        Temps(e);
        await Tick(e);
        Assert.Equal((40, RequestPriority.Fan), (chip.LastWrite(1)!.Value.Percent, chip.LastWrite(1)!.Value.Priority));
        Assert.DoesNotContain(chip.Attempts, w => w.Port == 2);

        await e.EnterFinalFailSafeAsync("test").WaitAsync(Wait);
        Assert.True(chip.Sealed);
        Assert.Equal((100, RequestPriority.Urgent), (chip.LastWrite(1)!.Value.Percent, chip.LastWrite(1)!.Value.Priority));
        AssertPorts(100, RequestPriority.Urgent);
        var attempts = chip.Attempts.Count;
        await Second(e);
        Assert.Equal(attempts, chip.Attempts.Count);
        Assert.DoesNotContain(chip.Attempts, w => w.Port == 2);
    }

    [Fact]
    public async Task State_Groups_ReportFloorTargetAndFanKeys()
    {
        var e = await Started(GustSettings.Default);
        Temps(e);
        await Tick(e);
        var groups = e.BuildState().Groups;
        Assert.Equal(["case", "pump", "gpu"], groups.Select(g => g.Id));
        var caseGroup = groups[0];
        Assert.Equal(15, caseGroup.FanKeys.Count);
        Assert.Equal("tt|quad-1|1", caseGroup.FanKeys[0]);
        Assert.Equal((30, 100), (caseGroup.FloorPercent, caseGroup.TargetPercent));
        Assert.Empty(groups[1].FanKeys);
        Assert.Equal(70, groups[1].FloorPercent);
        Assert.Empty(groups[2].FanKeys);
    }

    [Fact]
    public async Task State_PortControlledFlag_FalseForLeftAlone()
    {
        var mb = MotherboardChip();
        var e = WithMotherboard(mb, Manual(40), fans: 3);
        await e.StartAsync().WaitAsync(Wait);
        Temps(e);
        await Tick(e); // t = 0: the chip's fans read, spinning

        var state = e.BuildState();
        var chip = state.Controllers.Single(c => c.Key == "mb-chip");
        Assert.Equal(3, chip.Ports.Count);
        Assert.All(chip.Ports, p => Assert.False(p.Controlled));
        Assert.All(state.Controllers.Where(c => c.Key != "mb-chip").SelectMany(c => c.Ports), p => Assert.True(p.Controlled));
        Assert.Contains("mb|mb-chip|1", state.Groups.Single(g => g.Id == "case").FanKeys);

        // A left-alone device is not watched by the safety monitor: stuck or gone, it raises no alarm and forces no fan to 100%.
        mb.Get("mb-chip").SetStuck(true);
        mb.Remove("mb-chip");
        for (var t = 1; t <= 12; t++) await Second(e); // past a 5 s re-enumeration and the 10 s stuck time
        Assert.Equal(1, LogCount("INFO Controller mb-chip disconnected"));
        Assert.Empty(e.BuildState().Alarms);
        AssertPorts(40, RequestPriority.Fan);
        Assert.Empty(mb.Get("mb-chip").Attempts);
    }
}
