using Gust.Core.Control;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Settings;

namespace Gust.Core.Tray;

/// <summary>One motherboard fan header as the window shows it.</summary>
/// <param name="Percent">The speed the board reports; null until read.</param>
/// <param name="GroupId">The group the fan is in; "case" when no group lists it.</param>
/// <param name="InPumpGroup">The fan's group is a pump group (70% minimum).</param>
/// <param name="Releasing">Handed back, not yet given to the board (<see cref="PortState.Releasing"/>); only turning it back on is offered.</param>
/// <param name="Gone">Its device is gone: the row shows "not found", with no switch and no group picker.</param>
/// <param name="NoFan">The service sees nothing on the header: never spun while left alone, or no tach while Gust drives it.</param>
public sealed record BoardFanRow(string FanKey, string Name, int? Rpm, int? Percent, bool CanControl, bool Controlled, bool OtherWriter,
    string GroupId, bool InPumpGroup, bool Releasing, bool Gone, bool NoFan = false);

/// <summary>One other fan app as the window lists it.</summary>
/// <param name="Warn">Show the "two apps will fight" text: the app is running and Gust writes a non-USB fan.</param>
public sealed record FanAppRow(string Id, string Name, bool Running, bool AutoClose, bool Warn);

/// <summary>Tray-side reads of the service's groups.</summary>
public static class StateView
{
    /// <summary>
    /// The groups the tray's global controls stand for, and the service's setMode / setAllManual change: every group that is not a
    /// pump group, except a graphics-card group with no present fan Gust controls (a port with <see cref="PortState.Controlled"/>, not
    /// <see cref="PortState.Releasing"/>);
    /// the default gpu group keeps its Auto default until a card is handed over. Case and custom groups always count, even while
    /// their controller is gone. Must match the service's rule (GustEngine.GlobalGroupFilterLocked).
    /// </summary>
    public static IReadOnlyList<GroupState> ControlGroups(State s)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.Groups.Where(g => g.Kind switch
        {
            GroupKind.Pump => false,
            GroupKind.Gpu => g.FanKeys.Any(k => IsControlled(s, k)),
            _ => true,
        }).ToList();
    }

    /// <summary>Whether Gust runs any of the group's fans. A group it only reads has no speed or mode of Gust's to show.</summary>
    public static bool RunsAny(State s, GroupState g)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(g);
        return g.FanKeys.Any(k => IsControlled(s, k));
    }

    /// <summary>A present port Gust runs at its group's speed: controlled and not being given back.</summary>
    private static bool IsControlled(State s, string fanKey) =>
        FanKey.TryParse(fanKey, out var key)
        && s.Controllers.Any(c => !c.Gone && c.Key == key.Device && c.Ports.Any(p => p.Port == key.Index && p.Controlled && !p.Releasing));

    /// <summary>The mode the control groups share; null when they disagree (or there are none).</summary>
    public static FanMode? OverallMode(State s)
    {
        var modes = ControlGroups(s).Select(g => g.Mode).Distinct().ToList();
        return modes.Count == 1 ? modes[0] : null;
    }

    /// <summary>The group of the controller's first port; "case" when it has no ports or that port is in no group.</summary>
    public static string GroupIdOf(State s, string controllerKey)
    {
        ArgumentNullException.ThrowIfNull(s);
        var controller = s.Controllers.FirstOrDefault(c => c.Key == controllerKey);
        if (controller is null || controller.Ports.Count == 0) return GustSettings.CaseId;
        var port = controller.Ports[0].Port;
        foreach (var g in s.Groups)
            foreach (var text in g.FanKeys)
                if (FanKey.TryParse(text, out var key) && key.Device == controllerKey && key.Index == port) return g.Id;
        return GustSettings.CaseId;
    }
    /// <summary>The fans of every motherboard device (<see cref="ControllerState.Source"/> "mb"): <see cref="ChipFans"/>.</summary>
    public static IReadOnlyList<BoardFanRow> BoardFans(State s) => ChipFans(s, FanSourceIds.Motherboard);

    /// <summary>
    /// The fans of every device of one fan-chip source ("mb" motherboard, "gpu" graphics card), in device then port order. A gone
    /// device keeps its rows, marked <see cref="BoardFanRow.Gone"/>, so a missing board or card says "not found" rather than vanishing.
    /// </summary>
    public static IReadOnlyList<BoardFanRow> ChipFans(State s, string sourceId)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(sourceId);
        var rows = new List<BoardFanRow>();
        foreach (var c in s.Controllers.Where(c => c.Source == sourceId))
            foreach (var p in c.Ports.OrderBy(p => p.Port))
            {
                var key = new FanKey(sourceId, c.Key, p.Port).ToString();
                var group = s.Groups.FirstOrDefault(g => g.FanKeys.Contains(key, StringComparer.Ordinal));
                rows.Add(new BoardFanRow(key, p.Name, p.Rpm, p.ReportedPercent, p.CanControl, p.Controlled, p.OtherWriter,
                    group?.Id ?? GustSettings.CaseId, group?.Kind == GroupKind.Pump, p.Releasing, c.Gone, p.NoFan));
            }
        return rows;
    }

    /// <summary>The row of one motherboard or graphics card fan; null when it is not listed.</summary>
    public static BoardFanRow? ChipFan(State s, string fanKey) =>
        FanKey.TryParse(fanKey, out var key) ? ChipFans(s, key.Source).FirstOrDefault(r => r.FanKey == fanKey) : null;

    /// <summary>
    /// The rows a fan-chip section shows, and how many it hides. A motherboard header with nothing on it that Gust neither controls nor
    /// is giving back is hidden unless <paramref name="showEmpty"/>: it is almost always an empty header. A controlled one stays (it
    /// could be a stopped fan). Graphics card fans are never hidden: a card stops its fans when it is cool.
    /// </summary>
    public static (IReadOnlyList<BoardFanRow> Rows, int Hidden) ShownChipFans(State s, string sourceId, bool showEmpty)
    {
        var all = ChipFans(s, sourceId);
        if (showEmpty || sourceId != FanSourceIds.Motherboard) return (all, 0);
        var shown = all.Where(r => !IsEmptyHeader(r)).ToList();
        return (shown, all.Count - shown.Count);
    }

    private static bool IsEmptyHeader(BoardFanRow r) => r.NoFan && !r.Controlled && !r.Releasing && !r.Gone;

    /// <summary>The running fan apps the banner names: only while Gust controls a motherboard or graphics card fan (<see cref="ShowFanAppWarning"/>).</summary>
    public static IReadOnlyList<string> FightingApps(State s) =>
        ShowFanAppWarning(s) ? [.. s.FanApps.Where(a => a.Running).Select(a => a.Name)] : [];

    /// <summary>
    /// The window asks before this move: the fan is named like a pump ("pump" anywhere in its name, any case), it is in a pump-kind group
    /// now, and <paramref name="groupId"/> is a group that is not pump-kind, so its lowest speed would drop from 70% to 30%.
    /// </summary>
    public static bool PumpLeavesPumpGroup(State s, string fanKey, string groupId)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (!FanKey.TryParse(fanKey, out var key)) return false;
        var text = key.ToString();
        var port = s.Controllers.Where(c => c.Key == key.Device).SelectMany(c => c.Ports).FirstOrDefault(p => p.Port == key.Index);
        if (port is null || !port.Name.Contains("pump", StringComparison.OrdinalIgnoreCase)) return false;
        var from = s.Groups.FirstOrDefault(g => g.FanKeys.Contains(text, StringComparer.Ordinal));
        var to = s.Groups.FirstOrDefault(g => g.Id == groupId);
        return from?.Kind == GroupKind.Pump && to is not null && to.Kind != GroupKind.Pump;
    }

    /// <summary>
    /// The other-fan-app banner shows while an app is running and Gust writes at least one non-USB fan (a present, controlled port of a
    /// device that is not a Thermaltake controller): only then can the two apps fight over a fan.
    /// </summary>
    public static bool ShowFanAppWarning(State s)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.FanApps.Any(a => a.Running)
            && s.Controllers.Any(c => c.Source != FanSourceIds.Thermaltake && !c.Gone && c.Ports.Any(p => p.Controlled));
    }

    /// <summary>
    /// The other fan apps the window lists, in the service's order: every app set to close on its own (running or not, board fan
    /// controlled or not), so that choice can always be turned off again; and every running app while it could fight Gust over a fan
    /// (<see cref="ShowFanAppWarning"/>), which is the only case with <see cref="FanAppRow.Warn"/>.
    /// </summary>
    public static IReadOnlyList<FanAppRow> FanAppRows(State s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var fight = ShowFanAppWarning(s);
        return [.. s.FanApps.Where(a => a.AutoClose || (a.Running && fight))
            .Select(a => new FanAppRow(a.Id, a.Name, a.Running, a.AutoClose, a.Running && fight))];
    }

    /// <summary>The fans in the group, without the ports that have nothing plugged in (<see cref="PortState.NoFan"/>).</summary>
    public static int SpinningFanCount(GroupState g, State s)
    {
        ArgumentNullException.ThrowIfNull(g);
        ArgumentNullException.ThrowIfNull(s);
        return g.FanKeys.Count(text => !(FanKey.TryParse(text, out var key)
            && s.Controllers.Where(c => c.Key == key.Device).SelectMany(c => c.Ports).FirstOrDefault(p => p.Port == key.Index) is { NoFan: true }));
    }

    /// <summary>
    /// The "All fans" slider's value: the manual speed the control groups share, or the highest of them with Mixed set when they differ.
    /// Null when there are no control groups.
    /// </summary>
    public static (int Percent, bool Mixed)? SharedManualSpeed(State s)
    {
        var speeds = ControlGroups(s).Select(g => g.ManualSpeed).Distinct().ToList();
        return speeds.Count == 0 ? null : (speeds.Max(), speeds.Count > 1);
    }
}
