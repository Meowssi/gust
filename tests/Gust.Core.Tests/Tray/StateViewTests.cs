using Gust.Core.Control;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Tests.Fakes;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Tray;

public class StateViewTests
{
    [Fact]
    public void ControlGroups_ExcludePumpAndEmptyGroupsButKeepCase()
    {
        var s = TestStates.Wire(TestStates.Basic() with
        {
            Groups =
            [
                TestStates.Group("case", "Case fans", GroupKind.Case, FanMode.Manual, 70),                     // empty, kept
                TestStates.Group("pump", "Pump", GroupKind.Pump, FanMode.Manual, 100, "tt|quad-1|1"),           // pump: never
                TestStates.Group("gpu", "Graphics card", GroupKind.Gpu, FanMode.Auto, 100),                     // empty: left out
                TestStates.Group("ctrl-1", "Controller 1", GroupKind.Custom, FanMode.Manual, 50, "tt|quad-2|1"), // has fans
                TestStates.Group("board", "Board", GroupKind.Custom, FanMode.Auto, 50, "mb|mb-chip|1"),         // custom, fans all left alone: kept (never written, harmless)
            ],
        }, "mb|mb-chip|1");
        Assert.Equal(["case", "ctrl-1", "board"], StateView.ControlGroups(s).Select(g => g.Id));
    }

    [Fact]
    public void ControlGroups_IncludeCustomGroupWithNoPresentFans_ExcludeEmptyGpuAndPump()
    {
        var s = TestStates.Basic() with
        {
            Controllers = [TestStates.Controller("quad-1", TestStates.Port(1, 1500)) with { Gone = true }], // ctrl-1's controller is gone
            Groups =
            [
                TestStates.Group("case", "Case fans", GroupKind.Case, FanMode.Manual, 70),
                TestStates.Group("pump", "Pump", GroupKind.Pump, FanMode.Manual, 100),
                TestStates.Group("gpu", "Graphics card", GroupKind.Gpu, FanMode.Auto, 100),
                TestStates.Group("ctrl-1", "Controller 1", GroupKind.Custom, FanMode.Manual, 40, "tt|quad-1|1"),
                TestStates.Group("ctrl-2", "Controller 2", GroupKind.Custom, FanMode.Manual, 40, "tt|quad-2|1"), // not found at all
            ],
        };
        Assert.Equal(["case", "ctrl-1", "ctrl-2"], StateView.ControlGroups(s).Select(g => g.Id));

        // A gpu group counts once it has a present controlled fan.
        var withCard = TestStates.Wire(TestStates.WithGroup(s, "gpu", g => g with { FanKeys = ["gpu|card|1"] }));
        Assert.Equal(["case", "gpu", "ctrl-1", "ctrl-2"], StateView.ControlGroups(withCard).Select(g => g.Id));
    }

    [Fact]
    public void OverallMode_NullWhenGroupsDisagree()
    {
        var s = TestStates.Wire(TestStates.Basic() with
        {
            Groups =
            [
                TestStates.Group("case", "Case fans", GroupKind.Case, FanMode.Manual, 70, "tt|quad-1|1"),
                TestStates.Group("pump", "Pump", GroupKind.Pump, FanMode.Auto, 100, "tt|quad-1|2"),   // the pump does not count
                TestStates.Group("gpu", "Graphics card", GroupKind.Gpu, FanMode.Auto, 100),             // no fans: does not count
            ],
        });
        Assert.Equal(FanMode.Manual, StateView.OverallMode(s));

        var mixed = TestStates.AddGroup(s, TestStates.Group("ctrl-1", "Controller 1", GroupKind.Custom, FanMode.Auto, 70, "tt|quad-2|1"));
        Assert.Null(StateView.OverallMode(mixed));
        Assert.Equal(FanMode.Auto, StateView.OverallMode(TestStates.WithMode(mixed, FanMode.Auto)));
    }

