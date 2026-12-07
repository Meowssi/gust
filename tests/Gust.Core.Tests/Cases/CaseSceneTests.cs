using Gust.Core.Cases;
using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Ipc;
using Gust.Core.Lighting;
using Gust.Core.Fans;
using Gust.Core.Settings;
using Gust.Core.Tray;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Cases;

/// <summary>What the 3D view is told to draw.</summary>
public class CaseSceneTests
{
    private static CaseDesign O11() =>
        CaseDesignRules.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "o11-vision-360.json")), out _, out _)!;

    private static CaseSetup Described(Dictionary<string, string>? placed = null) =>
        new(CaseTemplates.DesignCaseId, CaseTemplates.Dual, "side", placed ?? [], O11());

    private static CaseSetup Table(string id, string radiator = "")
    {
        var model = CaseTable.ById(id)!;
        return new CaseSetup(id, model.Template, radiator, []);
    }

    [Fact]
    public void Build_ADescribedCase_UsesItsMeasurementsPartsAndPositions()
    {
        var s = CaseScenes.Build(Described(), [], [], "#101010");
        Assert.Equal("scene", s.Type);
        Assert.Equal((305, 482, 462, 105), (s.Case.Width, s.Case.Height, s.Case.Depth, s.Case.Chamber));
        Assert.Equal(["left", "front", "top"], s.Case.Glass);
        Assert.Equal(("atx", 4, "aio"), (s.Board, s.Ram, s.Cooler));
        Assert.Equal(new SceneGpu(304, 137, 40, 3), s.Gpu);
        Assert.Equal(7, s.Slots.Count);
        Assert.All(s.Slots, x => Assert.False(x.Filled));
        var side = s.Slots.Single(x => x.Id == "side-2");
        Assert.Equal((154.0, 232.0, 392.0), (side.X, side.Y, side.Z));
        // The radiator sits behind the three side fans, towards the board's wall.
        Assert.Equal(new SceneRadiator("side", 360, 180, 232, 392), s.Radiator);
    }

    [Fact]
    public void Build_PlacedAndSelectedFansAreMarked()
    {
        var setup = Described(new() { ["tt|quad-1|1"] = "side-1", ["tt|quad-1|2"] = "rear-1" });
        var s = CaseScenes.Build(setup, ["tt|quad-1|1", "tt|quad-1|2"], ["tt|quad-1|2"], "#101010");
        Assert.Equal(["rear-1", "side-1"], s.Slots.Where(x => x.Filled).Select(x => x.Id).Order());
        Assert.Equal("rear-1", Assert.Single(s.Slots, x => x.Selected).Id);
    }

    [Fact]
    public void Build_AFanGustNoLongerDetects_IsNotDrawn()
    {
        var setup = Described(new() { ["tt|quad-1|1"] = "side-1", ["tt|quad-1|2"] = "rear-1" });
        var s = CaseScenes.Build(setup, ["tt|quad-1|1"], ["tt|quad-1|2"], "#101010");
        Assert.Equal("side-1", Assert.Single(s.Slots, x => x.Filled).Id);
        Assert.DoesNotContain(s.Slots, x => x.Selected);
    }

    [Fact]
    public void Build_EveryTableCaseAndTemplate_KeepsEveryFanInsideTheCase()
    {
        var setups = CaseTable.All.Select(c => new CaseSetup(c.Id, c.Template, "", []))
            .Concat(CaseTemplates.All.Select(t => new CaseSetup(CaseTemplates.CustomCaseId, t.Id, "", [])));
        foreach (var setup in setups)
        {
            var s = CaseScenes.Build(setup, [], [], "#000000");
            Assert.Equal(CaseSetupRules.SlotsOf(setup).Count, s.Slots.Count);
            var main = s.Case.Width - s.Case.Chamber;
            Assert.True(main >= CaseDesignRules.MinMainChamber, setup.CaseId);
            Assert.All(s.Slots, x =>
            {
                Assert.InRange(x.X, 0, main);
                Assert.InRange(x.Y, 0, s.Case.Height);
                Assert.InRange(x.Z, 0, s.Case.Depth);
            });
            Assert.Null(s.Radiator);
            Assert.Contains(s.Board, CaseDesignRules.Boards);
        }
    }

    [Theory]
    [InlineData("side", 360)]
    [InlineData("rear", 240)]
    public void Build_ATableCaseWithARadiator_DrawsOneAsLongAsItsFans(string face, int length)
    {
        var s = CaseScenes.Build(Table("lian-li-o11-vision", face), [], [], "#000000");
        Assert.NotNull(s.Radiator);
        Assert.Equal((face, length), (s.Radiator!.Face, s.Radiator.Length));
        Assert.Equal("aio", s.Cooler);
        if (face != "side") return;
        // The fans on it sit side by side, as long as the radiator, and their order is kept.
        var heights = s.Slots.Where(x => x.Face == face).OrderBy(x => x.Id).Select(x => x.Y).ToList();
        Assert.Equal([122.0, 122.0], heights.Zip(heights.Skip(1), (a, b) => Math.Round(b - a, 1)));
        Assert.Equal(heights[1], s.Radiator.Y);
    }

    [Fact]
    public void Build_NoCaseChosen_DrawsAPlainTower()
    {
        var s = CaseScenes.Build(null, [], [], "#000000");
        Assert.Equal(0, s.Case.Chamber);
        Assert.NotEmpty(s.Slots);
    }

    [Fact]
    public void Build_FansOnBothSides_AddsAPositionBehindEachRadiatorFan()
    {
        var one = CaseScenes.Build(Described(), [], [], "#000000");
        var setup = Described(new() { ["tt|quad-2|3"] = "side-b2" }) with { BothSides = true };
        var s = CaseScenes.Build(setup, ["tt|quad-2|3"], ["tt|quad-2|3"], "#000000");

        Assert.Equal(one.Slots.Count + 3, s.Slots.Count);
        var front = s.Slots.Single(x => x.Id == "side-2");
        var back = s.Slots.Single(x => x.Id == "side-b2");
        Assert.True(back.Behind && back.Filled && back.Selected);
        Assert.Equal((front.Y, front.Z), (back.Y, back.Z));
        // Front fan, radiator, back fan, each one thickness apart towards the wall; the back one stays inside the case.
        Assert.Equal(front.X + 26, s.Radiator!.X);
        Assert.Equal(front.X + 52, back.X);
        Assert.Equal(one.Slots.Single(x => x.Id == "side-2").X - 26, front.X);
        Assert.True(s.Radiator.Both);
        Assert.False(one.Radiator!.Both);
    }

    [Theory]
    [InlineData(CaseTemplates.Dual, "side")]
    [InlineData(CaseTemplates.Dual, "top")]
    [InlineData(CaseTemplates.Dual, "bottom")]
    [InlineData(CaseTemplates.Tower, "front")]
    [InlineData(CaseTemplates.Tower, "rear")]
    [InlineData(CaseTemplates.SmallForm, "side")]
    public void Build_ATemplateCaseWithFansOnBothSides_KeepsTheStackInsideTheCase(string template, string face)
    {
        var setup = new CaseSetup(CaseTemplates.CustomCaseId, template, face, [], BothSides: true);
        var s = CaseScenes.Build(setup, [], [], "#000000");
        var behind = s.Slots.Where(x => x.Behind).ToList();
        Assert.Equal(s.Slots.Count(x => !x.Behind && x.Face == face), behind.Count);
        Assert.NotEmpty(behind);
        Assert.All(s.Slots, x =>
        {
            Assert.InRange(x.X, 0, s.Case.Width);
            Assert.InRange(x.Y, 0, s.Case.Height);
            Assert.InRange(x.Z, 0, s.Case.Depth);
        });
    }

    [Fact]
    public void GraphicsCardFans_SpinTheCardAndSelectIt()
    {
        var card = TestStates.Controller("/gpu-nvidia/0", TestStates.Port(1, 1200), TestStates.Port(2, 1300))
            with { Family = ControllerFamily.GraphicsCard, Source = FanSourceIds.GraphicsCard };
        var basic = TestStates.Basic();
        var state = basic with { Controllers = [.. basic.Controllers, card], Case = Described() };
        var keys = CaseFans.List(state).Select(f => f.Key).Where(CaseFans.OnCard).ToList();
        Assert.NotEmpty(keys);
        Assert.True(CaseScenes.Build(state.Case, keys, keys, "#000000").CardSelected);
        Assert.False(CaseScenes.Build(state.Case, keys, [], "#000000").CardSelected);
        Assert.Equal([1200, 1300], CaseScenes.Fans(state, TimeSpan.Zero, moving: true).Card);
        Assert.All(CaseScenes.Fans(state, TimeSpan.Zero, moving: false).Card, rpm => Assert.Equal(0, rpm));
    }

    [Fact]
    public void Fans_ColoursAndSpeedsOnlyThePlacedOnes()
    {
        var state = TestStates.Wire(TestStates.WithGroup(TestStates.Basic(), "case", g => g with { FanKeys = ["tt|quad-1|1"] })) with
        {
            Lighting = new LightingSettings(Effect.Solid, new Rgb(255, 0, 0), 100, 2),
            Case = Described(new() { ["tt|quad-1|1"] = "side-1", ["tt|nowhere|9"] = "rear-1" }),
        };
        var f = CaseScenes.Fans(state, TimeSpan.Zero, moving: true);
        Assert.Equal("fans", f.Type);
        var fan = Assert.Single(f.Fans); // the one Gust does not detect is left out
        Assert.Equal(("side-1", "#ff0000", 1500), (fan.Slot, fan.Color, fan.Rpm));
        Assert.Equal("#ff0000", f.Accent);
        Assert.All(CaseScenes.Fans(state, TimeSpan.Zero, moving: false).Fans, x => Assert.Equal(0, x.Rpm));
    }
}
