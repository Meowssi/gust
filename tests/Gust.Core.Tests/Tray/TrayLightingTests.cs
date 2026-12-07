using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Lighting;
using Gust.Core.Tests.Fakes;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Tray;

public class TrayLightingTests
{
    private const int V = MessageCodec.ProtocolVersion;
    private static readonly LightingSettings Red = LightingSettings.Default with { Effect = Effect.Solid, Color = new Rgb(255, 0, 0) };
    private static readonly LightingSettings Blue = LightingSettings.Default with { Effect = Effect.Solid, Color = new Rgb(0, 0, 255) };

    // Case fans: quad-1 ports 1-2. Controller 1: quad-2 port 1. Pump: a board fan (never lit).
    private static State Sample()
    {
        var s = TestStates.Basic();
        s = TestStates.WithGroup(s, "case", g => g with { FanKeys = ["tt|quad-1|1", "tt|quad-1|2"] });
        s = TestStates.AddGroup(s, TestStates.Group("ctrl-1", "Controller 1", GroupKind.Custom, FanMode.Manual, 70, "tt|quad-2|1"));
        var board = new ControllerState("/lpc/0", 0, ControllerFamily.Motherboard, true, false, false,
            [TestStates.Port(1, 1500)], FanSourceIds.Motherboard);
        s = TestStates.WithGroup(s, "pump", g => g with { FanKeys = ["mb|/lpc/0|1"] });
        return s with { Controllers = [.. s.Controllers, board] };
    }

    [Fact]
    public void LitFans_OnlyControlledUsbFansWithSomethingPluggedIn()
    {
        var s = Sample();
        Assert.Equal(["tt|quad-1|1", "tt|quad-1|2", "tt|quad-2|1"], TrayLighting.LitFans(s));
        Assert.Equal(["case", "ctrl-1"], TrayLighting.LitGroups(s).Select(g => g.Id));

        var empty = s with { Controllers = [.. s.Controllers.Select(c => c.Key == "quad-2" ? c with { Ports = [.. c.Ports.Select(p => p with { NoFan = true })] } : c)] };
        Assert.Equal(["case"], TrayLighting.LitGroups(empty).Select(g => g.Id));
    }

    [Fact]
    public void LookOf_OwnThenGroupThenAllFans()
    {
        var s = Sample() with { GroupLighting = [new KeyedLighting("case", Red)], FanLighting = [new KeyedLighting("tt|quad-1|2", Blue)] };
        Assert.Equal(Red, TrayLighting.LookOf(s, "tt|quad-1|1"));
        Assert.Equal(Blue, TrayLighting.LookOf(s, "tt|quad-1|2"));
        Assert.Equal(LightingSettings.Default, TrayLighting.LookOf(s, "tt|quad-2|1"));
    }

    [Fact]
    public void View_SaysWhatAnInheritedLookFollows()
    {
        var s = Sample() with { GroupLighting = [new KeyedLighting("case", Red)] };
        Assert.Equal(new LookView(Red, false, "Case fans"), TrayLighting.View(s, LightTarget.Fan("tt|quad-1|1")));
        Assert.Equal(new LookView(LightingSettings.Default, false, "All fans"), TrayLighting.View(s, LightTarget.Fan("tt|quad-2|1")));
        Assert.Equal(new LookView(Red, true, null), TrayLighting.View(s, LightTarget.Group("case")));
        Assert.Equal(new LookView(LightingSettings.Default, false, "All fans"), TrayLighting.View(s, LightTarget.Group("ctrl-1")));
        Assert.Equal(new LookView(LightingSettings.Default, false, null), TrayLighting.View(s, LightTarget.All));

        var own = s with { FanLighting = [new KeyedLighting("tt|quad-1|1", Blue)] };
        Assert.Equal(new LookView(Blue, true, null), TrayLighting.View(own, LightTarget.Fan("tt|quad-1|1")));
    }