    [Fact]
    public void GroupIdOf_UsesFirstPortsGroupElseCase()
    {
        var s = TestStates.Basic() with
        {
            Controllers =
            [
                TestStates.Controller("quad-1", TestStates.Port(1, 1500), TestStates.Port(2, 1500)),
                TestStates.Controller("quad-2", TestStates.Port(1, 1500)),
                TestStates.Controller("trio-1"),
            ],
            Groups =
            [
                TestStates.Group("case", "Case fans", GroupKind.Case, FanMode.Manual, 70, "tt|quad-1|2", "tt|quad-2|1"),
                TestStates.Group("pump", "Pump", GroupKind.Pump, FanMode.Manual, 100),
                TestStates.Group("gpu", "Graphics card", GroupKind.Gpu, FanMode.Auto, 100),
                TestStates.Group("ctrl-1", "Controller 1", GroupKind.Custom, FanMode.Manual, 50, "tt|quad-1|1"),
            ],
        };
        Assert.Equal("ctrl-1", StateView.GroupIdOf(s, "quad-1")); // port 1 decides, not port 2
        Assert.Equal("case", StateView.GroupIdOf(s, "quad-2"));
        Assert.Equal("case", StateView.GroupIdOf(s, "trio-1"));   // no ports
        Assert.Equal("case", StateView.GroupIdOf(s, "nope"));     // not listed
    }
    [Fact]
    public void BoardFans_OnlyMbControllers_InPortOrder()
    {
        var s = TrayCommandsBoardTests.Board();
        var chip = s.Controllers[1];
        // Ports listed out of order, plus a gone board chip: rows follow device then port order; a gone chip keeps its rows (shown "not found").
        s = s with
        {
            Controllers =
            [
                s.Controllers[0],
                chip with { Ports = [chip.Ports[2], chip.Ports[0], chip.Ports[1]] },
                chip with { Key = "/lpc/other/0", Gone = true },
            ],
        };
        var rows = StateView.BoardFans(s).Where(r => !r.Gone).ToList();
        Assert.Equal(["CPU Fan", "Pump Fan", "System Fan #1"], rows.Select(r => r.Name));
        Assert.Equal(["mb|/lpc/nct6687d/0|0", "mb|/lpc/nct6687d/0|1", "mb|/lpc/nct6687d/0|2"], rows.Select(r => r.FanKey));
        var pump = rows[1];
        Assert.Equal(1800, pump.Rpm);
        Assert.Equal(70, pump.Percent);
        Assert.True(pump.CanControl);
        Assert.True(pump.Controlled);
        Assert.False(rows[0].Controlled);
        Assert.False(rows[2].CanControl);
        Assert.Empty(StateView.BoardFans(TestStates.Wire(TestStates.Basic() with
        {
            Groups = [TestStates.Group("case", "Case fans", GroupKind.Case, FanMode.Manual, 70, "tt|quad-1|1")],
        })));
    }

    [Fact]
    public void ChipFans_BySource_BoardAndCardApart()
    {
        var board = TrayCommandsBoardTests.Board();
        var chip = board.Controllers[1];
        var s = board with { Controllers = [.. board.Controllers, chip with { Key = "/gpu-nvidia/0", Source = "gpu", Ports = [chip.Ports[0]] }] };
        Assert.Equal(3, StateView.BoardFans(s).Count);
        var card = Assert.Single(StateView.ChipFans(s, "gpu"));
        Assert.Equal("gpu|/gpu-nvidia/0|0", card.FanKey);
        Assert.Empty(StateView.ChipFans(board, "gpu"));
    }

    [Fact]
    public void BoardFans_PumpGroupFlag()
    {
        var rows = StateView.BoardFans(TrayCommandsBoardTests.Board());
        Assert.Equal(["case", "pump", "case"], rows.Select(r => r.GroupId));
        Assert.Equal([false, true, false], rows.Select(r => r.InPumpGroup));
    }

