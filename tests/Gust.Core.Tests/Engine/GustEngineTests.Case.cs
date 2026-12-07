using Gust.Core.Ipc;
using Gust.Core.Settings;

namespace Gust.Core.Tests.Engine;

public sealed partial class GustEngineTests
{
    [Fact]
    public async Task Case_ChosenAndFanPlaced_SavedAndInState()
    {
        var e = await Started(Manual(40));
        Assert.Null(e.BuildState().Case);

        e.Apply(new SetCase(Pv, "lian-li-o11-vision", "dual", "side"));
        e.Apply(new SetFanSlot(Pv, "tt|quad-1|1", "side-2"));

        var saved = _store.Load().Case!;
        Assert.Equal("lian-li-o11-vision", saved.CaseId);
        Assert.Equal("side-2", saved.Slots["tt|quad-1|1"]);
        Assert.Equal("side", e.BuildState().Case!.Radiator);
        Assert.Equal(1, LogCount("INFO Case set to Lian Li O11 Vision (dual)"));
    }

    [Fact]
    public async Task Case_BadCommands_IgnoredAndLogged_NothingSaved()
    {
        var e = await Started(Manual(40));
        e.Apply(new SetFanSlot(Pv, "tt|quad-1|1", "side-1")); // no case yet
        Assert.Equal(1, LogCount("ERROR Ignored setFanSlot: choose a case first"));
        e.Apply(new SetCase(Pv, "lian-li-o11-vision", "tower", ""));
        e.Apply(new SetCase(Pv, "nope", "tower", ""));
        e.Apply(new SetCase(Pv, "custom", "tower", "side"));
        Assert.Null(_store.Load().Case);

        e.Apply(new SetCase(Pv, "lian-li-o11-vision", "dual", ""));
        e.Apply(new SetFanSlot(Pv, "tt|quad-1|1", "top-1")); // the O11 Vision has no top fans
        e.Apply(new SetFanSlot(Pv, "not a key", "side-1"));
        Assert.Empty(_store.Load().Case!.Slots);
    }

    [Fact]
    public async Task Case_ChangingTheCase_KeepsPlacementsThatStillFit()
    {
        var e = await Started(Manual(40));
        e.Apply(new SetCase(Pv, "lian-li-o11-vision", "dual", ""));
        e.Apply(new SetFanSlot(Pv, "tt|quad-1|1", "side-1"));
        e.Apply(new SetFanSlot(Pv, "tt|quad-1|2", "rear-2"));
        e.Apply(new SetCase(Pv, "custom", "tower", ""));
        Assert.Empty(_store.Load().Case!.Slots);
    }

    [Fact]
    public async Task Case_Commands_NeverTouchFanSpeeds()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e);
        var before = C("quad-1").Writes.Count;
        e.Apply(new SetCase(Pv, "lian-li-o11-vision", "dual", "bottom"));
        e.Apply(new SetFanSlot(Pv, "tt|quad-1|1", "bottom-1"));
        Temps(e);
        await Tick(e);
        Assert.Equal(before, C("quad-1").Writes.Count); // a tick after the commands writes nothing new for them
    }

    private static Gust.Core.Cases.CaseDesign O11Design() => Gust.Core.Cases.CaseDesignRules.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "o11-vision-360.json")), out _, out _)!;

    [Fact]
    public async Task CaseDesign_SavedInState_FansPlaced_AndNoFanSpeedTouched()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e);
        var before = C("quad-1").Writes.Count;

        e.Apply(new SetCaseDesign(Pv, O11Design()));
        e.Apply(new SetFanSlot(Pv, "tt|quad-1|1", "side-1"));
        await Tick(e);

        var saved = _store.Load().Case!;
        Assert.Equal(("ai", "dual", "side"), (saved.CaseId, saved.Template, saved.Radiator));
        Assert.Equal("side-1", saved.Slots["tt|quad-1|1"]);
        Assert.Equal("Lian Li O11 Vision", e.BuildState().Case!.Design!.CaseName);
        Assert.Equal(1, LogCount("INFO Case set to an AI model: Lian Li O11 Vision (7 fan positions)"));
        Assert.Equal(before, C("quad-1").Writes.Count);
    }

    [Fact]
    public async Task CaseDesign_OutOfRange_IgnoredAndLogged_OldCaseKept()
    {
        var e = await Started(Manual(40));
        e.Apply(new SetCase(Pv, "lian-li-o11-vision", "dual", "side"));
        e.Apply(new SetCaseDesign(Pv, O11Design() with { WidthMm = 9000 }));
        Assert.Equal("lian-li-o11-vision", _store.Load().Case!.CaseId);
        Assert.Contains("ERROR Ignored setCaseDesign:", LogText());
    }

    [Fact]
    public async Task CaseDesign_PickingATableCase_DropsTheModel()
    {
        var e = await Started(Manual(40));
        e.Apply(new SetCaseDesign(Pv, O11Design()));
        e.Apply(new SetCase(Pv, "lian-li-o11-vision", "dual", ""));
        Assert.Null(_store.Load().Case!.Design);
    }

}
