using Gust.Core.Devices.Board;
using Gust.Core.Logging;
using LibreHardwareMonitor.Hardware;

namespace Gust.Sensors;

/// <summary>
/// The one LibreHardwareMonitor <see cref="Computer"/> of the service, shared by the temperature source, the
/// motherboard fan chips and the graphics card fan chips. Motherboard calls and the hardware list hold <see cref="Gate"/>;
/// graphics card calls, the card list and the GPU retoggle (which changes the hardware list) hold <see cref="GpuGate"/>. The board
/// chip list is built once at open, so the board side never walks the hardware list after that. Lock order: Gate, then GpuGate.
/// <para>
/// Closing the Computer after a board control was written sets that control to the library's own value (seen as
/// 40%, docs/hardware-notes.md). So <see cref="Dispose"/> closes only when no board control was ever written;
/// otherwise it leaves the library open, the controls stay at their last speed (100% after the final fail-safe)
/// and the process ends. Nothing else ever closes it.
/// </para>
/// </summary>
public sealed class LhmHub : IDisposable
{
    private readonly FileLog? _log;
    private readonly bool _opened;
    private bool _ready;
    private bool _written;
    private bool _disposed; // written under Gate
    private bool _closed; // written under Gate, just before Computer.Close()
    private IReadOnlyList<IBoardChip>? _chips; // built once, under Gate
    private readonly Dictionary<string, LhmBoardChip> _gpuChips = new(StringComparer.Ordinal); // under GpuGate, one per card identifier

    private LhmHub(FileLog? log, object gate, object gpuGate, Computer computer, bool opened)
    {
        _log = log;
        Gate = gate;
        GpuGate = gpuGate;
        Computer = computer;
        _opened = opened;
    }

    /// <summary>Held by motherboard chip calls and by reads of the hardware list.</summary>
    public object Gate { get; }

    /// <summary>Held by graphics card chip calls and the GPU parts' updates. Taken after <see cref="Gate"/> when both are needed.</summary>
    public object GpuGate { get; }

    /// <summary>True once <see cref="Open"/> has run, even if opening failed.</summary>
    public bool Ready => Volatile.Read(ref _ready);

    /// <summary>True when the library opened; false when <see cref="Computer.Open"/> threw.</summary>
    public bool Opened => _opened;

    public Computer Computer { get; }

    /// <summary>True once <see cref="Dispose"/> has run. Read it under <see cref="Gate"/> to rely on it.</summary>
    public bool IsDisposed => Volatile.Read(ref _disposed);

    /// <summary>True once <see cref="Dispose"/> closed the library (only when nothing was written). Read it under <see cref="Gate"/>.</summary>
    public bool IsClosed => Volatile.Read(ref _closed);

