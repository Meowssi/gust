using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Lighting;
using Gust.Core.Tests.Fakes;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Tray;

public class CaseColoursTests
{
    private static readonly Rgb RedRgb = new(255, 0, 0), BlueRgb = new(0, 0, 255), GreenRgb = new(0, 255, 0);
    private static readonly LightingSettings Red = new(Effect.Solid, RedRgb, 100, 2);
    private static readonly LightingSettings Blue = new(Effect.Solid, BlueRgb, 100, 2);
    private static readonly LightingSettings Green = new(Effect.Solid, GreenRgb, 100, 2);

    // Case fans group holds quad-1 ports 1 and 2; quad-2 port 1 sits in "Controller 1", a group with no look. All three are lit.
    private static State Sample()
    {
        var s = TestStates.Wire(TestStates.WithGroup(TestStates.Basic(), "case", g => g with { FanKeys = ["tt|quad-1|1", "tt|quad-1|2"] }));
        s = TestStates.AddGroup(s, TestStates.Group("ctrl-1", "Controller 1", GroupKind.Custom, FanMode.Manual, 70, "tt|quad-2|1"));
        return s with { Lighting = Green };
    }

    [Fact]
    public void OfFan_ShowsOwnLookThenGroupLookThenAllFans()
    {
        var s = Sample() with { GroupLighting = [new KeyedLighting("case", Red)], FanLighting = [new KeyedLighting("tt|quad-1|2", Blue)] };
        Assert.Equal(RedRgb, CaseColours.OfFan(s, "tt|quad-1|1", TimeSpan.Zero));
        Assert.Equal(BlueRgb, CaseColours.OfFan(s, "tt|quad-1|2", TimeSpan.Zero));
        Assert.Equal(GreenRgb, CaseColours.OfFan(s, "tt|quad-2|1", TimeSpan.Zero));
    }

    [Fact]
    public void OfFan_OwnLookOff_IsBlackWhileOthersGlow()
    {
        var s = Sample() with { FanLighting = [new KeyedLighting("tt|quad-1|1", Red with { Effect = Effect.Off })] };
        Assert.Equal(new Rgb(0, 0, 0), CaseColours.OfFan(s, "tt|quad-1|1", TimeSpan.Zero));
        Assert.Equal(GreenRgb, CaseColours.OfFan(s, "tt|quad-1|2", TimeSpan.Zero));
    }

    [Fact]
    public void LightingLine_SaysWhereTheLookComesFrom()
    {
        var s = Sample() with { GroupLighting = [new KeyedLighting("case", Red)], FanLighting = [new KeyedLighting("tt|quad-1|2", Blue with { Effect = Effect.Breathing })] };
        Assert.Equal("Lighting: its own look (Breathing)", CaseColours.LightingLine(s, "tt|quad-1|2"));
        Assert.Equal("Lighting: follows Case fans (Solid)", CaseColours.LightingLine(s, "tt|quad-1|1"));
        Assert.Equal("Lighting: follows All fans (Solid)", CaseColours.LightingLine(s, "tt|quad-2|1"));
    }

    [Fact]
    public void AnyAnimated_TrueWhenOneLitFansLookMoves()
    {
        var s = Sample();
        Assert.False(CaseColours.AnyAnimated(s));
        Assert.True(CaseColours.AnyAnimated(s with { FanLighting = [new KeyedLighting("tt|quad-2|1", Blue with { Effect = Effect.Rainbow })] }));
        Assert.True(CaseColours.AnyAnimated(s with { GroupLighting = [new KeyedLighting("case", Red with { Effect = Effect.Wave })] }));
    }

    [Fact]
    public void AnyAnimated_IgnoresALookNoLitFanShows()
    {
        // "All fans" is animated, but every lit fan has its own still look, so nothing on screen moves.
        var s = Sample() with
        {
            Lighting = Green with { Effect = Effect.Rainbow },
            FanLighting = [.. TrayLighting.LitFans(Sample()).Select(k => new KeyedLighting(k, Blue))],
        };
        Assert.False(CaseColours.AnyAnimated(s));
        // A look for a fan key that is not lit (unplugged, or a board fan) does not count either.
        Assert.False(CaseColours.AnyAnimated(Sample() with { FanLighting = [new KeyedLighting("tt|quad-9|1", Red with { Effect = Effect.Flow })] }));
    }
}
