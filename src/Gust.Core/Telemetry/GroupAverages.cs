using Gust.Core.Fans;
using Gust.Core.Ipc;

namespace Gust.Core.Telemetry;

/// <summary>
/// Each group's average fan speed for the graph and the temperature log (spec §8: fan speeds per group). The mean rpm of the group's
/// present fans that have a reading and are not "no fan", controlled or not; 0 when it has none. The service's history and the
/// window's live samples use the same rule.
/// </summary>
public static class GroupAverages
{
    public static IReadOnlyDictionary<string, int> From(State s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var ports = new Dictionary<string, PortState>(StringComparer.Ordinal);
        foreach (var c in s.Controllers)
        {
            if (c.Gone) continue;
            foreach (var p in c.Ports) ports[new FanKey(c.Source, c.Key, p.Port).ToString()] = p;
        }
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var g in s.Groups)
        {
            var rpms = g.FanKeys.Select(k => ports.GetValueOrDefault(k)).Where(p => p is { NoFan: false, Rpm: not null }).Select(p => p!.Rpm!.Value).ToList();
            result[g.Id] = rpms.Count == 0 ? 0 : (int)Math.Round(rpms.Average());
        }
        return result;
    }
}
