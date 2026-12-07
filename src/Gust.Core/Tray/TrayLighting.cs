using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Lighting;

namespace Gust.Core.Tray;

/// <summary>What the lighting panel sets: "All fans", one group, or one fan (spec §2.7).</summary>
/// <param name="Key">Null for "All fans"; else the group id or the fan key.</param>
public sealed record LightTarget(LookSource Kind, string? Key)
{
    public static LightTarget All { get; } = new(LookSource.AllFans, null);
    public static LightTarget Group(string id) => new(LookSource.Group, id);
    public static LightTarget Fan(string key) => new(LookSource.Fan, key);
}

/// <summary>What the panel shows for a target: the look it shows now, whether that look is its own, and who it follows when not.</summary>
/// <param name="Follows">The name of what the look comes from ("Case fans", "All fans"); null when the look is the target's own,
/// and for "All fans".</param>
public sealed record LookView(LightingSettings Look, bool Own, string? Follows);

/// <summary>The window's view of per-group and per-fan lighting, from the service's last <see cref="State"/>.</summary>
public static class TrayLighting
{
    public const string AllFansName = "All fans";

    /// <summary>A fan that gets lighting frames: a controlled USB controller fan with something plugged in.</summary>
    public static bool IsLit(ControllerState c, PortState p) =>
        c.Source == FanSourceIds.Thermaltake && !p.NoFan && p.Controlled && !c.Gone;

    public static string FanKeyOf(ControllerState c, PortState p) => new FanKey(c.Source, c.Key, p.Port).ToString();

    /// <summary>The keys of every lit fan, in the window's order.</summary>
    public static IReadOnlyList<string> LitFans(State s) =>
        [.. s.Controllers.SelectMany(c => c.Ports.Where(p => IsLit(c, p)).Select(p => FanKeyOf(c, p)))];

    /// <summary>The groups that hold at least one lit fan, in the state's order.</summary>
    public static IReadOnlyList<GroupState> LitGroups(State s)
    {
        var lit = LitFans(s).ToHashSet(StringComparer.Ordinal);
        return [.. s.Groups.Where(g => g.FanKeys.Any(lit.Contains))];
    }

    public static GroupState? GroupOf(State s, string fanKey) => s.Groups.FirstOrDefault(g => g.FanKeys.Contains(fanKey));

    private static LightingSettings? Find(IReadOnlyList<KeyedLighting> looks, string? key) =>
        key is null ? null : looks.FirstOrDefault(k => k.Key == key)?.Lighting;

    /// <summary>The look a fan shows: its own, else its group's, else "All fans".</summary>
    public static LightingSettings LookOf(State s, string fanKey) =>
        Find(s.FanLighting, fanKey) ?? Find(s.GroupLighting, GroupOf(s, fanKey)?.Id) ?? s.Lighting;

    /// <summary>The target's look as the panel shows it.</summary>
    public static LookView View(State s, LightTarget t)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(t);
        switch (t.Kind)
        {
            case LookSource.Group:
                return Find(s.GroupLighting, t.Key) is { } g ? new LookView(g, true, null) : new LookView(s.Lighting, false, AllFansName);
            case LookSource.Fan:
                if (Find(s.FanLighting, t.Key) is { } f) return new LookView(f, true, null);
                var group = GroupOf(s, t.Key!);
                return Find(s.GroupLighting, group?.Id) is { } gl
                    ? new LookView(gl, false, group!.Name)
                    : new LookView(s.Lighting, false, AllFansName);
            default:
                return new LookView(s.Lighting, false, null);
        }
    }

    /// <summary>
    /// A target the panel can keep: "All fans", a group that still exists, or a fan key. A chosen fan or group stays chosen while its
    /// controller is briefly gone, so the next change never falls through to "All fans" (which would clear every look).
    /// </summary>
    public static bool IsAvailable(State s, LightTarget t) => t.Kind switch
    {
        LookSource.Group => s.Groups.Any(g => g.Id == t.Key),
        LookSource.Fan => FanKey.TryParse(t.Key, out _),
        _ => true,
    };

    /// <summary>What "Use the ... look" brings back for a target with its own look: the group's look or "All fans".</summary>
    public static string FollowName(State s, LightTarget t) =>
        t.Kind == LookSource.Fan && GroupOf(s, t.Key!) is { } g && Find(s.GroupLighting, g.Id) is not null ? g.Name : AllFansName;

    /// <summary>The panel's name for a fan: its controller's name as the Fans list shows it, and its port ("Riing Quad 2, port 3").</summary>
    /// <param name="controllerNames">One name per controller, in the state's order.</param>
    public static string FanName(State s, IReadOnlyList<string> controllerNames, string fanKey)
    {
        if (!FanKey.TryParse(fanKey, out var k)) return fanKey;
        var i = s.Controllers.ToList().FindIndex(c => c.Source == k.Source && c.Key == k.Device);
        return i >= 0 && i < controllerNames.Count ? $"{controllerNames[i]}, port {k.Index}" : $"Port {k.Index}";
    }
}
