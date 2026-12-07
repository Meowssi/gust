namespace Gust.Core.Control;

public enum FanMode { Manual, Auto }

/// <param name="StuckMeansAllFans">The keys of watched devices that are not USB controllers: one of them stuck is an all-fans cause.</param>
public sealed record PolicyInput(
    bool MaxNow,
    bool EmergencyActive,
    bool AllFansFailSafe,
    bool Latched,
    bool TrayHold,
    bool PipeHold,
    IReadOnlySet<string> GoneWithFans,
    IReadOnlySet<string> Stuck,
    IReadOnlySet<string> NotObeying,
    IReadOnlyCollection<string> PresentKeys,
    IReadOnlySet<string> StuckMeansAllFans);

/// <summary>
/// Names the present controllers that must run at 100% (spec §8). Any all-fans cause puts every
/// present controller there; a stuck or not-obeying controller goes to 100% on its own. A stuck device that is not a USB
/// controller (in <see cref="PolicyInput.StuckMeansAllFans"/>) is an all-fans cause (v2 spec §6).
/// Normal speeds come from <see cref="GroupPolicy"/>.
/// </summary>
public static class SpeedPolicy
{
    public static IReadOnlySet<string> ForcedFull(PolicyInput i)
    {
        ArgumentNullException.ThrowIfNull(i);
        var allFans = AllFansCause(i) is not null;
        var result = new HashSet<string>();
        foreach (var key in i.PresentKeys)
            if (allFans || i.Stuck.Contains(key) || i.NotObeying.Contains(key)) result.Add(key);
        return result;
    }

    /// <summary>The first cause that decides the speeds, in plain English. <paramref name="modeText"/> stands where v1 said Manual or Auto.</summary>
    public static string Reason(PolicyInput i, string modeText)
    {
        ArgumentNullException.ThrowIfNull(i);
        if (AllFansCause(i) is { } cause) return cause;

        var held = i.PresentKeys.Where(k => i.Stuck.Contains(k) || i.NotObeying.Contains(k)).ToList();
        return held.Count == 0 ? modeText : $"{modeText}; 100% for controller {string.Join(", ", held)} (stuck or not obeying)";
    }

    private static string? AllFansCause(PolicyInput i)
    {
        if (i.Latched) return "Latched at 100% (control loop hung)";
        if (i.AllFansFailSafe) return "Fail-safe: temperatures not fresh";
        if (i.EmergencyActive) return "Emergency: temperature too high";
        if (i.MaxNow) return "Max now";
        if (i.TrayHold) return "Tray hold";
        if (i.PipeHold) return "Pipe hold";
        if (i.GoneWithFans.Count > 0) return $"Controller gone with fans running: {string.Join(", ", i.GoneWithFans.Order(StringComparer.Ordinal))}";
        var stuckSources = i.Stuck.Where(i.StuckMeansAllFans.Contains).Order(StringComparer.Ordinal).ToList();
        if (stuckSources.Count > 0) return $"Fan source not answering: {string.Join(", ", stuckSources)}";
        return null;
    }
}
