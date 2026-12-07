using System.Text.Json.Serialization;
using Gust.Core.Cases;
using Gust.Core.Fans;

namespace Gust.Core.Settings;

/// <summary>
/// The user's case (spec §10) and where each fan sits in it. Stored in settings as an optional field, so a file without it loads
/// as before. <see cref="CaseId"/> is a table id or <c>custom</c>; <see cref="Radiator"/> is a face name ("top", "side"...) or empty.
/// <see cref="Slots"/> maps a fan key to a slot id; a fan that is gone keeps its place for when it comes back.
/// <see cref="Design"/> is set only when <see cref="CaseId"/> is <c>ai</c>: the case, its parts and its fan positions as described.
/// <see cref="BothSides"/> means the radiator has fans on both sides, which adds a position behind each of its front ones.
/// </summary>
public sealed record CaseSetup(
    [property: JsonRequired] string CaseId,
    [property: JsonRequired] string Template,
    [property: JsonRequired] string Radiator,
    [property: JsonRequired] Dictionary<string, string> Slots,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CaseDesign? Design = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool BothSides = false);

public static class CaseSetupRules
{
    public const int MaxPlaced = 256;

    /// <summary>The case the setup describes: the table's case when the template still matches it, else the template's own shape.</summary>
    public static CaseModel Model(CaseSetup c)
    {
        if (c.CaseId == CaseTemplates.DesignCaseId && c.Design is { Mounts: not null } d) return CaseDesignRules.Model(d);
        if (CaseTable.ById(c.CaseId) is { } m && m.Template == c.Template) return m;
        return CaseTemplates.Generic(c.Template);
    }

    /// <summary>
    /// Every fan position of the setup. The radiator's own positions are marked. With fans on both sides, each of them is followed at
    /// the end of the list by the position behind it (id <c>side-b1</c> for the one behind <c>side-1</c>).
    /// </summary>
    public static IReadOnlyList<CaseSlot> SlotsOf(CaseSetup c)
    {
        var described = c.CaseId == CaseTemplates.DesignCaseId && c.Design is { Mounts: not null };
        var slots = described ? CaseDesignRules.Slots(c.Design!) : CaseLayout.Slots(Model(c));
        // A described case marks its radiator's positions itself; in a table case the radiator takes its whole face.
        if (!described && !string.IsNullOrEmpty(c.Radiator))
            slots = [.. slots.Select(s => s with { OnRadiator = s.Face.ToString().Equals(c.Radiator, StringComparison.OrdinalIgnoreCase) })];
        if (!c.BothSides) return slots;
        var behind = slots.Where(s => s.OnRadiator).Select(s => s with
        {
            Id = s.Id.Replace("-", "-b", StringComparison.Ordinal),
            Label = $"{s.Face} back {s.Id[(s.Id.IndexOf('-') + 1)..]}",
            Behind = true,
        });
        return [.. slots, .. behind];
    }

    /// <summary>The fan in each slot id; a slot with nobody is absent.</summary>
    public static Dictionary<string, string> FansBySlot(CaseSetup c) =>
        c.Slots.GroupBy(p => p.Value).ToDictionary(g => g.Key, g => g.OrderBy(p => p.Key, StringComparer.Ordinal).First().Key, StringComparer.Ordinal);

