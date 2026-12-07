using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Lighting;
using Gust.Core.Tests.Fakes;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Tray;

public class TrayCommandsTests
{
    private const int V = MessageCodec.ProtocolVersion;

    [Fact]
    public void Speed_InAuto_SwitchesToManualFirst()
    {
        var auto = TestStates.WithMode(TestStates.Basic(), FanMode.Auto);
        Assert.Equal([new SetMode(V, FanMode.Manual), new SetAllManual(V, 40)], TrayCommands.AllManual(auto, 40));

        // In Auto the same speed as the stored one still switches to Manual, so the press is never a no-op.
        Assert.Equal([new SetMode(V, FanMode.Manual), new SetAllManual(V, 70)], TrayCommands.AllManual(auto, 70));

        // One non-pump group with controlled fans in Auto is enough.
        var oneAuto = TestStates.AddGroup(TestStates.Basic(), TestStates.Group("ctrl-1", "Controller 1", GroupKind.Custom, FanMode.Auto, 70, "tt|quad-2|1"));
        Assert.Equal([new SetMode(V, FanMode.Manual), new SetAllManual(V, 70)], TrayCommands.AllManual(oneAuto, 70));
    }

    [Fact]
    public void Speed_WhileMaxNow_PicksManualAgain()
    {
        var max = TestStates.Basic() with { MaxNow = true };
        Assert.Equal([new SetMode(V, FanMode.Manual), new SetAllManual(V, 40)], TrayCommands.AllManual(max, 40));
    }

    [Fact]
    public void Speed_InManual_OnlyOnChange()
    {
        var s = TestStates.Basic(); // every non-pump group Manual 70%
        Assert.Empty(TrayCommands.AllManual(s, 70));
        Assert.Equal([new SetAllManual(V, 40)], TrayCommands.AllManual(s, 40));

        // One non-pump group with controlled fans at another speed: "all 70" changes it.
        var mixed = TestStates.AddGroup(s, TestStates.Group("ctrl-1", "Controller 1", GroupKind.Custom, FanMode.Manual, 50, "tt|quad-2|1"));
        Assert.Equal([new SetAllManual(V, 70)], TrayCommands.AllManual(mixed, 70));

        // The pump keeps its own speed and is no difference.
        var pump = TestStates.WithGroup(s, "pump", g => g with { ManualSpeed = 90, Mode = FanMode.Auto });
        Assert.Empty(TrayCommands.AllManual(pump, 70));

        Assert.Throws<ArgumentOutOfRangeException>(() => TrayCommands.AllManual(s, 29));
        Assert.Throws<ArgumentOutOfRangeException>(() => TrayCommands.AllManual(s, 101));
    }

    [Fact]
    public void ModeAndMaxNow_OnlyOnChange()
    {
        var s = TestStates.Basic();
        Assert.Empty(TrayCommands.Mode(s, FanMode.Manual));
        Assert.Equal([new SetMode(V, FanMode.Auto)], TrayCommands.Mode(s, FanMode.Auto));
        // Max now lasts until a mode is picked again: picking the current mode ends it.
        Assert.Equal([new SetMode(V, FanMode.Manual)], TrayCommands.Mode(s with { MaxNow = true }, FanMode.Manual));

        Assert.Empty(TrayCommands.MaxNowSwitch(s, false));
        Assert.Equal([new MaxNow(V, true)], TrayCommands.MaxNowSwitch(s, true));
        Assert.Equal([new MaxNow(V, false)], TrayCommands.MaxNowSwitch(s with { MaxNow = true }, false));
    }

    [Fact]
    public void Lighting_OnlyOnChange_NeverInvalid()
    {
        var s = TestStates.Basic();
        Assert.Empty(TrayCommands.Lighting(s, LightingSettings.Default));
        var blue = LightingSettings.Default with { Effect = Effect.Solid, Color = new Rgb(0, 0, 255) };
        Assert.Equal([new SetLighting(V, blue)], TrayCommands.Lighting(s, blue));
        Assert.Throws<ArgumentException>(() => TrayCommands.Lighting(s, blue with { Speed = 5 }));
    }
}
