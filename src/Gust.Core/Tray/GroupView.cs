using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Settings;

namespace Gust.Core.Tray;

/// <summary>One group's line in the window: its fans, their average speed.</summary>
public sealed record GroupRow(GroupState Group, int FanCount, int? AverageRpm);

/// <summary>What the window shows of the service's groups.</summary>
public static class GroupView
{
    /// <summary>The Case group always, any other group only when it has fans; in the order of <see cref="State.Groups"/>.</summary>
    public static IReadOnlyList<GroupRow> Rows(State s)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.Groups
            .Where(g => g.Id == GustSettings.CaseId || g.FanKeys.Count > 0)
            .Select(g => new GroupRow(g, g.FanKeys.Count, AverageRpm(s, g)))
            .ToList();
    }

    /// <summary>
    /// The speed of every turning fan, for the Overview's average and count. The pump is not a fan and runs much faster, so its group
    /// is left out; so are empty ports and controllers that are gone or stuck.
    /// </summary>
    public static IReadOnlyList<int> FanSpeeds(State s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var pumps = s.Groups.Where(g => g.Kind == GroupKind.Pump).SelectMany(g => g.FanKeys)
            .Select(text => FanKey.TryParse(text, out var key) ? (key.Device, key.Index) : default)
            .ToHashSet();
        return [.. s.Controllers.Where(c => !c.Gone && !c.Stuck)
            .SelectMany(c => c.Ports.Where(p => !p.NoFan && p.Rpm is > 0 && !pumps.Contains((c.Key, p.Port))))
            .Select(p => p.Rpm!.Value)];
    }

    public static string InputText(GroupInput input) => input switch
    {
        GroupInput.Cpu => "CPU",
        GroupInput.Gpu => "Graphics card",
        _ => "Hotter of CPU and graphics card",
    };

    private static int? AverageRpm(State s, GroupState g)
    {
        var rpms = new List<int>();
        foreach (var text in g.FanKeys)
        {
            if (!FanKey.TryParse(text, out var key)) continue;
            var controller = s.Controllers.FirstOrDefault(c => !c.Gone && c.Key == key.Device);
            var port = controller?.Ports.FirstOrDefault(p => p.Port == key.Index);
            if (port is { NoFan: false, Rpm: { } rpm }) rpms.Add(rpm);
        }
        return rpms.Count == 0 ? null : (int)Math.Round(rpms.Average());
    }
}
