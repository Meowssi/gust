using Gust.Core.Devices;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Settings;
using Gust.Core.Tests.Fakes;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Tray;

/// <summary>The simpler window (2026-12-07 design): empty headers, one app banner, placing fans for the user.</summary>
public class SimpleWindowTests
{
    private const string Board = "/lpc/n/0";

    // Port 0 CPU Fan spinning, left alone. Port 1 pump, handed over. Port 2 empty, left alone. Port 3 empty but handed over.
    private static State WithBoard()
    {
        var ports = new[]
        {
            new PortState(0, 900, 40, 100, false, false, false, "CPU Fan", true, false, false),
            new PortState(1, 1800, 60, 100, false, false, true, "Pump Fan", true, false, false),
            new PortState(2, 0, 0, 100, true, false, false, "System Fan #1", true, false, false),
            new PortState(3, 0, 0, 100, true, false, true, "System Fan #2", true, false, false),
        };
        return TestStates.Basic() with { Controllers = [new ControllerState(Board, 0, ControllerFamily.Motherboard, true, false, false, ports, FanSourceIds.Motherboard)] };
    }

    [Fact]
    public void ChipFans_CarryNoFan()
    {
        Assert.Equal([false, false, true, true], StateView.BoardFans(WithBoard()).Select(r => r.NoFan));
    }

    [Fact]
    public void ShownChipFans_HidesEmptyHeadersGustDoesNotControl()
    {
        var (rows, hidden) = StateView.ShownChipFans(WithBoard(), FanSourceIds.Motherboard, showEmpty: false);
        Assert.Equal(["CPU Fan", "Pump Fan", "System Fan #2"], rows.Select(r => r.Name)); // the handed-over empty header stays
        Assert.Equal(1, hidden);

        var (all, none) = StateView.ShownChipFans(WithBoard(), FanSourceIds.Motherboard, showEmpty: true);
        Assert.Equal(4, all.Count);
        Assert.Equal(0, none);
    }

    [Fact]
    public void ShownChipFans_KeepsAnEmptyHeaderWhileItIsBeingGivenBack()
    {
        var s = WithBoard();
        var c = s.Controllers[0];
        s = s with { Controllers = [c with { Ports = [.. c.Ports.Select(p => p.Port == 2 ? p with { Releasing = true } : p)] }] };
        Assert.Contains(StateView.ShownChipFans(s, FanSourceIds.Motherboard, false).Rows, r => r.Name == "System Fan #1");
    }

    [Fact]
    public void ShownChipFans_NeverHidesGraphicsCardFans()
    {
        // A card stops its fans when cool: a stopped card fan is still a fan.
        var s = WithBoard();
        s = s with { Controllers = [s.Controllers[0] with { Key = "/gpu-nvidia/0", Family = ControllerFamily.GraphicsCard, Source = FanSourceIds.GraphicsCard }] };
        var (rows, hidden) = StateView.ShownChipFans(s, FanSourceIds.GraphicsCard, showEmpty: false);
        Assert.Equal(4, rows.Count);
        Assert.Equal(0, hidden);
    }

    [Fact]
    public void HandOverAll_SkipsEmptyHeaders()
    {
        var s = WithBoard();
        var c = s.Controllers[0];
        s = s with { Controllers = [c with { Ports = [.. c.Ports.Select(p => p with { Controlled = false })] }] };
        var handed = TrayCommands.HandOverAll(s, ["mb|/lpc/n/0|1"]).OfType<SetHandedOver>().Select(x => x.FanKey).ToArray();
        Assert.Equal(["mb|/lpc/n/0|0", "mb|/lpc/n/0|1"], handed);
    }

    [Fact]
    public void GiveBackEmpty_ReleasesOnlyDrivenEmptyHeaders()
    {
        var handed = TrayCommands.GiveBackEmpty(WithBoard()).Cast<SetHandedOver>().ToArray();
        Assert.Equal(["mb|/lpc/n/0|3"], handed.Select(x => x.FanKey));
        Assert.All(handed, x => Assert.False(x.On));
        Assert.Null(TrayText.EmptyDrivenLine(0));
        Assert.Equal("2 headers Gust drives have no fans on them.", TrayText.EmptyDrivenLine(2));
    }