    /// <summary>
    /// Opens the library (CPU, GPU, motherboard). Drives are turned on later, off the hub's path, by the temperature source's drive
    /// thread; the USB-controller part (AIO coolers, which other apps drive) is never turned on. A failure is logged and the hub stays usable, with no parts and no
    /// board chips. Does not take <paramref name="gate"/>: nobody else can reach this Computer before Open returns,
    /// and holding the gate here would hold back the engine's start (MotherboardSource takes it to enumerate).
    /// </summary>
    public static LhmHub Open(FileLog? log, object gate, object gpuGate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(gpuGate);
        var computer = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMotherboardEnabled = true };
        var opened = false;
        try
        {
            computer.Open();
            opened = true;
        }
        catch (Exception e)
        {
            log?.Error($"temperature library failed to open: {e.GetType().Name}: {e.Message}");
        }
        var hub = new LhmHub(log, gate, gpuGate, computer, opened);
        Volatile.Write(ref hub._ready, true);
        // Built now, before anyone else can reach the hub: the board side never walks the hardware list again, so the GPU
        // retoggle (which changes that list) needs only GpuGate, and a card driver hanging in it never holds back a board fan.
        hub.BoardChips();
        return hub;
    }

    /// <summary>
    /// One <see cref="LhmBoardChip"/> per motherboard sub-hardware (the fan chip) that has Fan sensors. Empty until
    /// ready, when opening failed, and after <see cref="Dispose"/>. Built once, then cached. The caller holds
    /// <see cref="Gate"/> (taken here again, which is harmless).
    /// </summary>
    public IReadOnlyList<IBoardChip> BoardChips()
    {
        lock (Gate)
        {
            if (!Ready || !_opened || _disposed) return [];
            if (_chips is { } cached) return cached;
            var chips = new List<IBoardChip>();
            foreach (var hardware in Computer.Hardware)
            {
                if (hardware.HardwareType != HardwareType.Motherboard) continue;
                foreach (var sub in hardware.SubHardware)
                {
                    try
                    {
                        sub.Update(); // fan sensors are listed after the first update
                        if (sub.Sensors.Any(s => s.SensorType == SensorType.Fan)) chips.Add(LhmBoardChip.ForBoard(this, sub));
                    }
                    catch (Exception e)
                    {
                        // Kept anyway (the list is built once): its later refreshes fail or succeed, and
                        // BoardController handles both.
                        _log?.Once("lhm-board-chips", $"reading a motherboard part failed: {e.GetType().Name}: {e.Message}");
                        chips.Add(LhmBoardChip.ForBoard(this, sub));
                    }
                }
            }
            _chips = chips;
            return chips;
        }
    }

    /// <summary>
    /// One chip per NVIDIA or AMD graphics card the library lists, under <see cref="GpuGate"/> (the caller holds it; taken here
    /// again). Rebuilt from the hardware list on every call, but a card keeps its chip object (by identifier), and that chip looks
    /// its hardware up on every call: the GPU retoggle replaces the hardware objects, and a chip must never call into a replaced
    /// one. A card with no fan sensors is listed and then left out by the source (no headers). Empty until ready, when opening
    /// failed, and after <see cref="Dispose"/>.
    /// </summary>
    public IReadOnlyList<IBoardChip> GpuChips()
    {
        lock (GpuGate)
        {
            if (!Ready || !_opened || _disposed) return [];
            var chips = new List<IBoardChip>();
            foreach (var hardware in Computer.Hardware)
            {
                if (hardware.HardwareType is not (HardwareType.GpuNvidia or HardwareType.GpuAmd)) continue;
                var id = hardware.Identifier.ToString();
                if (!_gpuChips.TryGetValue(id, out var chip))
                    _gpuChips[id] = chip = LhmBoardChip.ForCard(this, id, hardware.Name);
                chips.Add(chip);
            }
            return chips;
        }
    }

    /// <summary>
    /// The graphics card with this identifier, as the library lists it now. The caller holds <see cref="GpuGate"/>, which keeps
    /// the hardware list from changing (the retoggle holds both gates).
    /// </summary>
    internal IHardware FindCard(string id) =>
        Computer.Hardware.FirstOrDefault(h => h.Identifier.ToString() == id)
        ?? throw new InvalidOperationException($"Graphics card {id} is not listed by the sensor library.");

    /// <summary>
    /// Records that a board or graphics card control is about to be written, so <see cref="Dispose"/> never closes. Called before the
    /// write: a write that throws still counts as written.
    /// </summary>
    public void MarkWritten() => Volatile.Write(ref _written, true);

    /// <summary>
    /// Throws <see cref="ObjectDisposedException"/> once the library is closed. The caller holds its chip's gate (Gate or GpuGate;
    /// Dispose holds both while it closes).
    /// A library left open after Dispose still allows chip calls: the final fail-safe's queued Urgent 100% must still
    /// land on a normal stop, and a sealed BoardController lets nothing else through.
    /// </summary>
    internal void ThrowIfClosed()
    {
        if (_closed) throw new ObjectDisposedException(nameof(LhmHub), "The sensor library is closed.");
    }

    /// <summary>How long <see cref="Dispose"/> waits for a graphics card call to finish before leaving the library open.</summary>
    private static readonly TimeSpan GpuWaitOnDispose = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Takes the gate (a board call already running finishes first) and, for at most 2 s, the GPU gate; then decides. Closes the
    /// library only if no control was ever written and no card call is stuck; after that every chip call is refused. Otherwise
    /// leaves it open, and the controls keep their last speed. Either way the chip lists are empty from now on.
    /// </summary>
    public void Dispose()
    {
        bool close;
        bool cardBusy;
        lock (Gate)
        {
            // A graphics card call holds only GpuGate: wait for it so none runs against a closed library. A card call stuck in its
            // driver (a hang) must not stall stopping: then the library is left open, which is always safe.
            var gpu = Monitor.TryEnter(GpuGate, GpuWaitOnDispose);
            try
            {
                if (_disposed) return;
                Volatile.Write(ref _disposed, true);
                cardBusy = !gpu;
                close = gpu && !Volatile.Read(ref _written);
                if (close)
                {
                    Volatile.Write(ref _closed, true);
                    try { Computer.Close(); }
                    catch (Exception) { /* closing is best effort */ }
                }
            }
            finally
            {
                if (gpu) Monitor.Exit(GpuGate);
            }
        }
        if (cardBusy) { _log?.Info("Left the sensor library open: a graphics card call did not finish"); return; }
        if (!close) _log?.Info("Left the sensor library open: motherboard and graphics card fans keep their last speed (100%)");
    }
}
