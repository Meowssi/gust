using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Lighting;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Fakes;

/// <summary>
/// A valid <see cref="State"/> to start from: every group Manual 70% (pump 100%), default curves and lighting,
/// no controllers, no alarms.
/// </summary>
public static class TestStates
{
    public static State Basic() => new(
        MessageCodec.ProtocolVersion, 54.4, 47.2, PawnIoMissing: false, BoardFansAvailable: true, [],
        [],
        [
            Group("case", "Case fans", GroupKind.Case, FanMode.Manual, 70),
            Group("pump", "Pump", GroupKind.Pump, FanMode.Manual, 100),
            Group("gpu", "Graphics card", GroupKind.Gpu, FanMode.Manual, 70),
        ],
        MaxNow: false, LightingSettings.Default, [], [], [], Case: null, [], []);

    public static GroupState Group(string id, string name, GroupKind kind, FanMode mode, int manualSpeed, params string[] fanKeys) =>
        new(id, name, kind, mode, manualSpeed,
            kind == GroupKind.Pump ? [new CurvePoint(50, 70), new CurvePoint(80, 100)] : FanCurve.Default,
            GroupInput.CpuGpuHotter, FanFloors.For(kind), manualSpeed, InputMissing: false, fanKeys);

    /// <summary>
    /// The state with a controller port for every group fan key that has none yet (device key = controller key), each
    /// Controlled unless <paramref name="leftAlone"/> names its key: the groups' fans are then present and controlled.
    /// </summary>
    public static State Wire(State s, params string[] leftAlone)
    {
        var controllers = s.Controllers.ToList();
        foreach (var text in s.Groups.SelectMany(g => g.FanKeys))
        {
            if (!FanKey.TryParse(text, out var k)) continue;
            var port = Port(k.Index, 1500) with { Controlled = !leftAlone.Contains(text) };
            var i = controllers.FindIndex(c => c.Key == k.Device);
            if (i < 0) controllers.Add(Controller(k.Device, port));
            else if (controllers[i].Ports.All(p => p.Port != k.Index)) controllers[i] = controllers[i] with { Ports = [.. controllers[i].Ports, port] };
        }
        return s with { Controllers = controllers };
    }

    /// <summary>The state with <paramref name="g"/> added, its fans present and controlled.</summary>
    public static State AddGroup(State s, GroupState g) => Wire(s with { Groups = [.. s.Groups, g] });

    /// <summary>The state with group <paramref name="id"/> changed.</summary>
    public static State WithGroup(State s, string id, Func<GroupState, GroupState> change) =>
        s with { Groups = [.. s.Groups.Select(g => g.Id == id ? change(g) : g)] };

    /// <summary>The state with every non-pump group in <paramref name="mode"/>.</summary>
    public static State WithMode(State s, FanMode mode) =>
        s with { Groups = [.. s.Groups.Select(g => g.Kind == GroupKind.Pump ? g : g with { Mode = mode })] };

    /// <summary>The state once the service has taken <paramref name="choice"/>: every group holds what the choice sends.</summary>
    public static State WithSpeed(State s, SpeedChoice choice)
    {
        foreach (var command in TrayCommands.Speed(s, choice))
            s = command switch
            {
                SetGroupCurve c => WithGroup(s, c.GroupId, g => g with { Curve = c.Points }),
                SetGroupInput c => WithGroup(s, c.GroupId, g => g with { Input = c.Input }),
                SetGroupManual c => WithGroup(s, c.GroupId, g => g with { ManualSpeed = c.Percent }),
                SetGroupMode c => WithGroup(s, c.GroupId, g => g with { Mode = c.Mode }),
                MaxNow c => s with { MaxNow = c.On },
                _ => throw new InvalidOperationException($"unexpected {command}"),
            };
        return s;
    }

    public static ControllerState Controller(string key, params PortState[] ports) =>
        new(key, 0x2260, ControllerFamily.RiingQuad, Tested: true, Gone: false, Stuck: false, ports, FanSourceIds.Thermaltake);

    public static PortState Port(int port, int? rpm, bool noFan = false) =>
        new(port, rpm, rpm is null ? null : 70, 70, noFan, Stalled: false, Controlled: true, $"Port {port}", CanControl: true, OtherWriter: false, Releasing: false);
}
