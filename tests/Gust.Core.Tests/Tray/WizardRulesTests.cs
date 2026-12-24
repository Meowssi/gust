using Gust.Core.Cases;
using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Lighting;
using Gust.Core.Settings;
using Gust.Core.Tests.Fakes;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Tray;

public class WizardRulesTests
{
    [Theory]
    [InlineData(40, 100, 100)]
    [InlineData(100, 100, 100)]
    [InlineData(null, 100, 100)]
    [InlineData(70, 70, 70)]
    public void Identify_Raise_AllowsEqualOrHigher(int? current, int requested, int expected) =>
        Assert.Equal(expected, IdentifyRule.Raise(current, requested));

    [Theory]
    [InlineData(70, 69)]
    [InlineData(100, 40)]
    [InlineData(40, 101)]
    [InlineData(null, -1)]
    public void Identify_Raise_NeverLowersAndStaysInRange(int? current, int requested) =>
        Assert.Null(IdentifyRule.Raise(current, requested));

    [Fact]
    public void Identify_Restore_ControlledGoesBack_LeftAloneGoesToHardware()
    {
        Assert.Equal(55, IdentifyRule.Restore(true, 55));
        Assert.Equal(100, IdentifyRule.Restore(true, null)); // unknown: stay at the safe speed
        Assert.Null(IdentifyRule.Restore(false, 55));
    }

    private static State WithBoard(bool coolerLiquid = false)
    {
        var s = TestStates.Basic();
        var ports = new[]
        {
            new PortState(0, 900, 40, 100, false, false, false, "CPU Fan", true, false, false),
            new PortState(1, 1800, 60, 100, false, false, false, "Pump Fan", true, false, false),
            new PortState(2, 800, 40, 100, false, false, false, "System Fan #1", true, false, false),
            new PortState(3, 0, null, 100, true, false, false, "System Fan #2", false, false, false),
        };
        return s with { Controllers = [new ControllerState("/lpc/n/0", 0, ControllerFamily.Motherboard, true, false, false, ports, FanSourceIds.Motherboard)] };
    }

    [Fact]
    public void PumpGuess_NameSaysPump_CpuHeaderOnlyWithLiquidCooler()
    {
        Assert.Equal(["mb|/lpc/n/0|1"], PumpGuess.Suspects(WithBoard(), false));
        Assert.Equal(["mb|/lpc/n/0|0", "mb|/lpc/n/0|1"], PumpGuess.Suspects(WithBoard(), true));
    }

    [Fact]
    public void ConfirmPumps_SendsEveryTickedHeader_TheOnesGustTickedToo()
    {
        var s = WithBoard();
        var ticked = PumpGuess.Suspects(s, coolerIsLiquid: true); // ticked for the user, who only presses Next
        var cmds = TrayCommands.ConfirmPumps(s, ticked);
        Assert.Equal(["mb|/lpc/n/0|0", "mb|/lpc/n/0|1"], cmds.Cast<SetFanGroup>().Select(c => c.FanKey));
        Assert.All(cmds.Cast<SetFanGroup>(), c => Assert.Equal(GustSettings.PumpId, c.GroupId));
        var saved = TestStates.WithGroup(s, "pump", g => g with { FanKeys = [.. ticked] });
        Assert.Empty(TrayCommands.ConfirmPumps(saved, ticked));
        // A pump group of the user's own is left as it is, and so is a header whose board has gone.
        var own = s with { Groups = [.. s.Groups, TestStates.Group("mine", "My pump", GroupKind.Pump, FanMode.Manual, 80, [.. ticked])] };
        Assert.Empty(TrayCommands.ConfirmPumps(own, ticked));
        Assert.Empty(TrayCommands.ConfirmPumps(s with { Controllers = [.. s.Controllers.Select(c => c with { Gone = true })] }, ticked));
    }

    [Fact]
    public void SetPump_Untick_LeavesOnlyAPumpGroup()
    {
        const string key = "mb|/lpc/n/0|1";
        var s = WithBoard();
        Assert.Empty(TrayCommands.SetPump(s, key, false)); // in no pump group: its own group is not touched
        var inPump = TestStates.WithGroup(s, "pump", g => g with { FanKeys = [key] });
        Assert.Equal([new SetFanGroup(MessageCodec.ProtocolVersion, key, GustSettings.CaseId)], TrayCommands.SetPump(inPump, key, false));
        Assert.Empty(TrayCommands.SetPump(inPump, key, true));
        // Unticked and ticked again before the next state: this state still shows the old group, but the second move must be sent.
        Assert.Equal([new SetFanGroup(MessageCodec.ProtocolVersion, key, GustSettings.PumpId)], TrayCommands.SetPump(inPump, key, true, alreadyMoved: true));
        Assert.True(StateView.PumpLeavesPumpGroup(inPump, key, GustSettings.CaseId)); // so the setup asks first
        var aio = inPump with { Controllers = [.. inPump.Controllers.Select(c => c with { Ports = [.. c.Ports.Select(p => p.Port == 1 ? p with { Name = "AIO" } : p)] })] };
        Assert.True(StateView.PumpLeavesPumpGroup(aio, key, GustSettings.CaseId));
    }

    [Fact]
    public void HandBackQuestion_OnlyForAFanGustRuns()
    {
        var s = TrayCommandsBoardTests.Board();
        const string chip = "mb|/lpc/nct6687d/0|";
        Assert.Equal(TrayText.HandBackWarning(pump: true), TrayText.HandBackQuestion(StateView.ChipFan(s, chip + "1")));
        Assert.Null(TrayText.HandBackQuestion(StateView.ChipFan(s, chip + "0"))); // left alone already
        Assert.Null(TrayText.HandBackQuestion(StateView.ChipFan(s, chip + "9")));
        Assert.Null(TrayText.HandBackQuestion(StateView.ChipFan(s, "not a key")));
    }

