using Gust.Core.Devices.Board;
using LibreHardwareMonitor.Hardware;

namespace Gust.Sensors;

/// <summary>
/// One fan chip: a motherboard fan chip (an LHM SuperIO sub-hardware, e.g. NCT6687D <c>/lpc/nct6687d/0</c>), or a graphics
/// card (<c>/gpu-nvidia/0</c>). A fan is a Fan sensor; its control is the Control sensor with the same index (<c>/fan/N</c>
/// pairs with <c>/control/N</c>).
/// <para>
/// Callers (<see cref="BoardController"/>, the chip's source) already hold the chip's gate: the hub's Gate for a board chip,
/// its GpuGate for a card. Each call takes it again (re-entrant, so harmless) so the "hub not closed" check and the chip call
/// are always under it. A card chip looks its hardware up on every call (<see cref="LhmHub.FindCard"/>), because the GPU
/// retoggle replaces the library's GPU objects.
/// Every member throws <see cref="ObjectDisposedException"/> once the hub has closed the library (a hub disposed but
/// left open still allows calls, so the final fail-safe's 100% lands), and touches only this chip, never the whole
/// Computer. Every write calls <see cref="LhmHub.MarkWritten"/> first.
/// </para>
/// </summary>
internal sealed class LhmBoardChip : IBoardChip
{
    private readonly LhmHub _hub;
    private readonly object _gate;
    private readonly Func<IHardware> _hardware; // called under _gate

    private LhmBoardChip(LhmHub hub, object gate, string id, string name, Func<IHardware> hardware)
    {
        _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        Id = id;
        Name = name;
    }

    /// <summary>A motherboard fan chip: the hub's Gate, and its fixed sub-hardware.</summary>
    public static LhmBoardChip ForBoard(LhmHub hub, IHardware sub)
    {
        ArgumentNullException.ThrowIfNull(hub);
        ArgumentNullException.ThrowIfNull(sub);
        return new LhmBoardChip(hub, hub.Gate, sub.Identifier.ToString(), sub.Name, () => sub);
    }

    /// <summary>A graphics card: the hub's GpuGate, and its hardware looked up by identifier on every call.</summary>
    public static LhmBoardChip ForCard(LhmHub hub, string id, string name)
    {
        ArgumentNullException.ThrowIfNull(hub);
        return new LhmBoardChip(hub, hub.GpuGate, id, name, () => hub.FindCard(id));
    }

    public string Id { get; }

    public string Name { get; }

    public IReadOnlyList<BoardHeader> Refresh()
    {
        lock (_gate)
        {
            _hub.ThrowIfClosed();
            var hardware = _hardware();
            hardware.Update();
            var sensors = hardware.Sensors;
            var headers = new List<BoardHeader>();
            foreach (var fan in sensors.Where(s => s.SensorType == SensorType.Fan).OrderBy(s => s.Index))
            {
                var control = ControlSensor(sensors, fan.Index);
                var rpm = Finite(fan.Value) is { } r ? (int?)(int)Math.Round(r) : null;
                if (control?.Control is { } c)
                {
                    var percent = Finite(control.Value) is { } p ? (int?)(int)Math.Round(p) : null;
                    headers.Add(new BoardHeader(fan.Index, fan.Name, rpm, true, percent, (int)Math.Ceiling(c.MinSoftwareValue)));
                }
                else
                {
                    headers.Add(new BoardHeader(fan.Index, fan.Name, rpm, false, null, 0));
                }
            }
            return headers;
        }
    }

    public void SetSoftware(int index, int percent)
    {
        lock (_gate)
        {
            _hub.ThrowIfClosed();
            var control = FindControl(index);
            _hub.MarkWritten(); // before the write: a write that throws still counts
            control.SetSoftware(percent);
        }
    }

    public void SetDefault(int index)
    {
        lock (_gate)
        {
            _hub.ThrowIfClosed();
            var control = FindControl(index);
            _hub.MarkWritten(); // before the write: a write that throws still counts
            control.SetDefault();
        }
    }

    private IControl FindControl(int index) =>
        ControlSensor(_hardware().Sensors, index)?.Control
        ?? throw new InvalidOperationException($"{Id} has no control with index {index}.");

    private static ISensor? ControlSensor(ISensor[] sensors, int index) =>
        sensors.FirstOrDefault(s => s.SensorType == SensorType.Control && s.Index == index && s.Control is not null);

    private static double? Finite(float? value) => value is { } f && float.IsFinite(f) ? f : null;
}
