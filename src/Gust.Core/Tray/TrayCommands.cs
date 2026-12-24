using Gust.Core.Cases;
using Gust.Core.Control;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Lighting;
using Gust.Core.Settings;

namespace Gust.Core.Tray;

/// <summary>
/// The commands one change in the tray sends, given the service's last <see cref="State"/>: nothing when
/// nothing changes (commands are sent only on change), and never an invalid command (a value outside the
/// service's rules throws, so a bug is loud instead of a silently refused line).
/// <para>
/// A manual speed while the mode is Auto, or while Max now is on, is preceded by a manual mode command
/// (<c>setMode Manual</c> for all fans, <c>setGroupMode Manual</c> for one group): the speed commands only
/// change the stored manual speeds, so without it the press would appear to do nothing. The global commands
/// (all fans, mode) cover every non-pump group except a graphics-card group with no controlled fan (<see cref="StateView.ControlGroups"/>).
/// </para>
/// </summary>
public static class TrayCommands
{
    private const int V = MessageCodec.ProtocolVersion;

    public static IReadOnlyList<object> AllManual(State current, int percent)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (SettingsValidator.ValidateSpeed(percent) is { } bad) throw new ArgumentOutOfRangeException(nameof(percent), percent, bad);
        var groups = GlobalGroups(current);
        if (!NeedsManualFirst(current) && groups.All(g => g.ManualSpeed == percent)) return [];
        return NeedsManualFirst(current) ? [new SetMode(V, FanMode.Manual), new SetAllManual(V, percent)] : [new SetAllManual(V, percent)];
    }

    /// <summary>Throws <see cref="ArgumentException"/> for an unknown group or a speed outside the group's floor-100.</summary>
    public static IReadOnlyList<object> GroupManual(State current, string groupId, int percent)
    {
        ArgumentNullException.ThrowIfNull(current);
        var g = Find(current, groupId);
        if (SettingsValidator.ValidateSpeed(percent, g.FloorPercent) is { } bad) throw new ArgumentException($"group {g.Id}: {bad}", nameof(percent));
        var manualFirst = g.Mode == FanMode.Auto || current.MaxNow;
        if (!manualFirst && g.ManualSpeed == percent) return [];
        return manualFirst
            ? [new SetGroupMode(V, g.Id, FanMode.Manual), new SetGroupManual(V, g.Id, percent)]
            : [new SetGroupManual(V, g.Id, percent)];
    }

    /// <summary>Picking a mode also ends Max now, so the current mode is sent again while Max now is on.</summary>
    public static IReadOnlyList<object> Mode(State current, FanMode mode)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        return GlobalGroups(current).All(g => g.Mode == mode) && !current.MaxNow ? [] : [new SetMode(V, mode)];
    }

    /// <summary>Picking a group's mode also ends Max now, so its current mode is sent again while Max now is on.</summary>
    public static IReadOnlyList<object> GroupMode(State current, string groupId, FanMode mode)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        var g = Find(current, groupId);
        return g.Mode == mode && !current.MaxNow ? [] : [new SetGroupMode(V, g.Id, mode)];
    }

    /// <summary>Throws <see cref="ArgumentException"/> for an unknown group or a curve the group's floor refuses.</summary>
    public static IReadOnlyList<object> GroupCurve(State current, string groupId, IReadOnlyList<CurvePoint> points)
    {
        ArgumentNullException.ThrowIfNull(current);
        var g = Find(current, groupId);
        if (SettingsValidator.ValidateCurve(points, g.FloorPercent) is { } bad) throw new ArgumentException($"group {g.Id}: {bad}", nameof(points));
        return g.Curve.SequenceEqual(points) ? [] : [new SetGroupCurve(V, g.Id, points.ToArray())];
    }

    public static IReadOnlyList<object> GroupInput(State current, string groupId, GroupInput input)
    {
        ArgumentNullException.ThrowIfNull(current);
        var g = Find(current, groupId);
        if (input is not (Fans.GroupInput.Cpu or Fans.GroupInput.Gpu or Fans.GroupInput.CpuGpuHotter))
            throw new ArgumentException("unknown input", nameof(input));
        return g.Input == input ? [] : [new SetGroupInput(V, g.Id, input)];
    }

    public static IReadOnlyList<object> MaxNowSwitch(State current, bool on)
    {
        ArgumentNullException.ThrowIfNull(current);
        return on == current.MaxNow ? [] : [new MaxNow(V, on)];
    }

    public static IReadOnlyList<object> Lighting(State current, LightingSettings lighting)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (SettingsValidator.ValidateLighting(lighting) is { } bad) throw new ArgumentException(bad, nameof(lighting));
        return current.Lighting == lighting ? [] : [new SetLighting(V, lighting)];
    }

    /// <summary>
    /// Sets the target's look: "All fans" (which clears every group and fan look), a group's own look, or a fan's own look.
    /// Nothing when the target already has that look as its own (for "All fans": when it is the look and nothing overrides it).
    /// </summary>
    public static IReadOnlyList<object> LightingFor(State current, LightTarget target, LightingSettings lighting)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(target);
        if (SettingsValidator.ValidateLighting(lighting) is { } bad) throw new ArgumentException(bad, nameof(lighting));
        var view = TrayLighting.View(current, target);
        switch (target.Kind)
        {
            case LookSource.Group:
                return view.Own && view.Look == lighting ? [] : [new SetGroupLighting(V, target.Key!, lighting)];
            case LookSource.Fan:
                return view.Own && view.Look == lighting ? [] : [new SetFanLighting(V, target.Key!, lighting)];
            default:
                var overridden = current.GroupLighting.Count > 0 || current.FanLighting.Count > 0;
                return current.Lighting == lighting && !overridden ? [] : [new SetLighting(V, lighting)];
        }
    }

    /// <summary>
    /// Changes one thing in each of several fans' looks: every fan keeps its other settings and gets its own look. Fans without lights
    /// are left out.
    /// </summary>
    public static IReadOnlyList<object> LightingForFans(State current, IReadOnlyCollection<string> fanKeys, Func<LightingSettings, LightingSettings> change)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(fanKeys);
        ArgumentNullException.ThrowIfNull(change);
        var lit = TrayLighting.LitFans(current).ToHashSet(StringComparer.Ordinal);
        return [.. fanKeys.Where(lit.Contains).SelectMany(k => LightingFor(current, LightTarget.Fan(k), change(TrayLighting.LookOf(current, k))))];
    }

    /// <summary>Drops the target's own look, so it follows its group (a fan) or "All fans" (a group) again. Nothing when it has none.</summary>
    public static IReadOnlyList<object> FollowLook(State current, LightTarget target)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(target);
        if (!TrayLighting.View(current, target).Own) return [];
        return target.Kind switch
        {
            LookSource.Group => [new SetGroupLighting(V, target.Key!, null)],
            LookSource.Fan => [new SetFanLighting(V, target.Key!, null)],
            _ => [],
        };
    }

    /// <summary>
    /// Hands a non-USB fan over to Gust (<paramref name="on"/>) or back to its hardware. Nothing when the fan is already in that state
    /// (a fan being given back counts as off).
    /// Throws <see cref="ArgumentException"/> for a USB (Thermaltake) fan, which Gust always controls, for a fan that is not listed,
    /// and for a fan whose speed cannot be set.
    /// </summary>
    public static IReadOnlyList<object> HandOver(State current, string fanKey, bool on)
    {
        ArgumentNullException.ThrowIfNull(current);
        var key = ParseKey(fanKey);
        if (key.Source == FanSourceIds.Thermaltake) throw new ArgumentException("Thermaltake fans are always controlled by Gust", nameof(fanKey));
        var port = current.Controllers.Where(c => c.Key == key.Device).SelectMany(c => c.Ports).FirstOrDefault(p => p.Port == key.Index)
            ?? throw new ArgumentException($"no fan {fanKey}", nameof(fanKey));
        if (!port.CanControl) throw new ArgumentException($"{port.Name} can't be controlled", nameof(fanKey));
        var isOn = port.Controlled && !port.Releasing; // a fan being given back is off already; turning it on cancels the release
        return isOn == on ? [] : [new SetHandedOver(V, key.ToString(), on)];
    }

    /// <summary>Moves a fan to another group. Nothing when it is already there; throws <see cref="ArgumentException"/> for an unknown group or a bad key.</summary>
    public static IReadOnlyList<object> MoveFan(State current, string fanKey, string groupId)
    {
        ArgumentNullException.ThrowIfNull(current);
        var key = ParseKey(fanKey).ToString();
        var g = Find(current, groupId);
        return g.FanKeys.Contains(key, StringComparer.Ordinal) ? [] : [new SetFanGroup(V, key, g.Id)];
    }

    /// <summary>Closes another fan app now (the user pressed the button). Throws <see cref="ArgumentException"/> for an empty id.</summary>
    public static IReadOnlyList<object> CloseFanApp(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) throw new ArgumentException("no app", nameof(appId));
        return [new Ipc.CloseFanApp(V, appId)];
    }

    /// <summary>Turns "always close it" on or off. Nothing when it is already so; throws <see cref="ArgumentException"/> for an app that is not listed.</summary>
    public static IReadOnlyList<object> FanAppAutoClose(State current, string appId, bool on)
    {
        ArgumentNullException.ThrowIfNull(current);
        var app = current.FanApps.FirstOrDefault(a => a.Id == appId) ?? throw new ArgumentException($"no app {appId}", nameof(appId));
        return app.AutoClose == on ? [] : [new SetFanAppAutoClose(V, app.Id, on)];
    }

    /// <summary>Picks the case (and radiator face, "" for none). Nothing when it is already so. Throws <see cref="ArgumentException"/> for a bad choice.</summary>
    public static IReadOnlyList<object> Case(State current, string caseId, string template, string radiator = "")
    {
        ArgumentNullException.ThrowIfNull(current);
        if (CaseSetupRules.WithCase(current.Case, caseId, template, radiator, out var error) is not { } next) throw new ArgumentException(error, nameof(caseId));
        return current.Case is { } c && c.CaseId == next.CaseId && c.Template == next.Template && c.Radiator == next.Radiator
            ? [] : [new SetCase(V, caseId, template, radiator)];
    }

    /// <summary>Radiator fans on one side or both. Nothing when it is already so. Throws <see cref="ArgumentException"/> without a radiator.</summary>
    public static IReadOnlyList<object> RadiatorSides(State current, bool both)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (CaseSetupRules.WithBothSides(current.Case, both, out var error) is null) throw new ArgumentException(error, nameof(both));
        return current.Case!.BothSides == both ? [] : [new SetRadiatorSides(V, both)];
    }

    /// <summary>
    /// "Use this model" (AI build): saves the described case, then places the unplaced fans in it. Nothing when it is already so.
    /// Throws <see cref="ArgumentException"/> for a model that is not valid.
    /// </summary>
    public static IReadOnlyList<object> UseDesign(State current, CaseDesign design)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (CaseSetupRules.WithDesign(current.Case, design, out var error) is not { } next) throw new ArgumentException(error, nameof(design));
        var same = current.Case?.Design is { } now && CaseDesignRules.Serialize(now) == CaseDesignRules.Serialize(design);
        return [.. same ? [] : new object[] { new SetCaseDesign(V, design) }, .. PlaceAll(current with { Case = next })];
    }

    /// <summary>
    /// Moves a described case's radiator to another face, for a model that put it in the wrong place. Fans behind the radiator go with
    /// it; the others keep their positions. Nothing when it is already there. Throws <see cref="ArgumentException"/> without a
    /// described radiator, or for a face with too few positions.
    /// </summary>
    public static IReadOnlyList<object> RadiatorFace(State current, string face)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (current.Case?.Design is not { Radiator: { } radiator } design) throw new ArgumentException("this case model has no radiator");
        if (radiator.Face == face) return [];
        if (CaseDesignRules.MoveRadiator(design, face) is not { } moved) throw new ArgumentException($"no room for the radiator on '{face}'", nameof(face));
        if (CaseSetupRules.WithDesign(current.Case, moved, out var error) is not { } next) throw new ArgumentException(error, nameof(face));
        var commands = new List<object> { new SetCaseDesign(V, moved) };
        var behind = radiator.Face + "-b";
        foreach (var (fan, slot) in current.Case.Slots.Where(p => p.Value.StartsWith(behind, StringComparison.Ordinal)))
        {
            var target = face + "-b" + slot[behind.Length..];
            if (CaseSetupRules.WithSlot(next, fan, target, out _) is not { } placed) continue;
            next = placed;
            commands.Add(new SetFanSlot(V, fan, target));
        }
        return [.. commands, .. PlaceAll(current with { Case = next })];
    }

    /// <summary>
    /// "Place fans for me": puts every unplaced case fan into the empty slots, radiator slots first (front, then back), in the list's order (USB controller
    /// fans first, then motherboard fans). Graphics card fans and headers named for the CPU or a pump are left out: they do not sit in case slots.
    /// Nothing without a chosen case.
    /// </summary>
    public static IReadOnlyList<object> PlaceAll(State current)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (current.Case is not { } setup) return [];
        var commands = new List<object>();
        // A radiator certainly has fans on it, so its slots fill first (the sort keeps the order otherwise).
        var free = new Queue<string>(CaseSetupRules.SlotsOf(setup).OrderBy(x => x.OnRadiator ? x.Behind ? 1 : 0 : 2).Select(x => x.Id)
            .Where(id => !setup.Slots.ContainsValue(id)));
        var fans = CaseFans.List(current)
            .Where(f => f.Slot is null && IsCaseFan(f))
            .OrderBy(f => f.Key.StartsWith(FanSourceIds.Thermaltake + "|", StringComparison.Ordinal) ? 0 : 1);
        foreach (var fan in fans)
        {
            if (free.Count == 0) break;
            var slot = free.Dequeue();
            if (CaseSetupRules.WithSlot(setup, fan.Key, slot, out _) is not { } next) break;
            setup = next;
            commands.Add(new SetFanSlot(V, fan.Key, slot));
        }
        return commands;
    }

    /// <summary>A fan that sits in a case slot: a Thermaltake fan, or a motherboard header not named for the CPU or a pump.</summary>
    public static bool IsCaseFan(CaseFan f) =>
        f.Key.StartsWith(FanSourceIds.Thermaltake + "|", StringComparison.Ordinal)
        || (f.Key.StartsWith(FanSourceIds.Motherboard + "|", StringComparison.Ordinal)
            && !PumpGuess.NamedLikePump(f.Name) && !f.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase));

    /// <summary>Puts a fan in a slot ("" takes it out). Nothing when it is already there. Throws <see cref="ArgumentException"/> when no case is chosen, the slot is not in it, or the key is bad.</summary>
    public static IReadOnlyList<object> PlaceFan(State current, string fanKey, string slot)
    {
        ArgumentNullException.ThrowIfNull(current);
        var key = ParseKey(fanKey).ToString();
        if (CaseSetupRules.WithSlot(current.Case, key, slot ?? "", out var error) is null) throw new ArgumentException(error, nameof(slot));
        var now = current.Case!.Slots.GetValueOrDefault(key, "");
        return now == (slot ?? "") ? [] : [new SetFanSlot(V, key, slot ?? "")];
    }

    /// <summary>
    /// The wizard's "control them all with safe curves": hands over every motherboard and graphics card fan that can be controlled
    /// and is not handed over yet, after putting the ticked pump headers in the pump group. Pump groups stay Manual 100% (their default);
    /// the rest follow their group's default curve.
    /// </summary>
    /// <summary>
    /// "Give them back": every motherboard header Gust drives with nothing on it goes back to the board (an older setup handed them
    /// over). The board runs them as before Gust; nothing here writes a speed.
    /// </summary>
    public static IReadOnlyList<object> GiveBackEmpty(State current)
    {
        ArgumentNullException.ThrowIfNull(current);
        return [.. StateView.BoardFans(current).Where(r => r.NoFan && r.Controlled && !r.Releasing && !r.Gone).Select(r => (object)new SetHandedOver(V, r.FanKey, false))];
    }

    /// <summary>
    /// The setup's Pumps step is confirmed: every ticked header goes in the Pump group (70% floor), the ones Gust ticked by itself
    /// too, or they would later run as case fans. Nothing for a header already in a pump group (which may be the user's own) or no longer
    /// there; nothing is handed over.
    /// </summary>
    public static IReadOnlyList<object> ConfirmPumps(State current, IReadOnlyCollection<string> pumpKeys) =>
        [.. pumpKeys.Where(key => StateView.ChipFan(current, key) is { Gone: false }).SelectMany(key => SetPump(current, key, pump: true))];

    /// <summary>One header ticked or unticked as a pump: into the Pump group, or out of its pump group to Case fans. Nothing when it is right already.</summary>
    /// <param name="alreadyMoved">The setup moved this header before: <paramref name="current"/> may not show it yet, so the move is always sent.</param>
    public static IReadOnlyList<object> SetPump(State current, string fanKey, bool pump, bool alreadyMoved = false)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (alreadyMoved) return [new SetFanGroup(V, ParseKey(fanKey).ToString(), pump ? GustSettings.PumpId : GustSettings.CaseId)];
        var inPump = current.Groups.Any(g => g.Kind == GroupKind.Pump && g.FanKeys.Contains(fanKey, StringComparer.Ordinal));
        return pump == inPump ? [] : MoveFan(current, fanKey, pump ? GustSettings.PumpId : GustSettings.CaseId);
    }

    /// <summary>
    /// The setup's "Control them all": the ticked pumps go in the Pump group, then every header and graphics card fan that has a fan on
    /// it is handed over, except one named like a pump that was not ticked.
    /// </summary>
    public static IReadOnlyList<object> HandOverAll(State current, IReadOnlyCollection<string> pumpKeys)
    {
        ArgumentNullException.ThrowIfNull(current);
        var commands = new List<object>(ConfirmPumps(current, pumpKeys));
        foreach (var source in new[] { FanSourceIds.Motherboard, FanSourceIds.GraphicsCard })
            foreach (var row in StateView.ChipFans(current, source))
            {
                // A header named like a pump that the user did not tick stays with the hardware: Gust never runs a doubtful header as a case fan.
                if (PumpGuess.NamedLikePump(row.Name) && !pumpKeys.Contains(row.FanKey)) continue;
                // An empty header (nothing has ever spun on it) is not handed over: a fan at 100% with 0 rpm only misleads.
                if (row.NoFan) continue;
                if (row.CanControl && !row.Gone && !(row.Controlled && !row.Releasing)) commands.Add(new SetHandedOver(V, row.FanKey, true));
            }
        return commands;
    }

    private static FanKey ParseKey(string fanKey) =>
        FanKey.TryParse(fanKey, out var key) ? key : throw new ArgumentException($"bad fan key {fanKey}", nameof(fanKey));

    /// <summary>The groups the global commands change (<see cref="StateView.ControlGroups"/>): never a pump group, nor a graphics-card group without controlled fans.</summary>
    private static IReadOnlyList<GroupState> GlobalGroups(State current) => StateView.ControlGroups(current);

    private static bool NeedsManualFirst(State current) => current.MaxNow || GlobalGroups(current).Any(g => g.Mode == FanMode.Auto);

    private static GroupState Find(State current, string groupId) =>
        current.Groups.FirstOrDefault(g => g.Id == groupId) ?? throw new ArgumentException($"no group {groupId}", nameof(groupId));
}