    [Fact]
    public void LightingFor_SendsTheTargetsCommand_OnlyOnChange()
    {
        var s = Sample() with { GroupLighting = [new KeyedLighting("case", Red)] };
        Assert.Equal([new SetGroupLighting(V, "ctrl-1", Blue)], TrayCommands.LightingFor(s, LightTarget.Group("ctrl-1"), Blue));
        Assert.Empty(TrayCommands.LightingFor(s, LightTarget.Group("case"), Red));
        // A fan that only inherits Red still gets Red as its own look when asked: it then stops following the group.
        Assert.Equal([new SetFanLighting(V, "tt|quad-1|1", Red)], TrayCommands.LightingFor(s, LightTarget.Fan("tt|quad-1|1"), Red));
        // "All fans" with the same look still resets the group look, so every fan really shows it.
        Assert.Equal([new SetLighting(V, LightingSettings.Default)], TrayCommands.LightingFor(s, LightTarget.All, LightingSettings.Default));
        Assert.Empty(TrayCommands.LightingFor(Sample(), LightTarget.All, LightingSettings.Default));
        Assert.Throws<ArgumentException>(() => TrayCommands.LightingFor(s, LightTarget.All, Red with { BrightnessPercent = 101 }));
    }

    [Fact]
    public void FollowLook_DropsOnlyAnOwnLook()
    {
        var s = Sample() with { GroupLighting = [new KeyedLighting("case", Red)], FanLighting = [new KeyedLighting("tt|quad-2|1", Blue)] };
        Assert.Equal([new SetGroupLighting(V, "case", null)], TrayCommands.FollowLook(s, LightTarget.Group("case")));
        Assert.Equal([new SetFanLighting(V, "tt|quad-2|1", null)], TrayCommands.FollowLook(s, LightTarget.Fan("tt|quad-2|1")));
        Assert.Empty(TrayCommands.FollowLook(s, LightTarget.Fan("tt|quad-1|1")));
        Assert.Empty(TrayCommands.FollowLook(s, LightTarget.All));
    }

    [Fact]
    public void IsAvailable_KeepsAChosenTargetWhileItsControllerIsGone()
    {
        var s = Sample();
        Assert.True(TrayLighting.IsAvailable(s, LightTarget.All));
        Assert.True(TrayLighting.IsAvailable(s, LightTarget.Fan("tt|quad-9|1"))); // unplugged: its look is kept, so it can be set
        Assert.False(TrayLighting.IsAvailable(s, LightTarget.Fan("not a key")));
        Assert.False(TrayLighting.IsAvailable(s, LightTarget.Group("nope")));
        var gone = s with { Controllers = [.. s.Controllers.Select(c => c.Key == "quad-2" ? c with { Gone = true } : c)] };
        Assert.DoesNotContain(TrayLighting.LitGroups(gone), g => g.Id == "ctrl-1");
        Assert.True(TrayLighting.IsAvailable(gone, LightTarget.Group("ctrl-1")));
        Assert.True(TrayLighting.IsAvailable(gone, LightTarget.Fan("tt|quad-2|1")));
    }

    [Fact]
    public void FollowName_SaysWhatTheResetBringsBack()
    {
        var s = Sample() with { FanLighting = [new KeyedLighting("tt|quad-1|1", Blue)] };
        Assert.Equal("All fans", TrayLighting.FollowName(s, LightTarget.Fan("tt|quad-1|1")));
        var withGroup = s with { GroupLighting = [new KeyedLighting("case", Red)] };
        Assert.Equal("Case fans", TrayLighting.FollowName(withGroup, LightTarget.Fan("tt|quad-1|1")));
        Assert.Equal("All fans", TrayLighting.FollowName(withGroup, LightTarget.Group("case")));
    }

    [Fact]
    public void FanName_UsesTheListsControllerName()
    {
        var s = Sample();
        Assert.Equal("Riing Quad 2, port 1", TrayLighting.FanName(s, ["Riing Quad 1", "Riing Quad 2", "Motherboard"], "tt|quad-2|1"));
        Assert.Equal("Port 4", TrayLighting.FanName(s, [], "tt|quad-9|4"));
    }
}
