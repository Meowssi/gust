using Gust.Core.Control;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Tests.Fakes;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Tray;

public class TrayCommandsGroupTests
{
    private const int V = MessageCodec.ProtocolVersion;

    [Fact]
    public void GroupManual_SendsSetGroupManual_OnlyOnChange()
    {
        var s = TestStates.Basic(); // case Manual 70
        Assert.Empty(TrayCommands.GroupManual(s, "case", 70));
        Assert.Equal([new SetGroupManual(V, "case", 45)], TrayCommands.GroupManual(s, "case", 45));
        Assert.Equal([new SetGroupManual(V, "pump", 80)], TrayCommands.GroupManual(s, "pump", 80));
        Assert.Throws<ArgumentException>(() => TrayCommands.GroupManual(s, "nope", 50));
        Assert.Throws<ArgumentException>(() => TrayCommands.GroupManual(s, "case", 101));
    }

    [Fact]
    public void GroupManual_BelowGroupFloor_Throws()
    {
        var s = TestStates.Basic();
        Assert.Throws<ArgumentException>(() => TrayCommands.GroupManual(s, "pump", 60));
        Assert.Throws<ArgumentException>(() => TrayCommands.GroupManual(s, "case", 29));
        Assert.Equal([new SetGroupManual(V, "pump", 70)], TrayCommands.GroupManual(s, "pump", 70));
    }

    [Fact]
    public void GroupManual_WhileAuto_PrecededBySetGroupMode()
    {
        var auto = TestStates.WithGroup(TestStates.Basic(), "case", g => g with { Mode = FanMode.Auto });
        Assert.Equal([new SetGroupMode(V, "case", FanMode.Manual), new SetGroupManual(V, "case", 70)], TrayCommands.GroupManual(auto, "case", 70));
        Assert.Equal([new SetGroupManual(V, "pump", 80)], TrayCommands.GroupManual(auto, "pump", 80)); // only that group's mode counts

        var max = TestStates.Basic() with { MaxNow = true };
        Assert.Equal([new SetGroupMode(V, "case", FanMode.Manual), new SetGroupManual(V, "case", 70)], TrayCommands.GroupManual(max, "case", 70));
    }

    [Fact]
    public void Mode_SendsSetMode_WhenAnyControlGroupDiffers_ElseNothing()
    {
        var s = TestStates.AddGroup(TestStates.Basic(), TestStates.Group("ctrl-1", "Controller 1", GroupKind.Custom, FanMode.Manual, 50, "tt|quad-2|1"));
        Assert.Empty(TrayCommands.Mode(s, FanMode.Manual));
        var custom = TestStates.WithGroup(s, "ctrl-1", g => g with { Mode = FanMode.Auto });
        Assert.Equal([new SetMode(V, FanMode.Manual)], TrayCommands.Mode(custom, FanMode.Manual));
        Assert.Equal([new SetMode(V, FanMode.Auto)], TrayCommands.Mode(s, FanMode.Auto));

        // The pump is never changed by the global mode, so a pump in Auto is no difference.
        var pumpAuto = TestStates.WithGroup(s, "pump", g => g with { Mode = FanMode.Auto });
        Assert.Empty(TrayCommands.Mode(pumpAuto, FanMode.Manual));

        // Picking a mode ends Max now, so the current mode is sent again while it is on.
        Assert.Equal([new SetMode(V, FanMode.Manual)], TrayCommands.Mode(s with { MaxNow = true }, FanMode.Manual));
    }

    [Fact]
    public void GlobalCommands_SkipGpuGroupWithoutControlledFans()
    {
        // The default gpu group: Auto, no fans. It is no difference to the global mode or "all fans" speed, so it keeps its Auto.
        var s = TestStates.WithGroup(TestStates.Basic(), "gpu", g => g with { Mode = FanMode.Auto, ManualSpeed = 100 });
        Assert.Empty(TrayCommands.Mode(s, FanMode.Manual));
        Assert.Empty(TrayCommands.AllManual(s, 70));
        Assert.Equal([new SetAllManual(V, 40)], TrayCommands.AllManual(s, 40)); // no setMode first: only the case group counts

        // The same gpu group with a controlled fan (a card handed over) counts.
        var card = TestStates.Wire(TestStates.WithGroup(s, "gpu", g => g with { FanKeys = ["gpu|card|1"] }));
        Assert.Equal([new SetMode(V, FanMode.Manual)], TrayCommands.Mode(card, FanMode.Manual));
        Assert.Equal([new SetMode(V, FanMode.Manual), new SetAllManual(V, 70)], TrayCommands.AllManual(card, 70));

        // A custom group counts even when its fans are all left alone or its controller is gone: a returning controller then
        // follows the global value.
        var leftAlone = TestStates.Wire(s with { Groups = [.. s.Groups, TestStates.Group("mb", "Board", GroupKind.Custom, FanMode.Auto, 50, "mb|mb-chip|1")] },
            "mb|mb-chip|1");
        Assert.Equal([new SetMode(V, FanMode.Manual)], TrayCommands.Mode(leftAlone, FanMode.Manual));
        Assert.Equal([new SetMode(V, FanMode.Manual), new SetAllManual(V, 70)], TrayCommands.AllManual(leftAlone, 70));
        var gone = s with { Groups = [.. s.Groups, TestStates.Group("ctrl-1", "Controller 1", GroupKind.Custom, FanMode.Auto, 50, "tt|quad-2|1")] };
        Assert.Equal([new SetMode(V, FanMode.Manual), new SetAllManual(V, 70)], TrayCommands.AllManual(gone, 70));
    }

    [Fact]
    public void GroupInput_SendsOnlyOnChange()
    {
        var s = TestStates.Basic(); // every group CpuGpuHotter
        Assert.Empty(TrayCommands.GroupInput(s, "case", GroupInput.CpuGpuHotter));
        Assert.Equal([new SetGroupInput(V, "case", GroupInput.Gpu)], TrayCommands.GroupInput(s, "case", GroupInput.Gpu));
        Assert.Throws<ArgumentException>(() => TrayCommands.GroupInput(s, "nope", GroupInput.Cpu));
        Assert.Throws<ArgumentException>(() => TrayCommands.GroupInput(s, "case", (GroupInput)7));
    }

    [Fact]
    public void GroupCurve_CheckedAgainstGroupFloor()
    {
        var s = TestStates.Basic();
        Assert.Throws<ArgumentException>(() => TrayCommands.GroupCurve(s, "pump", [new CurvePoint(50, 60), new CurvePoint(80, 100)]));
        Assert.Throws<ArgumentException>(() => TrayCommands.GroupCurve(s, "nope", [new CurvePoint(50, 70), new CurvePoint(80, 100)]));
        Assert.Empty(TrayCommands.GroupCurve(s, "pump", [new CurvePoint(50, 70), new CurvePoint(80, 100)])); // unchanged

        CurvePoint[] curve = [new(40, 75), new(85, 100)];
        var sent = Assert.Single(TrayCommands.GroupCurve(s, "pump", curve));
        var c = Assert.IsType<SetGroupCurve>(sent);
        Assert.Equal("pump", c.GroupId);
        Assert.Equal(curve, c.Points);
    }
}