    [Fact]
    public void HandOverAll_PumpsToPumpGroup_ThenHandsOverEveryControllableFan()
    {
        var cmds = TrayCommands.HandOverAll(WithBoard(), ["mb|/lpc/n/0|1"]);
        Assert.Equal(new SetFanGroup(MessageCodec.ProtocolVersion, "mb|/lpc/n/0|1", GustSettings.PumpId), cmds[0]);
        var handed = cmds.OfType<SetHandedOver>().Select(c => c.FanKey).ToArray();
        Assert.Equal(["mb|/lpc/n/0|0", "mb|/lpc/n/0|1", "mb|/lpc/n/0|2"], handed); // port 3 can't be controlled
        Assert.All(cmds.OfType<SetHandedOver>(), c => Assert.True(c.On));
    }

    [Fact]
    public void HandOverAll_PumpNamedHeaderNotTicked_IsLeftAlone()
    {
        var cmds = TrayCommands.HandOverAll(WithBoard(), []); // "Pump Fan" is not ticked
        Assert.DoesNotContain(cmds, c => c is SetHandedOver { FanKey: "mb|/lpc/n/0|1" });
        Assert.Contains(cmds, c => c is SetHandedOver { FanKey: "mb|/lpc/n/0|0" });
    }

    [Fact]
    public void HandOverAll_SkipsFansAlreadyHandedOver()
    {
        var s = WithBoard();
        var c = s.Controllers[0];
        s = s with { Controllers = [c with { Ports = [.. c.Ports.Select(p => p.Port == 0 ? p with { Controlled = true } : p)] }] };
        Assert.DoesNotContain(TrayCommands.HandOverAll(s, []), x => x is SetHandedOver { FanKey: "mb|/lpc/n/0|0" });
    }

    [Fact]
    public void PlaceFan_NeedsCase_ThenSendsOnlyOnChange()
    {
        var s = TestStates.Basic();
        Assert.Throws<ArgumentException>(() => TrayCommands.PlaceFan(s, "tt|quad-1|1", "side-1"));
        s = s with { Case = new CaseSetup("lian-li-o11-vision", "dual", "", []) };
        Assert.Equal([new SetFanSlot(MessageCodec.ProtocolVersion, "tt|quad-1|1", "side-1")], TrayCommands.PlaceFan(s, "tt|quad-1|1", "side-1"));
        s = s with { Case = s.Case! with { Slots = new() { ["tt|quad-1|1"] = "side-1" } } };
        Assert.Empty(TrayCommands.PlaceFan(s, "tt|quad-1|1", "side-1"));
        Assert.Throws<ArgumentException>(() => TrayCommands.PlaceFan(s, "tt|quad-1|1", "top-1"));
    }

    [Fact]
    public void Case_SendsOnChange_RefusesWrongTemplate()
    {
        var s = TestStates.Basic();
        Assert.Single(TrayCommands.Case(s, "lian-li-o11-vision", "dual", "side"));
        s = s with { Case = new CaseSetup("lian-li-o11-vision", "dual", "side", []) };
        Assert.Empty(TrayCommands.Case(s, "lian-li-o11-vision", "dual", "side"));
        Assert.Throws<ArgumentException>(() => TrayCommands.Case(s, "lian-li-o11-vision", "tower"));
    }

    [Fact]
    public void FanColour_FollowsTheStateLighting_BlackWhenOff()
    {
        var s = TestStates.Basic() with { Lighting = new LightingSettings(Effect.Solid, new Rgb(10, 200, 30), 100, 2) };
        Assert.Equal(new Rgb(10, 200, 30), CaseColours.OfFan(s, "tt|quad-1|1", TimeSpan.Zero));
        s = s with { Lighting = s.Lighting with { Effect = Effect.Off } };
        Assert.Equal(new Rgb(0, 0, 0), CaseColours.OfFan(s, "tt|quad-1|1", TimeSpan.FromSeconds(3)));
    }
}

public class CaseFansTests
{
    [Fact]
    public void List_SkipsEmptyPortsAndGoneDevices_NamesAndPlaces()
    {
        var s = TestStates.Basic() with
        {
            Controllers =
            [
                new ControllerState("q1", 0, ControllerFamily.RiingQuad, true, false, false,
                    [new PortState(1, 1500, 70, 70, false, false, true, "Port 1", true, false, false), new PortState(2, 0, null, 100, true, false, true, "Port 2", true, false, false)], FanSourceIds.Thermaltake),
                new ControllerState("q2", 0, ControllerFamily.RiingQuad, true, false, false,
                    [new PortState(1, 1400, 70, 70, false, false, true, "Port 1", true, false, false)], FanSourceIds.Thermaltake),
                new ControllerState("mb", 0, ControllerFamily.Motherboard, true, true, false,
                    [new PortState(0, 900, 40, 100, false, false, false, "CPU Fan", true, false, false)], FanSourceIds.Motherboard),
            ],
            Case = new CaseSetup("custom", "tower", "", new() { ["tt|q2|1"] = "front-1" }),
        };
        var fans = CaseFans.List(s);
        Assert.Equal(["tt|q1|1", "tt|q2|1"], fans.Select(f => f.Key));
        Assert.Equal("Riing Quad 1 · Port 1", fans[0].Name);
        Assert.Null(fans[0].Slot);
        Assert.Equal("front-1", fans[1].Slot);
        Assert.All(fans, f => Assert.True(f.HasLights));
    }
}
