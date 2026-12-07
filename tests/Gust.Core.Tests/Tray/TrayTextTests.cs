using Gust.Core.Control;
using Gust.Core.Fans;
using Gust.Core.Safety;
using Gust.Core.Tests.Fakes;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Tray;

public class TrayTextTests
{
    [Fact]
    public void Tooltip_ShowsCpuGpuAndMode()
    {
        var s = TestStates.WithMode(TestStates.Basic() with { CpuC = 54.4, GpuC = 46.6 }, FanMode.Auto);
        Assert.Equal("CPU 54°C · GPU 47°C · Auto", TrayText.Tooltip(s, watchdogActive: false));
        Assert.Equal("CPU 54°C · GPU 47°C · Manual", TrayText.Tooltip(TestStates.WithMode(s, FanMode.Manual), false));
        Assert.Equal("CPU 54°C · GPU 47°C · Max now", TrayText.Tooltip(s with { MaxNow = true }, false));
        // Groups that disagree: the case group Auto, a custom group with fans Manual.
        var mixed = TestStates.AddGroup(s, TestStates.Group("ctrl-1", "Controller 1", GroupKind.Custom, FanMode.Manual, 50, "tt|quad-2|1"));
        Assert.Equal("CPU 54°C · GPU 47°C · Mixed", TrayText.Tooltip(mixed, false));
    }

    [Fact]
    public void Tooltip_MissingTemperatures_NoService_Watchdog()
    {
        var s = TestStates.WithMode(TestStates.Basic() with { CpuC = null, GpuC = double.NaN }, FanMode.Auto);
        Assert.Equal("CPU -- · GPU -- · Auto", TrayText.Tooltip(s, false));
        Assert.Equal("CPU -- · GPU -- · Auto · fans 100%", TrayText.Tooltip(s, watchdogActive: true));
        Assert.Equal("Gust · no service", TrayText.Tooltip(null, false));
        Assert.Equal("Gust · no service · fans 100%", TrayText.Tooltip(null, true));
    }

    [Fact]
    public void Tooltip_NeverOver63Characters()
    {
        var s = TestStates.Basic() with { CpuC = 1e300, GpuC = -1e300, MaxNow = true };
        var text = TrayText.Tooltip(s, watchdogActive: true);
        Assert.True(text.Length <= TrayText.MaxTooltipLength, $"{text.Length} characters: {text}");
        Assert.Equal(63, TrayText.MaxTooltipLength);
        Assert.StartsWith("CPU ", text);
    }

    [Fact]
    public void NewAlarms_OnlyTheOnesNotShownBefore()
    {
        Assert.Equal(["b", "c"], TrayText.NewAlarms(["a"], ["a", "b", "c"]));
        Assert.Empty(TrayText.NewAlarms(["a", "b"], ["b"]));
        Assert.Equal(["a"], TrayText.NewAlarms([], ["a", "a"]));

        // A line whose countdown ticks is the same alarm, not a new one each second.
        Assert.Empty(TrayText.NewAlarms(["CPU temperature not read for 12 s"], ["CPU temperature not read for 13 s"]));
        Assert.Empty(TrayText.NewAlarms(["Temperatures back; resuming in 30 s"], ["Temperatures back; resuming in 29 s"]));
        Assert.Equal(["Fan stalled: k port 2"], TrayText.NewAlarms(["Fan stalled: k port 1"], ["Fan stalled: k port 1", "Fan stalled: k port 2"]));
    }

    [Fact]
    public void WaitingLine_IsTheServiceStartUpText_AndNotAnAlarm()
    {
        Assert.Contains(TrayText.WaitingLine, new SafetyMonitor(new FakeClock()).AlarmTexts);
        Assert.False(TrayText.IsAlarm(TrayText.WaitingLine));
        Assert.True(TrayText.IsAlarm("Fan stalled: k port 1"));
    }
    [Fact]
    public void HandBackWarning_PumpText_Exact()
    {
        Assert.Equal("Give the pump back to the motherboard? On this board that sets it to 40%. If it doesn't go back to its usual speed, restart the PC.",
            TrayText.HandBackWarning(pump: true));
        Assert.Equal("Give this fan back to the motherboard? It should go back to the board's own speed. If it doesn't, restart the PC.", TrayText.HandBackWarning(pump: false));
    }

    [Fact]
    public void FanAppBanner_Exact()
    {
        Assert.Equal("MSI Afterburner is running. It may also drive these fans, and two apps writing the same fan will fight.",
            TrayText.FanAppBanner("MSI Afterburner"));
    }

    [Fact]
    public void BoardNote_LookingFirst15s_ThenNotAvailable_PawnIoFirst()
    {
        var none = TestStates.Basic();
        Assert.Equal("Looking for motherboard fans…", TrayText.BoardNote(none, TimeSpan.Zero));
        Assert.Equal("Looking for motherboard fans…", TrayText.BoardNote(none, TimeSpan.FromSeconds(14.9)));
        Assert.Equal("Motherboard fans: not available on this board", TrayText.BoardNote(none, TimeSpan.FromSeconds(15)));

        var noDriver = none with { PawnIoMissing = true };
        Assert.Equal(TrayText.BoardNeedsDriver, TrayText.BoardNote(noDriver, TimeSpan.Zero));
        Assert.Equal(TrayText.BoardNeedsDriver, TrayText.BoardNote(noDriver, TimeSpan.FromMinutes(5)));

        var board = TrayCommandsBoardTests.Board();
        Assert.Null(TrayText.BoardNote(board, TimeSpan.Zero));                     // rows show instead
        var gone = board with { Controllers = [board.Controllers[0], board.Controllers[1] with { Gone = true }] };
        Assert.Null(TrayText.BoardNote(gone, TimeSpan.FromMinutes(5)));             // its rows show "not found"
    }

    [Fact]
    public void GpuNote_LookingFirst15s_ThenNoneFound_NullWithCard()
    {
        var none = TestStates.Basic();
        Assert.Equal("Looking for graphics card fans…", TrayText.GpuNote(none, TimeSpan.FromSeconds(14.9)));
        Assert.Equal("Graphics card fans: none found that Gust can read", TrayText.GpuNote(none, TimeSpan.FromSeconds(15)));
        var board = TrayCommandsBoardTests.Board();
        Assert.Equal(TrayText.NoGpu, TrayText.GpuNote(board, TimeSpan.FromMinutes(1)));    // a board is not a card
        var card = board with { Controllers = [.. board.Controllers, board.Controllers[1] with { Key = "/gpu-nvidia/0", Source = "gpu" }] };
        Assert.Null(TrayText.GpuNote(card, TimeSpan.Zero));
    }

    [Fact]
    public void CardWording_ReleasingAndHandBack()
    {
        Assert.Equal("Giving back to the card…", TrayText.Releasing("gpu|/gpu-nvidia/0|1"));
        Assert.Equal("Giving back to the board…", TrayText.Releasing("mb|/lpc/nct6687d/0|1"));
        Assert.Equal("Give this fan back to the graphics card? It should go back to the card's own speed. If it doesn't, restart the PC.",
            TrayText.CardHandBackWarning);
    }
}