    public static string? Validate(CaseSetup c)
    {
        if (c is null) return "case setup missing";
        if (CaseTemplates.Find(c.Template) is null) return $"case: unknown template '{c.Template}'";
        if (c.CaseId is null || c.CaseId.Length is < 1 or > 40) return "case: id must be 1-40 characters";
        if (c.Radiator is null) return "case: radiator missing";
        if (c.BothSides && c.Radiator.Length == 0) return "case: fans on both sides need a radiator";
        if (c.CaseId == CaseTemplates.DesignCaseId)
        {
            if (CaseDesignRules.Validate(c.Design) is { } bad) return "case: " + bad;
            if (c.Template != CaseDesignRules.TemplateOf(c.Design!)) return "case: template does not match the case model";
            if (c.Radiator != (c.Design!.Radiator?.Face ?? "")) return "case: radiator does not match the case model";
        }
        else
        {
            if (c.Design is not null) return "case: only an AI case carries a model";
            if (c.CaseId != CaseTemplates.CustomCaseId && CaseTable.ById(c.CaseId) is not { } known) return $"case: unknown case '{c.CaseId}'";
            if (c.CaseId != CaseTemplates.CustomCaseId && CaseTable.ById(c.CaseId)!.Template != c.Template) return "case: template does not match the case";
            if (c.Radiator.Length > 0 && !Model(c).RadiatorFaces.Contains(c.Radiator)) return $"case: no radiator position '{c.Radiator}'";
        }
        if (c.Slots is null) return "case: slots missing";
        if (c.Slots.Count > MaxPlaced) return $"case: {c.Slots.Count} placed fans, at most {MaxPlaced}";
        var ids = SlotsOf(c).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, slot) in c.Slots)
        {
            if (!FanKey.TryParse(key, out _)) return $"case: '{key}' is not a fan key";
            if (slot is null || !ids.Contains(slot)) return $"case: fan {key} is in unknown slot '{slot}'";
            if (!used.Add(slot)) return $"case: slot {slot} holds more than one fan";
        }
        return null;
    }

    /// <summary>
    /// Load-time repair: an unknown template drops the whole setup; an unknown case id becomes custom; a bad radiator is cleared; a
    /// placement with a bad key or a slot the case does not have is dropped, and a slot with two fans keeps the first by key.
    /// </summary>
    public static CaseSetup? Sanitize(CaseSetup? c, out string? notes)
    {
        notes = null;
        if (c is null) return null;
        if (c.Template is null || CaseTemplates.Find(c.Template) is null)
        {
            notes = "dropped the case setup: unknown template";
            return null;
        }
        var lines = new List<string>();
        var id = c.CaseId;
        CaseSetup fixedUp;
        CaseDesign? design = null;
        if (id == CaseTemplates.DesignCaseId && c.Design is not null)
        {
            design = CaseDesignRules.Normalize(c.Design, out _, out var why);
            if (design is null) lines.Add($"dropped the AI case model ({why})");
            else if (CaseDesignRules.Validate(c.Design) is not null) lines.Add("repaired values in the AI case model");
        }
        if (design is not null)
        {
            fixedUp = new CaseSetup(CaseTemplates.DesignCaseId, CaseDesignRules.TemplateOf(design), design.Radiator?.Face ?? "",
                new Dictionary<string, string>(StringComparer.Ordinal), design);
        }
        else
        {
            if (string.IsNullOrEmpty(id) || id.Length > 40 || id != CaseTemplates.CustomCaseId && CaseTable.ById(id)?.Template != c.Template)
            {
                if (id != CaseTemplates.CustomCaseId) lines.Add($"case '{id}' is not in the table; kept as custom");
                id = CaseTemplates.CustomCaseId;
            }
            fixedUp = new CaseSetup(id, c.Template, c.Radiator ?? "", new Dictionary<string, string>(StringComparer.Ordinal));
            if (fixedUp.Radiator.Length > 0 && !Model(fixedUp).RadiatorFaces.Contains(fixedUp.Radiator))
            {
                lines.Add($"dropped radiator position '{fixedUp.Radiator}'");
                fixedUp = fixedUp with { Radiator = "" };
            }
        }
        if (c.BothSides)
        {
            if (fixedUp.Radiator.Length > 0) fixedUp = fixedUp with { BothSides = true };
            else lines.Add("dropped fans on both sides: there is no radiator");
        }
        var slots = SlotsOf(fixedUp).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var dropped = 0;
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, slot) in (c.Slots ?? []).OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!FanKey.TryParse(key, out _) || slot is null || !slots.Contains(slot) || !used.Add(slot) || fixedUp.Slots.Count >= MaxPlaced) { dropped++; continue; }
            fixedUp.Slots[key] = slot;
        }
        if (dropped > 0) lines.Add($"dropped {dropped} fan placement(s) that did not fit the case");
        if (lines.Count > 0) notes = "Case: " + string.Join("; ", lines);
        return fixedUp;
    }

    /// <summary>
    /// Picks the case. A table case needs its own template; <c>custom</c> takes any template. Placements that still have a slot in the
    /// new shape stay. Returns null and a reason when the choice is not valid.
    /// </summary>
    public static CaseSetup? WithCase(CaseSetup? old, string caseId, string template, string radiator, out string? error)
    {
        error = null;
        if (CaseTemplates.Find(template) is null) { error = $"unknown template '{template}'"; return null; }
        if (caseId != CaseTemplates.CustomCaseId)
        {
            if (CaseTable.ById(caseId) is not { } m) { error = $"unknown case '{caseId}'"; return null; }
            if (m.Template != template) { error = "the template does not match that case"; return null; }
        }
        var next = new CaseSetup(caseId, template, radiator ?? "", [], BothSides: old is { BothSides: true } && !string.IsNullOrEmpty(radiator));
        var model = Model(next);
        if (next.Radiator.Length > 0 && !model.RadiatorFaces.Contains(next.Radiator)) { error = $"no radiator position '{next.Radiator}' in this case"; return null; }
        var slots = SlotsOf(next).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var (key, slot) in old?.Slots ?? [])
            if (slots.Contains(slot)) next.Slots[key] = slot;
        return next;
    }

    /// <summary>
    /// Uses a described case (the AI build). Placements that still have a slot in it stay. Returns null and a reason when the
    /// model is not valid.
    /// </summary>
    public static CaseSetup? WithDesign(CaseSetup? old, CaseDesign design, out string? error)
    {
        error = CaseDesignRules.Validate(design);
        if (error is not null) return null;
        var next = new CaseSetup(CaseTemplates.DesignCaseId, CaseDesignRules.TemplateOf(design), design.Radiator?.Face ?? "",
            new Dictionary<string, string>(StringComparer.Ordinal), design, old is { BothSides: true } && design.Radiator is not null);
        var slots = SlotsOf(next).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var (key, slot) in old?.Slots ?? [])
            if (slots.Contains(slot)) next.Slots[key] = slot;
        return next;
    }

    /// <summary>
    /// Says whether the radiator has fans on both sides. Turning it off takes out the fans that were behind it. Needs a case with a
    /// radiator to turn it on.
    /// </summary>
    public static CaseSetup? WithBothSides(CaseSetup? old, bool both, out string? error)
    {
        error = null;
        if (old is null) { error = "choose a case first"; return null; }
        if (both && string.IsNullOrEmpty(old.Radiator)) { error = "this case has no radiator"; return null; }
        var next = old with { BothSides = both };
        var slots = SlotsOf(next).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        return next with { Slots = old.Slots.Where(p => slots.Contains(p.Value)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal) };
    }

    /// <summary>Puts a fan in a slot (an empty slot id takes it out). A fan already in that slot is taken out. Needs a case to be chosen.</summary>
    public static CaseSetup? WithSlot(CaseSetup? old, string fanKey, string slot, out string? error)
    {
        error = null;
        if (old is null) { error = "choose a case first"; return null; }
        if (!FanKey.TryParse(fanKey, out _)) { error = $"'{fanKey}' is not a fan key"; return null; }
        var slots = new Dictionary<string, string>(old.Slots, StringComparer.Ordinal);
        slots.Remove(fanKey);
        if (!string.IsNullOrEmpty(slot))
        {
            if (!SlotsOf(old).Any(s => s.Id == slot)) { error = $"this case has no slot '{slot}'"; return null; }
            foreach (var other in slots.Where(p => p.Value == slot).Select(p => p.Key).ToList()) slots.Remove(other);
            if (slots.Count >= MaxPlaced) { error = $"already {MaxPlaced} placed fans"; return null; }
            slots[fanKey] = slot;
        }
        return old with { Slots = slots };
    }
}
