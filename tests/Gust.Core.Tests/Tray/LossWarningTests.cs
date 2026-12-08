using Gust.Core.Cases;
using Gust.Core.Devices;
using Gust.Core.Ipc;
using Gust.Core.Lighting;
using Gust.Core.Settings;
using Gust.Core.Tests.Fakes;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Tray;

/// <summary>What the window asks about before it sends: anything that would undo a fan layout, an AI case model or own colours.</summary>
public class LossWarningTests
{
    private const string A = "tt|quad-1|1", B = "tt|quad-1|2";

    private static CaseDesign O11()
    {
        var d = CaseDesignRules.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "o11-vision-360.json")), out _, out var error);
        Assert.Null(error);
        return d!;
    }

    private static State With(CaseSetup? setup) => TestStates.Basic() with
    {
        Controllers = [TestStates.Controller("quad-1", [.. Enumerable.Range(1, 5).Select(i => TestStates.Port(i, 1500))])],
        Case = setup,
    };

    private static CaseSetup Preset(params (string Fan, string Slot)[] placed) =>
        new("lian-li-o11-vision", "dual", "side", placed.ToDictionary(p => p.Fan, p => p.Slot));

    private static CaseSetup Ai(params (string Fan, string Slot)[] placed)
    {
        var setup = CaseSetupRules.WithDesign(null, O11(), out _)!;
        foreach (var (fan, slot) in placed) setup = CaseSetupRules.WithSlot(setup, fan, slot, out _)!;
        return setup;
    }

    private static string Name(State s, string key) => CaseFans.List(s).Single(f => f.Key == key).Name;

    [Fact]
    public void MovingAFanToAnEmptySpot_AsksNothing()
    {
        var s = With(Preset((A, "side-1")));
        Assert.Null(LossWarning.For(s, TrayCommands.PlaceFan(s, A, "side-2")));
        Assert.Null(LossWarning.For(s, TrayCommands.PlaceFan(s, B, "side-3")));
        Assert.Null(LossWarning.For(s, TrayCommands.PlaceAll(s)));
    }

    [Fact]
    public void TakingAFanOut_AsksAndNamesIt()
    {
        var s = With(Preset((A, "side-1")));
        var warning = LossWarning.For(s, TrayCommands.PlaceFan(s, A, ""));
        Assert.Contains($"takes {Name(s, A)} out of its spot", warning);
        Assert.EndsWith("Go ahead?", warning);
    }

    [Fact]
    public void PuttingAFanOnAnother_AsksAboutTheOneThatLeaves()
    {
        var s = With(Preset((A, "side-1"), (B, "side-2")));
        var warning = LossWarning.For(s, TrayCommands.PlaceFan(s, B, "side-1"));
        Assert.Contains($"takes {Name(s, A)} out of its spot", warning);
        Assert.DoesNotContain(Name(s, B), warning);
    }

    [Fact]
    public void TakingManyOut_SaysHowMany()
    {
        var s = With(Preset((A, "side-1"), (B, "side-2"), ("tt|quad-1|3", "side-3"), ("tt|quad-1|4", "bottom-1")));
        var commands = s.Case!.Slots.Keys.SelectMany(k => TrayCommands.PlaceFan(s, k, "")).ToList();
        Assert.Contains("takes 4 fans out of their spots", LossWarning.For(s, commands));
    }

    [Fact]
    public void APresetOverAnAiModel_AsksEvenWithNoFanPlaced()
    {
        var s = With(Ai());
        Assert.Contains("throws away your AI model", LossWarning.For(s, TrayCommands.Case(s, "lian-li-o11-vision", "dual")));
    }

    [Fact]
    public void AnotherAiModel_Asks_ButTheFirstOneDoesNot()
    {
        var s = With(Ai());
        var other = TrayCommands.UseDesign(s, O11() with { CaseName = "Another case" });
        Assert.Contains("replaces your AI model", LossWarning.For(s, other));

        var none = With(null);
        Assert.Null(LossWarning.For(none, TrayCommands.UseDesign(none, O11())));
        Assert.Null(LossWarning.For(none, TrayCommands.Case(none, "lian-li-o11-vision", "dual", "side")));
    }

    [Fact]
    public void ACaseChangeThatKeepsEveryFan_AsksNothing()
    {
        var s = With(Preset((A, "side-1")));
        Assert.Null(LossWarning.For(s, TrayCommands.Case(s, "lian-li-o11-vision", "dual", "")));
    }

    [Fact]
    public void BothSidesOff_AsksOnlyWithAFanBehind()
    {
        var behind = With(Preset((A, "side-b1")) with { BothSides = true });
        Assert.Contains($"takes {Name(behind, A)} out of its spot", LossWarning.For(behind, TrayCommands.RadiatorSides(behind, false)));
        var front = With(Preset((A, "side-1")) with { BothSides = true });
        Assert.Null(LossWarning.For(front, TrayCommands.RadiatorSides(front, false)));
    }

    [Fact]
    public void MovingTheRadiator_AsksOnlyAboutTheFansThatMove_NeverAboutTheAiModel()
    {
        var front = With(Ai((A, "side-1"), (B, "side-2")));
        var face = CaseDesignRules.RadiatorFaces(front.Case!.Design!).First(f => f != "side");
        Assert.Null(LossWarning.For(front, TrayCommands.RadiatorFace(front, face))); // every fan keeps its spot

        var both = CaseSetupRules.WithSlot(CaseSetupRules.WithBothSides(front.Case, true, out _), A, "side-b1", out _)!;
        var warning = LossWarning.For(With(both), TrayCommands.RadiatorFace(With(both), face));
        Assert.Contains($"moves {Name(With(both), A)} to another spot", warning);
        Assert.DoesNotContain("AI model", warning);
    }

    [Fact]
    public void ALookForAllFans_AsksOnlyWhenItWouldClearOwnLooks()
    {
        var red = LightingSettings.Default with { Color = new Rgb(255, 0, 0) };
        var plain = With(null);
        Assert.Null(LossWarning.For(plain, TrayCommands.LightingFor(plain, LightTarget.All, red)));

        var own = plain with { FanLighting = [new KeyedLighting(A, red)], GroupLighting = [new KeyedLighting("pump", red)] };
        Assert.Contains("clears the own colours of 2 groups or fans", LossWarning.For(own, TrayCommands.LightingFor(own, LightTarget.All, red)));
        Assert.Null(LossWarning.For(own, TrayCommands.LightingFor(own, LightTarget.Fan(B), red)));
    }
}
