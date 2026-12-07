using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Tests.Fakes;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Tray;

public class TrayCommandsBoardTests
{
    private const int V = MessageCodec.ProtocolVersion;
    private const string Chip = "/lpc/nct6687d/0";

    /// <summary>A board chip with CPU Fan (left alone), Pump Fan (handed over, in the pump group) and System Fan #1 (no speed control).</summary>
    internal static State Board()
    {
        var s = TestStates.Basic();
        var board = new ControllerState(Chip, 0, ControllerFamily.Motherboard, Tested: true, Gone: false, Stuck: false,
        [
            TestStates.Port(0, 0) with { Controlled = false, Name = "CPU Fan" },
            TestStates.Port(1, 1800) with { Name = "Pump Fan" },
            TestStates.Port(2, 0) with { Controlled = false, CanControl = false, Name = "System Fan #1" },
        ], FanSourceIds.Motherboard);
        return TestStates.WithGroup(
            TestStates.WithGroup(s with { Controllers = [TestStates.Controller("quad-1", TestStates.Port(1, 1500)), board] },
                "case", g => g with { FanKeys = ["tt|quad-1|1", $"mb|{Chip}|0", $"mb|{Chip}|2"] }),
            "pump", g => g with { FanKeys = [$"mb|{Chip}|1"] });
    }

    [Fact]
    public void HandOver_UsbKey_Throws()
    {
        var s = Board();
        Assert.Throws<ArgumentException>(() => TrayCommands.HandOver(s, "tt|quad-1|1", false));
        Assert.Throws<ArgumentException>(() => TrayCommands.HandOver(s, "tt|quad-1|1", true));
    }

    [Fact]
    public void HandOver_NoControlOrUnknownFan_Throws()
    {
        var s = Board();
        Assert.Throws<ArgumentException>(() => TrayCommands.HandOver(s, $"mb|{Chip}|2", true)); // CanControl false
        Assert.Throws<ArgumentException>(() => TrayCommands.HandOver(s, $"mb|{Chip}|9", true)); // no such header
        Assert.Throws<ArgumentException>(() => TrayCommands.HandOver(s, "not a key", true));
    }

    [Fact]
    public void HandOver_AlreadyOn_Empty()
    {
        var s = Board();
        Assert.Empty(TrayCommands.HandOver(s, $"mb|{Chip}|1", true));
        Assert.Empty(TrayCommands.HandOver(s, $"mb|{Chip}|0", false));
        Assert.Equal([new SetHandedOver(V, $"mb|{Chip}|0", true)], TrayCommands.HandOver(s, $"mb|{Chip}|0", true));
    }

    [Fact]
    public void HandOver_Off_SendsOff()
    {
        Assert.Equal([new SetHandedOver(V, $"mb|{Chip}|1", false)], TrayCommands.HandOver(Board(), $"mb|{Chip}|1", false));
    }

    [Fact]
    public void MoveFan_UnknownGroup_Throws()
    {
        var s = Board();
        Assert.Throws<ArgumentException>(() => TrayCommands.MoveFan(s, $"mb|{Chip}|1", "nope"));
        Assert.Throws<ArgumentException>(() => TrayCommands.MoveFan(s, "bad", "case"));
    }

    [Fact]
    public void MoveFan_Same_Empty()
    {
        var s = Board();
        Assert.Empty(TrayCommands.MoveFan(s, $"mb|{Chip}|1", "pump"));
        Assert.Equal([new SetFanGroup(V, $"mb|{Chip}|1", "case")], TrayCommands.MoveFan(s, $"mb|{Chip}|1", "case"));
    }

    [Fact]
    public void CloseFanApp_SendsClose_EmptyIdThrows()
    {
        Assert.Equal([new CloseFanApp(V, "afterburner")], TrayCommands.CloseFanApp("afterburner"));
        Assert.Throws<ArgumentException>(() => TrayCommands.CloseFanApp(""));
    }

    [Fact]
    public void FanAppAutoClose_OnlyOnChange_UnknownThrows()
    {
        var s = TestStates.Basic() with { FanApps = [new FanAppState("afterburner", "MSI Afterburner", true, false)] };
        Assert.Empty(TrayCommands.FanAppAutoClose(s, "afterburner", false));
        Assert.Equal([new SetFanAppAutoClose(V, "afterburner", true)], TrayCommands.FanAppAutoClose(s, "afterburner", true));
        Assert.Throws<ArgumentException>(() => TrayCommands.FanAppAutoClose(s, "nope", true));
    }

    /// <summary>The board with Pump Fan being given back (still controlled, releasing).</summary>
    private static State Releasing()
    {
        var s = Board();
        var chip = s.Controllers[1];
        return s with { Controllers = [s.Controllers[0], chip with { Ports = [.. chip.Ports.Select(p => p.Port == 1 ? p with { Releasing = true } : p)] }] };
    }

    [Fact]
    public void HandOver_Releasing_OnCancels_OffSendsNothing()
    {
        var s = Releasing();
        Assert.Equal([new SetHandedOver(V, $"mb|{Chip}|1", true)], TrayCommands.HandOver(s, $"mb|{Chip}|1", true));
        Assert.Empty(TrayCommands.HandOver(s, $"mb|{Chip}|1", false)); // already being given back
    }

    [Fact]
    public void BoardFans_Releasing_Flagged()
    {
        var rows = StateView.BoardFans(Releasing());
        Assert.Equal([false, true, false], rows.Select(r => r.Releasing));
    }
}
