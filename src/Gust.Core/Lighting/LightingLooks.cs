using Gust.Core.Settings;

namespace Gust.Core.Lighting;

/// <summary>Which look a lit fan shows (spec §2.7): its own, else its group's, else "All fans".</summary>
public static class LightingLooks
{
    public static LightingSettings For(GustSettings s, string fanKey, string groupId)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.FanLooks.TryGetValue(fanKey, out var own)) return own;
        if (s.GroupLooks.TryGetValue(groupId, out var group)) return group;
        return s.Lighting;
    }

    /// <summary>Where the look comes from, for the window's label.</summary>
    public static LookSource SourceOf(GustSettings s, string fanKey, string groupId) =>
        s.FanLooks.ContainsKey(fanKey) ? LookSource.Fan : s.GroupLooks.ContainsKey(groupId) ? LookSource.Group : LookSource.AllFans;
}

public enum LookSource { AllFans, Group, Fan }