    [Fact]
    public void ShowFanAppWarning_NeedsRunningAppAndControlledBoardFan()
    {
        var board = TrayCommandsBoardTests.Board(); // Pump Fan is handed over
        var running = new FanAppState("afterburner", "MSI Afterburner", true, false);
        Assert.True(StateView.ShowFanAppWarning(board with { FanApps = [running] }));
        Assert.False(StateView.ShowFanAppWarning(board with { FanApps = [running with { Running = false, AutoClose = true }] }));
        Assert.False(StateView.ShowFanAppWarning(board));

        // Only USB fans controlled (every board fan left alone): no warning.
        var chip = board.Controllers[1];
        var leftAlone = board with
        {
            FanApps = [running],
            Controllers = [board.Controllers[0], chip with { Ports = [.. chip.Ports.Select(p => p with { Controlled = false })] }],
        };
        Assert.False(StateView.ShowFanAppWarning(leftAlone));
        // A gone board chip does not count.
        Assert.False(StateView.ShowFanAppWarning(board with { FanApps = [running], Controllers = [board.Controllers[0], chip with { Gone = true }] }));
    }

    [Fact]
    public void SpinningFanCount_SkipsNoFan()
    {
        var s = TestStates.Basic() with
        {
            Controllers = [TestStates.Controller("quad-1", TestStates.Port(1, 1500), TestStates.Port(2, 0, noFan: true), TestStates.Port(3, 1400))],
            Groups = [TestStates.Group("case", "Case fans", GroupKind.Case, FanMode.Manual, 70, "tt|quad-1|1", "tt|quad-1|2", "tt|quad-1|3")],
        };
        Assert.Equal(2, StateView.SpinningFanCount(s.Groups[0], s));
    }

    [Fact]
    public void SharedManualSpeed_HighestAndMixed()
    {
        var s = TestStates.AddGroup(TestStates.Basic(), TestStates.Group("ctrl-1", "Controller 1", GroupKind.Custom, FanMode.Manual, 70, "tt|quad-2|1"));
        Assert.Equal((70, false), StateView.SharedManualSpeed(s));
        var mixed = TestStates.WithGroup(s, "ctrl-1", g => g with { ManualSpeed = 85 });
        Assert.Equal((85, true), StateView.SharedManualSpeed(mixed));
        // The pump group is not a control group, so its speed is no difference.
        Assert.Equal((70, false), StateView.SharedManualSpeed(TestStates.WithGroup(s, "pump", g => g with { ManualSpeed = 90 })));
        Assert.Null(StateView.SharedManualSpeed(s with { Groups = [s.Groups[1]] }));
    }

    [Fact]
    public void ControlGroups_GpuGroupWithOnlyReleasingFan_LeftOut()
    {
        var s = TestStates.Wire(TestStates.Basic() with
        {
            Groups =
            [
                TestStates.Group("case", "Case fans", GroupKind.Case, FanMode.Manual, 70),
                TestStates.Group("pump", "Pump", GroupKind.Pump, FanMode.Manual, 100),
                TestStates.Group("gpu", "Graphics card", GroupKind.Gpu, FanMode.Auto, 100, "gpu|card|1"),
            ],
        });
        Assert.Equal(["case", "gpu"], StateView.ControlGroups(s).Select(g => g.Id));
        var card = s.Controllers.Single(c => c.Key == "card");
        var releasing = s with { Controllers = [card with { Ports = [.. card.Ports.Select(p => p with { Releasing = true })] }] };
        Assert.Equal(["case"], StateView.ControlGroups(releasing).Select(g => g.Id)); // matches GustEngine.GlobalGroupFilterLocked
    }

