using Gust.Core.Devices;
using Gust.Core.Fans;
using Gust.Core.Ipc;

namespace Gust.Core.Tray;

/// <summary>One fan as the 3D view lists and draws it.</summary>
/// <param name="Slot">The slot it sits in; null while it is in the "not placed" tray.</param>
/// <param name="HasLights">The fan's source has lighting (USB controller fans).</param>
public sealed record CaseFan(string Key, string Name, string Source, int? Rpm, int? ReportedPercent, int TargetPercent, bool Controlled,
    bool Stalled, bool HasLights, string GroupName, string? Slot);

/// <summary>The fans of a state for the 3D view: every present port with a fan on it, in device then port order.</summary>
public static class CaseFans
{
    public static IReadOnlyList<CaseFan> List(State s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var counts = s.Controllers.GroupBy(c => c.Family).ToDictionary(g => g.Key, g => g.Count());
        var seen = new Dictionary<ControllerFamily, int>();
        var list = new List<CaseFan>();
        foreach (var c in s.Controllers)
        {
            var family = FamilyName(c.Family);
            seen[c.Family] = seen.GetValueOrDefault(c.Family) + 1;
            var device = counts[c.Family] == 1 ? family : $"{family} {seen[c.Family]}";
            if (c.Gone) continue;
            foreach (var p in c.Ports.OrderBy(p => p.Port))
            {
                if (p.NoFan) continue;
                var key = new FanKey(c.Source, c.Key, p.Port).ToString();
                var group = s.Groups.FirstOrDefault(g => g.FanKeys.Contains(key, StringComparer.Ordinal));
                var slot = s.Case is { } cs && cs.Slots.TryGetValue(key, out var sl) ? sl : null;
                list.Add(new CaseFan(key, c.Source == FanSourceIds.Thermaltake ? $"{device} · {p.Name}" : p.Name, device, p.Rpm, p.ReportedPercent,
                    p.TargetPercent, p.Controlled, p.Stalled, c.Source == FanSourceIds.Thermaltake, group?.Name ?? "Case fans", slot));
            }
        }
        return list;
    }

    /// <summary>A graphics card fan: it is part of the card, so it never sits in a case position.</summary>
    public static bool OnCard(string fanKey) => fanKey.StartsWith(FanSourceIds.GraphicsCard + "|", StringComparison.Ordinal);

    public static string FamilyName(ControllerFamily f) => f switch
    {
        ControllerFamily.RiingQuad => "Riing Quad",
        ControllerFamily.RiingTrio => "Riing Trio",
        ControllerFamily.RiingPlus => "Riing Plus",
        ControllerFamily.Motherboard => "Motherboard",
        ControllerFamily.GraphicsCard => "Graphics card",
        _ => f.ToString(),
    };
}