    [Fact]
    public void FightingApps_RunningAppsOnlyWhileGustControlsABoardFan()
    {
        var apps = new[]
        {
            new FanAppState("msi-center", "MSI Center", true, false),
            new FanAppState("cam", "NZXT CAM", true, true),
            new FanAppState("afterburner", "MSI Afterburner", false, false),
        };
        Assert.Equal(["MSI Center", "NZXT CAM"], StateView.FightingApps(WithBoard() with { FanApps = apps }));
        Assert.Empty(StateView.FightingApps(TestStates.Basic() with { FanApps = apps })); // no board fan controlled
    }

    [Theory]
    [InlineData(new[] { "MSI Center" }, "MSI Center is running and may fight Gust over the fans it controls.")]
    [InlineData(new[] { "MSI Center", "NZXT CAM" }, "MSI Center and NZXT CAM are running and may fight Gust over the fans it controls.")]
    [InlineData(new[] { "A", "B", "C" }, "A, B and C are running and may fight Gust over the fans it controls.")]
    public void FanAppsBanner_NamesEveryApp(string[] names, string expected) =>
        Assert.Equal(expected, TrayText.FanAppsBanner(names));

    [Fact]
    public void EmptyHeaderLines()
    {
        Assert.Null(TrayText.EmptyHeadersLine(0, false));
        Assert.Equal("1 empty header hidden", TrayText.EmptyHeadersLine(1, false));
        Assert.Equal("3 empty headers hidden", TrayText.EmptyHeadersLine(3, false));
        Assert.Equal("Showing empty headers", TrayText.EmptyHeadersLine(0, true));
    }

    private static State Cased(params (string Key, string Slot)[] placed)
    {
        var s = TestStates.Wire(TestStates.WithGroup(TestStates.Basic(), "case", g => g with { FanKeys = ["tt|quad-1|1", "tt|quad-1|2", "tt|quad-1|3"] }));
        var slots = placed.ToDictionary(p => p.Key, p => p.Slot, StringComparer.Ordinal);
        return s with { Case = new CaseSetup("lian-li-o11-vision", "dual", "", slots) };
    }

    [Fact]
    public void PlaceAll_FillsEmptySlotsInOrder_SkipsPlacedFansAndTakenSlots()
    {
        var s = Cased(("tt|quad-1|2", "side-1"));
        var order = CaseSetupRules.SlotsOf(s.Case!).Select(x => x.Id).Where(id => id != "side-1").ToList();
        var cmds = TrayCommands.PlaceAll(s);
        Assert.Equal(
            [new SetFanSlot(MessageCodec.ProtocolVersion, "tt|quad-1|1", order[0]), new SetFanSlot(MessageCodec.ProtocolVersion, "tt|quad-1|3", order[1])],
            cmds);
    }

    [Fact]
    public void PlaceAll_LeavesCardCpuAndPumpFansOut_NeedsACase()
    {
        var s = Cased();
        var board = WithBoard().Controllers[0];
        var gpu = board with { Key = "/gpu-nvidia/0", Family = ControllerFamily.GraphicsCard, Source = FanSourceIds.GraphicsCard };
        s = s with { Controllers = [.. s.Controllers, board, gpu] };
        var placed = TrayCommands.PlaceAll(s).OfType<SetFanSlot>().Select(c => c.FanKey).ToList();
        Assert.Equal(["tt|quad-1|1", "tt|quad-1|2", "tt|quad-1|3"], placed); // the board's spinning fans are CPU and pump; the rest are empty
        Assert.Empty(TrayCommands.PlaceAll(s with { Case = null }));
    }

    [Fact]
    public void PlaceAll_StopsWhenSlotsRunOut()
    {
        var s = Cased();
        var many = TestStates.Controller("quad-2", [.. Enumerable.Range(1, 5).Select(i => TestStates.Port(i, 1500))]);
        var more = TestStates.Controller("quad-3", [.. Enumerable.Range(1, 5).Select(i => TestStates.Port(i, 1500))]);
        s = s with { Controllers = [.. s.Controllers, many, more] };
        Assert.Equal(CaseSetupRules.SlotsOf(s.Case!).Count, TrayCommands.PlaceAll(s).Count);
    }
}