    [Fact]
    public void FanAppRows_AutoCloseAlwaysListed_WarningOnlyWhenTheyCanFight()
    {
        var board = TrayCommandsBoardTests.Board(); // Pump Fan is handed over
        var chip = board.Controllers[1];
        var leftAlone = board with { Controllers = [board.Controllers[0], chip with { Ports = [.. chip.Ports.Select(p => p with { Controlled = false })] }] };
        var afterburner = new FanAppState("afterburner", "MSI Afterburner", Running: true, AutoClose: false);
        var fanControl = new FanAppState("fancontrol", "FanControl", Running: false, AutoClose: true);

        // An app set to close on its own is listed even when it is not running and no board fan is controlled, so it can be turned off.
        var rows = StateView.FanAppRows(leftAlone with { FanApps = [afterburner, fanControl] });
        Assert.Equal([new FanAppRow("fancontrol", "FanControl", false, true, false)], rows);

        // A running app with a controlled board fan: listed with the warning.
        rows = StateView.FanAppRows(board with { FanApps = [afterburner, fanControl] });
        Assert.Equal([new FanAppRow("afterburner", "MSI Afterburner", true, false, true), new FanAppRow("fancontrol", "FanControl", false, true, false)], rows);

        // Running and set to close, no controlled board fan: listed, no warning.
        rows = StateView.FanAppRows(leftAlone with { FanApps = [afterburner with { AutoClose = true }] });
        Assert.Equal([new FanAppRow("afterburner", "MSI Afterburner", true, true, false)], rows);

        Assert.Empty(StateView.FanAppRows(leftAlone with { FanApps = [afterburner] }));
    }

    [Fact]
    public void BoardFans_GoneDevice_RowsKeptAsNotFound()
    {
        var board = TrayCommandsBoardTests.Board();
        var chip = board.Controllers[1];
        var rows = StateView.BoardFans(board with { Controllers = [board.Controllers[0], chip with { Gone = true }] });

        Assert.Equal(["CPU Fan", "Pump Fan", "System Fan #1"], rows.Select(r => r.Name));
        Assert.All(rows, r => Assert.True(r.Gone));
        Assert.Equal(["mb|/lpc/nct6687d/0|0", "mb|/lpc/nct6687d/0|1", "mb|/lpc/nct6687d/0|2"], rows.Select(r => r.FanKey));
        Assert.All(StateView.BoardFans(board), r => Assert.False(r.Gone));
    }

    [Fact]
    public void PumpLeavesPumpGroup_OnlyForPumpNamedFanFromPumpToNonPump()
    {
        var board = TrayCommandsBoardTests.Board(); // "Pump Fan" (port 1) in the pump group; "CPU Fan" (port 0) in case
        const string pump = "mb|/lpc/nct6687d/0|1", cpu = "mb|/lpc/nct6687d/0|0";
        Assert.True(StateView.PumpLeavesPumpGroup(board, pump, "case"));
        Assert.False(StateView.PumpLeavesPumpGroup(board, pump, "pump"));          // stays
        Assert.False(StateView.PumpLeavesPumpGroup(board, cpu, "pump"));           // into the pump group: no question
        var custom = TestStates.AddGroup(board, TestStates.Group("pump-2", "Pump 2", GroupKind.Pump, FanMode.Manual, 80));
        Assert.False(StateView.PumpLeavesPumpGroup(custom, pump, "pump-2"));       // pump group to pump group
        Assert.False(StateView.PumpLeavesPumpGroup(board, "mb|/lpc/nct6687d/0|9", "case")); // unknown fan

        // A fan named "pump" in any case, in a pump group, moved out: asked. One not named so: not asked.
        var renamed = board with
        {
            Controllers = [board.Controllers[0], board.Controllers[1] with
            {
                Ports = [.. board.Controllers[1].Ports.Select(p => p.Port == 1 ? p with { Name = "AIO PUMP" } : p)],
            }],
        };
        Assert.True(StateView.PumpLeavesPumpGroup(renamed, pump, "case"));
        var plain = board with
        {
            Controllers = [board.Controllers[0], board.Controllers[1] with
            {
                Ports = [.. board.Controllers[1].Ports.Select(p => p.Port == 1 ? p with { Name = "System Fan #2" } : p)],
            }],
        };
        Assert.False(StateView.PumpLeavesPumpGroup(plain, pump, "case"));
    }
}
