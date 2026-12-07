using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Settings;

namespace Gust.Core.Tray;

/// <summary>One group's line in the window: its fans, their average speed, and whether its slider can do anything.</summary>
public sealed record GroupRow(GroupState Group, int FanCount, int? AverageRpm, bool SliderEnabled);

/// <summary>What the window shows of the service's groups.</summary>
public static class GroupView
{
    /// <summary>The Case group always, any other group only when it has fans; in the order of <see cref="State.Groups"/>.</summary>
    public static IReadOnlyList<GroupRow> Rows(State s)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.Groups
            .Where(g => g.Id == GustSettings.CaseId || g.FanKeys.Count > 0)
            .Select(g => new GroupRow(g, g.FanKeys.Count, AverageRpm(s, g), g.FanKeys.Count > 0))
            .ToList();
    }

    /// <summary>The groups the curve selector offers: the same set as <see cref="Rows"/>.</summary>
    public static IReadOnlyList<GroupState> CurveChoices(State s) => Rows(s).Select(r => r.Group).ToList();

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

    /// <summary>
    /// The temperature the group's curve is read at now, for the curve's "Now" marker: the one the group watches, not always the
    /// hotter of the two. Null when the service says the group has no reading.
    /// </summary>
    public static double? CurveTemp(State s, GroupState g)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(g);
        if (g.InputMissing) return null;
        var cpu = s.CpuC is { } c && double.IsFinite(c) ? c : (double?)null;
        var gpu = s.GpuC is { } d && double.IsFinite(d) ? d : (double?)null;
        return g.Input switch
        {
            GroupInput.Cpu => cpu,
            GroupInput.Gpu => gpu,
            _ => cpu is null ? gpu : gpu is null ? cpu : Math.Max(cpu.Value, gpu.Value),
        };
    }

    /// <summary>What the curve on screen does, in one line.</summary>
    public static string CurveSentence(State s, GroupState g)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(g);
        var what = g.Input switch
        {
            GroupInput.Cpu => "as the CPU gets hotter",
            GroupInput.Gpu => "as the graphics card gets hotter",
            _ => "with the CPU or the graphics card, whichever is hotter",
        };
        var line = $"This curve speeds up “{g.Name}” {what}.";
        if (g.FanKeys.Count > 0 && !StateView.RunsAny(s, g))
            line += " Gust is not controlling those fans yet, so it does nothing until you switch them on under Fans.";
        return line;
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
