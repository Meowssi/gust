using Gust.Core.Cases;
using Gust.Core.Settings;

namespace Gust.Core.Tests.Cases;

public class CaseSetupTests
{
    private const string A = "tt|quad-1|1", B = "tt|quad-1|2", C = "tt|quad-1|3";

    private static CaseSetup O11(params (string Key, string Slot)[] placed) =>
        new("lian-li-o11-vision", "dual", "", placed.ToDictionary(p => p.Key, p => p.Slot));

    [Fact]
    public void WithSlot_PlacesFan_AndTakingTheSlotMovesThePreviousFanOut()
    {
        var s = CaseSetupRules.WithSlot(O11(), A, "side-1", out var e)!;
        Assert.Null(e);
        s = CaseSetupRules.WithSlot(s, B, "side-1", out e)!;
        Assert.Equal(B, Assert.Single(s.Slots).Key);
        Assert.Null(CaseSetupRules.Validate(s));
    }

    [Fact]
    public void WithSlot_MovingAFanFreesItsOldSlot()
    {
        var s = CaseSetupRules.WithSlot(O11((A, "side-1")), A, "bottom-2", out _)!;
        Assert.Equal("bottom-2", s.Slots[A]);
        Assert.Single(s.Slots);
    }

    [Fact]
    public void WithSlot_EmptySlot_TakesFanOut() =>
        Assert.Empty(CaseSetupRules.WithSlot(O11((A, "side-1")), A, "", out _)!.Slots);

    [Fact]
    public void WithSlot_Refuses_NoCase_BadKey_UnknownSlot()
    {
        Assert.Null(CaseSetupRules.WithSlot(null, A, "side-1", out var e));
        Assert.Contains("choose a case", e);
        Assert.Null(CaseSetupRules.WithSlot(O11(), "not a key", "side-1", out e));
        Assert.Null(CaseSetupRules.WithSlot(O11(), A, "top-1", out e)); // the O11 Vision has no top fans
        Assert.Contains("no slot", e);
    }

    [Fact]
    public void WithCase_KeepsPlacementsThatStillFit_DropsTheRest()
    {
        var old = O11((A, "side-1"), (B, "rear-2"));
        var next = CaseSetupRules.WithCase(old, CaseTemplates.CustomCaseId, CaseTemplates.Tower, "", out var e)!;
        Assert.Null(e);
        Assert.Empty(next.Slots); // a tower has rear-1 only, and no side slots
        var next2 = CaseSetupRules.WithCase(old, "lian-li-o11-dynamic-mini", "dual", "bottom", out _)!;
        Assert.Equal(A, Assert.Single(next2.Slots).Key); // side-1 survives; the mini has rear-1 only
    }

    [Fact]
    public void WithCase_Refuses_WrongTemplateForTableCase_UnknownCase_BadRadiator()
    {
        Assert.Null(CaseSetupRules.WithCase(null, "lian-li-o11-vision", "tower", "", out var e));
        Assert.Null(CaseSetupRules.WithCase(null, "nope", "tower", "", out e));
        Assert.Null(CaseSetupRules.WithCase(null, "lian-li-o11-vision", "dual", "top", out e)); // no top fans, so no top radiator
        Assert.Null(CaseSetupRules.WithCase(null, "custom", "round", "", out e));
    }

    [Fact]
    public void Validate_Refuses_DuplicateSlot_UnknownSlot_BadKey_BadRadiator()
    {
        Assert.NotNull(CaseSetupRules.Validate(O11((A, "side-1"), (B, "side-1"))));
        Assert.NotNull(CaseSetupRules.Validate(O11((A, "front-1"))));
        Assert.NotNull(CaseSetupRules.Validate(O11(("junk", "side-1"))));
        Assert.NotNull(CaseSetupRules.Validate(O11() with { Radiator = "top" }));
        Assert.Null(CaseSetupRules.Validate(O11() with { Radiator = "side" }));
    }

    [Fact]
    public void Sanitize_DropsBadPlacements_KeepsTheRest_AndSaysSo()
    {
        var bad = new CaseSetup("lian-li-o11-vision", "dual", "top",
            new() { [A] = "side-1", [B] = "side-1", [C] = "top-1", ["junk"] = "side-2", ["tt|quad-1|4"] = "bottom-1" });
        var fixedUp = CaseSetupRules.Sanitize(bad, out var notes)!;
        Assert.Null(CaseSetupRules.Validate(fixedUp));
        Assert.Equal("", fixedUp.Radiator);
        Assert.Equal(new[] { A, "tt|quad-1|4" }, fixedUp.Slots.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.StartsWith("Case: ", notes);
    }

    [Fact]
    public void Sanitize_UnknownTemplate_DropsTheSetup() => Assert.Null(CaseSetupRules.Sanitize(new CaseSetup("custom", "round", "", []), out var n) is { } x ? x : null);

    [Fact]
    public void Sanitize_UnknownCaseId_BecomesCustom()
    {
        var s = CaseSetupRules.Sanitize(new CaseSetup("gone-case", "tower", "", new() { [A] = "front-1" }), out _)!;
        Assert.Equal("custom", s.CaseId);
        Assert.Equal("front-1", s.Slots[A]);
    }

    [Fact]
    public void Sanitize_CleanSetup_ChangesNothing()
    {
        var s = O11((A, "side-1"));
        var r = CaseSetupRules.Sanitize(s, out var notes)!;
        Assert.Null(notes);
        Assert.Equal(s.Slots, r.Slots);
    }

    [Fact]
    public void Settings_WithoutCase_StillValid_AndWithCase_Validated()
    {
        Assert.Null(SettingsValidator.Validate(GustSettings.Default));
        Assert.Null(SettingsValidator.Validate(GustSettings.Default with { Case = O11((A, "side-1")) }));
        Assert.NotNull(SettingsValidator.Validate(GustSettings.Default with { Case = O11((A, "front-9")) }));
    }

    [Fact]
    public void Settings_Sanitize_RepairsTheCase_BeforeValidation()
    {
        var s = GustSettings.Default with { Case = O11((A, "front-9"), (B, "side-2")) };
        var r = SettingsValidator.Sanitize(s, out var notes);
        Assert.Null(SettingsValidator.Validate(r));
        Assert.Equal(B, Assert.Single(r.Case!.Slots).Key);
        Assert.Contains("Case:", notes);
    }

    [Fact]
    public void Settings_NullRadiatorOrSlots_RepairedAndLoadable()
    {
        var s = GustSettings.Default with { Case = new CaseSetup("custom", "tower", null!, null!) };
        var r = SettingsValidator.Sanitize(s, out _);
        Assert.Null(SettingsValidator.Validate(r));
        Assert.Equal("", r.Case!.Radiator);
        Assert.Empty(r.Case.Slots);
    }
}
