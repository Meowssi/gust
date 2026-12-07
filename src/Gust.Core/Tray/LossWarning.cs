using Gust.Core.Cases;
using Gust.Core.Ipc;
using Gust.Core.Settings;

namespace Gust.Core.Tray;

/// <summary>
/// The question the window asks before it sends commands that would undo something the user set up: a fan's spot in the case, the
/// AI case model, or own colours. It works from the commands and not from which button was pressed, so every button, list and drag
/// that sends them is covered. It plays the commands on a copy of the case with the same rules the service uses.
/// </summary>
public static class LossWarning
{
    private const int NamedAtMost = 3;

    /// <summary>What would be lost, ending in "Go ahead?"; null when nothing is.</summary>
    public static string? For(State current, IReadOnlyList<object> commands)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(commands);
        var lines = new List<string>();
        if (current.Case is { } before) CaseLosses(current, before, commands, lines);
        var own = current.FanLighting.Count + current.GroupLighting.Count;
        if (own > 0 && commands.Any(c => c is SetLighting))
            lines.Add($"This clears the own colours of {own} {(own == 1 ? "group or fan" : "groups or fans")} and gives every fan the same look.");
        return lines.Count == 0 ? null : string.Join("\n\n", lines) + "\n\nGo ahead?";
    }

    private static void CaseLosses(State current, CaseSetup before, IReadOnlyList<object> commands, List<string> lines)
    {
        var after = commands.Aggregate(before, Apply);

        if (before.Design is { } model)
        {
            if (after.Design is null)
                lines.Add("This throws away your AI model of the case. Building it again uses your API key and costs money.");
            else if (!Same(model, after.Design) && !IsRadiatorMove(model, after.Design))
                lines.Add("This replaces your AI model of the case.");
        }

        // One fan put somewhere by the user is a move they chose; anything else that changes a fan's spot is asked about.
        var chosen = commands is [SetFanSlot { Slot.Length: > 0 } one] ? one.FanKey : null;
        var taken = new List<string>();
        var moved = new List<string>();
        foreach (var (fan, slot) in before.Slots.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (fan == chosen) continue;
            if (!after.Slots.TryGetValue(fan, out var now)) taken.Add(fan);
            else if (now != slot) moved.Add(fan);
        }
        if (taken.Count > 0) lines.Add($"This takes {Who(current, taken)} out of {(taken.Count == 1 ? "its spot" : "their spots")} in your case.");
        if (moved.Count > 0) lines.Add($"This moves {Who(current, moved)} to {(moved.Count == 1 ? "another spot" : "other spots")} in your case.");
    }

    private static CaseSetup Apply(CaseSetup setup, object command) => command switch
    {
        SetCase c => CaseSetupRules.WithCase(setup, c.CaseId, c.Template, c.Radiator, out _) ?? setup,
        SetCaseDesign c => CaseSetupRules.WithDesign(setup, c.Design, out _) ?? setup,
        SetRadiatorSides c => CaseSetupRules.WithBothSides(setup, c.Both, out _) ?? setup,
        SetFanSlot c => CaseSetupRules.WithSlot(setup, c.FanKey, c.Slot, out _) ?? setup,
        _ => setup,
    };

    private static bool Same(CaseDesign a, CaseDesign b) => CaseDesignRules.Serialize(a) == CaseDesignRules.Serialize(b);

    private static bool IsRadiatorMove(CaseDesign before, CaseDesign after) =>
        after.Radiator is { } r && CaseDesignRules.MoveRadiator(before, r.Face) is { } moved && Same(moved, after);

    /// <summary>The fans by name when there are few and all are plugged in, else how many.</summary>
    private static string Who(State current, IReadOnlyList<string> keys)
    {
        var names = CaseFans.List(current).ToDictionary(f => f.Key, f => f.Name, StringComparer.Ordinal);
        if (keys.Count <= NamedAtMost && keys.All(names.ContainsKey)) return string.Join(", ", keys.Select(k => names[k]));
        return keys.Count == 1 ? "1 fan" : $"{keys.Count} fans";
    }
}
