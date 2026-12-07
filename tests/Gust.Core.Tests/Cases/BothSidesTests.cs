using Gust.Core.Cases;
using Gust.Core.Devices;
using Gust.Core.Ipc;
using Gust.Core.Lighting;
using Gust.Core.Settings;
using Gust.Core.Tests.Fakes;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Cases;

/// <summary>A radiator with fans on both sides, and setting several fans' lights at once.</summary>
public class BothSidesTests
{
    private const string A = "tt|quad-1|1", B = "tt|quad-1|2";

    private static CaseSetup Side(Dictionary<string, string>? placed = null) => new("lian-li-o11-vision", "dual", "side", placed ?? []);

    private static State Ten(CaseSetup? setup) => TestStates.Basic() with
    {
        Controllers = [.. new[] { "quad-1", "quad-2" }.Select(k => TestStates.Controller(k, [.. Enumerable.Range(1, 5).Select(i => TestStates.Port(i, 1500))]))],
        Case = setup,
    };

    [Fact]
    public void SlotsOf_AddsOnePositionBehindEachRadiatorPosition()
    {
        var one = CaseSetupRules.SlotsOf(Side());
        var two = CaseSetupRules.SlotsOf(Side() with { BothSides = true });
        Assert.Equal(one, two.Take(one.Count));
        Assert.Equal(["side-b1", "side-b2", "side-b3"], two.Skip(one.Count).Select(s => s.Id));
        Assert.Equal("Side back 1", two[one.Count].Label);
        Assert.All(two.Skip(one.Count), s => Assert.True(s.Behind && s.OnRadiator && s.Id.Length <= 16));
        Assert.Equal(two.Count, two.Select(s => s.Id).Distinct().Count());
    }

    [Fact]
    public void WithBothSides_NeedsARadiator_AndTurningItOffEmptiesTheBack()
    {
        Assert.Null(CaseSetupRules.WithBothSides(null, true, out var error));
        Assert.NotNull(error);
        Assert.Null(CaseSetupRules.WithBothSides(Side() with { Radiator = "" }, true, out error));
        Assert.NotNull(error);

        var on = CaseSetupRules.WithBothSides(Side(new() { [A] = "side-1" }), true, out error)!;
        Assert.Null(error);
        var placed = CaseSetupRules.WithSlot(on, B, "side-b1", out error)!;
        Assert.Null(CaseSetupRules.Validate(placed));
        var off = CaseSetupRules.WithBothSides(placed, false, out _)!;
        Assert.Equal([A], off.Slots.Keys);
        Assert.Null(CaseSetupRules.Validate(off));
    }

    [Fact]
    public void ACaseChange_KeepsItOnlyWhileThereIsARadiator()
    {
        var on = Side() with { BothSides = true };
        Assert.True(CaseSetupRules.WithCase(on, on.CaseId, on.Template, "side", out _)!.BothSides);
        Assert.False(CaseSetupRules.WithCase(on, on.CaseId, on.Template, "", out _)!.BothSides);
        Assert.NotNull(CaseSetupRules.Validate(on with { Radiator = "" }));
        Assert.False(CaseSetupRules.Sanitize(on with { Radiator = "" }, out var notes)!.BothSides);
        Assert.NotNull(notes);
        Assert.True(CaseSetupRules.Sanitize(on, out notes)!.BothSides);
        Assert.Null(notes);
    }

    [Fact]
    public void PlaceAll_FillsFrontThenBackThenTheRest()
    {
        var slots = TrayCommands.PlaceAll(Ten(Side() with { BothSides = true })).Cast<SetFanSlot>().Select(c => c.Slot).ToList();
        Assert.Equal(["side-1", "side-2", "side-3", "side-b1", "side-b2", "side-b3"], slots.Take(6));
        Assert.Equal(10, slots.Count);
    }

    [Fact]
    public void RadiatorSides_SendsOnlyAChange_AndThePipeCarriesIt()
    {
        var state = Ten(Side());
        var command = Assert.IsType<SetRadiatorSides>(Assert.Single(TrayCommands.RadiatorSides(state, true)));
        Assert.Empty(TrayCommands.RadiatorSides(state, false));
        Assert.Throws<ArgumentException>(() => TrayCommands.RadiatorSides(Ten(null), true));
        var back = Assert.IsType<SetRadiatorSides>(MessageCodec.Decode(MessageCodec.Encode(command), out var error));
        Assert.Null(error);
        Assert.True(back.Both);
    }

    [Fact]
    public void LightingForFans_ChangesOneThingInEachLitFan()
    {
        var state = TestStates.Wire(TestStates.WithGroup(TestStates.Basic(), "case", g => g with { FanKeys = [A, B] }));
        var blue = new Rgb(0, 0, 255);
        var commands = TrayCommands.LightingForFans(state, [A, B, "mb|nothing|1"], l => l with { Color = blue })
            .Cast<SetFanLighting>().ToList();
        Assert.Equal([A, B], commands.Select(c => c.FanKey));
        Assert.All(commands, c => Assert.Equal(state.Lighting with { Color = blue }, c.Lighting));
    }
}
