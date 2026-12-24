using Gust.Core.Logging;
using Gust.Core.Sensors;
using Gust.Core.Time;
using LibreHardwareMonitor.Hardware;

namespace Gust.Sensors;

/// <summary>
/// Temperatures from LibreHardwareMonitor (CPU, GPU, motherboard and drives), with NVML as the GPU fallback. CPU package and GPU core
/// drive control; every temperature is also returned as a <see cref="TemperatureReading"/> for the history and the log (spec §8).
/// Drives are turned on and updated by a thread of their own (<see cref="DriveLoop"/>): the library's drive part is added to the open
/// Computer there (its drive search runs outside the library's list lock and outside both gates), so a drive that hangs, at the search
/// or at a later query, never delays the hub, a fan request or the control temperatures. The probe's own-hub source turns drives on and
/// reads them inline instead.
/// The LHM <see cref="Computer"/> belongs to an <see cref="LhmHub"/>. The parts fan chips can touch hold that chip's
/// gate: the <c>Computer.Hardware</c> snapshot and the Motherboard part (update and sensor reads) hold the hub's
/// <c>Gate</c>; the GPU parts (update and reads) and the GPU retoggle hold its <c>GpuGate</c>.
/// The CPU update and NVML run outside both, so a slow CPU read never holds back a fan request, and a slow card
/// never holds back a board fan request.
/// <see cref="Dispose"/> disposes NVML only and never closes the Computer, unless this source opened its
/// own hub (the probe's constructor), which it then disposes. <see cref="Read"/> never throws: a missing or
/// non-finite value is null.
/// </summary>
public sealed class LhmTemperatureSource : ITemperatureSource
{
    // Sensor names; if this PC shows different ones, the live run's names go here and in docs/hardware-notes.md.
    private const string IntelCpuSensor = "CPU Package";
    private const string AmdCpuSensor = "Core (Tctl/Tdie)";
    private const string GpuSensor = "GPU Core";

    /// <summary>LHM lists hardware only when opened, so a missing GPU's part is reopened this often (spec §7).</summary>
    private static readonly TimeSpan GpuRetry = TimeSpan.FromSeconds(30);

    private readonly IClock _clock;
    private readonly FileLog? _log;
    /// <summary>This source's own state (NVML, retry times, disposed); the sensor thread is its only user.</summary>
    private readonly object _lock = new();
    private readonly LhmHub _hub;
    private readonly bool _ownsHub;
    private readonly Computer _computer;
    private readonly bool _gpuRequired;
    private readonly bool _pawnIoMissing;
    private readonly bool _opened;
    private NvmlGpu? _nvml;
    /// <summary>Null only while the clock has not yet read: the 30 s count starts at the first good clock read.</summary>
    private TimeSpan? _lastGpuToggle;
    /// <summary>Null until NVML has been tried with a good clock read.</summary>
    private TimeSpan? _lastNvmlTry;
    private const int NvmlMissesToReopen = 3;
    private int _nvmlMisses; // failed reads in a row
    private bool _disposed;

    /// <summary>The drive parts, listed once when drives are turned on. Only the drive thread (or the probe's constructor) uses them; no fan chip touches them.</summary>
    private IHardware[] _drives = [];
    /// <summary>Each drive's last readings, so a drive whose update fails keeps its columns (with no value) instead of dropping out.</summary>
    private readonly Dictionary<IHardware, List<(ReadingPart, TemperatureReading)>> _lastDrive = [];
    /// <summary>The drive thread's latest readings and when they were read (null: never). Swapped whole, never changed.</summary>
    private volatile DriveRead? _driveRead;
    private readonly ManualResetEventSlim _driveStop = new();
    private readonly Thread? _driveThread;
    private static readonly TimeSpan DriveEvery = TimeSpan.FromSeconds(10);
    private const int EnableRetryRounds = 6;
    /// <summary>Per-core CPU readings wait this long for the drives' first read, so the drives get graph columns first.</summary>
    private static readonly TimeSpan DriveHeadStart = TimeSpan.FromSeconds(30);
    /// <summary>When this source was made; null when the clock failed then.</summary>
    private readonly TimeSpan? _madeAt;
    /// <summary>Each part's last readings, by identifier, so a part whose update fails (or that vanishes for a moment, as in the GPU retoggle) keeps its columns, with no value.</summary>
    private readonly Dictionary<string, List<(ReadingPart, TemperatureReading)>> _lastPart = new(StringComparer.Ordinal);
    /// <summary>Older drive readings than this are shown as no reading (the drive thread is stuck).</summary>
    private static readonly TimeSpan DriveStale = TimeSpan.FromSeconds(30);

    private sealed record DriveRead(TimeSpan? At, IReadOnlyList<(ReadingPart Part, TemperatureReading Reading)> Readings);

    /// <summary>The service's constructor: reads through the shared hub, which the caller owns and disposes.</summary>
    public LhmTemperatureSource(IClock clock, FileLog? log, LhmHub hub)
        : this(clock, log, hub, ownsHub: false)
    {
    }

    /// <summary>
    /// Opens a hub of its own and disposes it with this source (used by the probe's read-only <c>temps</c>).
    /// Nothing writes a board control through it, so disposing closes the library, as in v1. Probe only
    /// (internal, visible to Gust.Probe): the service must share its hub with the board chips.
    /// </summary>
    internal LhmTemperatureSource(IClock clock, FileLog? log)
        : this(clock, log, LhmHub.Open(log, new object(), new object()), ownsHub: true)
    {
    }

    private LhmTemperatureSource(IClock clock, FileLog? log, LhmHub hub, bool ownsHub)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(hub);
        _clock = clock;
        _log = log;
        _hub = hub;
        _ownsHub = ownsHub;
        _computer = hub.Computer;
        _opened = hub.Opened;
        _gpuRequired = GpuPresence.IsDiscreteGpuPresent();
        _pawnIoMissing = !PawnIoCheck.IsInstalled();
        _lastGpuToggle = TryNow();
        _madeAt = _lastGpuToggle;
        if (!_opened) return;
        if (ownsHub) EnableDrives();
        else
        {
            _driveThread = new Thread(DriveLoop) { IsBackground = true, Name = "Gust drive temperatures", Priority = ThreadPriority.BelowNormal };
            _driveThread.Start();
        }
    }

    /// <summary>
    /// Adds the library's drive part to the open Computer and lists the drives. The library builds the part (the slow drive search) before
    /// it takes its own list lock, so the sensor thread's hardware list and card lookups never wait on it; no gate is held.
    /// </summary>
    private void EnableDrives()
    {
        try
        {
            _computer.IsStorageEnabled = true;
            _drives = [.. _computer.Hardware.Where(h => h.HardwareType == HardwareType.Storage)];
        }
        catch (Exception e) { _log?.Once("drives", $"turning on drive temperatures failed, none will be shown: {e.GetType().Name}: {e.Message}"); }
    }

    /// <summary>Turns drives on, then updates them every 10 s until disposed. Never throws: a failure is logged once and the next round tries again.</summary>
    private void DriveLoop()
    {
        if (_driveStop.IsSet || _hub.IsDisposed) return;
        var rounds = 0;
        do
        {
            try
            {
                // Turned on in the first round, and tried again every 6th round (60 s) while it has found nothing.
                if (_drives.Length == 0 && rounds++ % EnableRetryRounds == 0) EnableDrives();
                var readings = ReadDrives(out var allRead);
                _driveRead = new DriveRead(TryNow(), readings);
                if (allRead) _log?.ClearOnce("drive-read"); // a drive failing every round is logged once, not every 10 s
            }
            catch (Exception e)
            {
                _log?.Once("drive-read", $"drive temperature read failed: {e.GetType().Name}: {e.Message}");
            }
        }
        while (!_driveStop.Wait(DriveEvery));
    }

    private List<(ReadingPart, TemperatureReading)> ReadDrives(out bool allRead)
    {
        allRead = true;
        var readings = new List<(ReadingPart, TemperatureReading)>();
        foreach (var drive in _drives)
        {
            if (_driveStop.IsSet || _hub.IsDisposed) break;
            try
            {
                UpdateTree(drive);
                var own = new List<(ReadingPart, TemperatureReading)>();
                AddReadings(drive, ReadingPart.Drive, own);
                _lastDrive[drive] = own;
                readings.AddRange(own);
            }
            catch (Exception e)
            {
                allRead = false;
                _log?.Once("drive-read", $"drive temperature read failed: {e.GetType().Name}: {e.Message}");
                if (_lastDrive.TryGetValue(drive, out var last)) readings.AddRange(Emptied(last));
            }
        }
        return readings;
    }

    /// <summary>The drive thread's readings, or the same keys with no value once they are older than <see cref="DriveStale"/>.</summary>
    private IEnumerable<(ReadingPart, TemperatureReading)> DriveReadings()
    {
        if (_driveThread is null) return _drives.Length > 0 ? ReadDrives(out _) : [];
        if (_driveRead is not { } read) return [];
        var fresh = read.At is { } at && TryNow() is { } now && now - at <= DriveStale;
        return fresh ? read.Readings : read.Readings.Select(x => (x.Part, x.Reading with { C = null }));
    }

    public TemperatureSnapshot Read()
    {
        lock (_lock)
        {
            if (_disposed || _hub.IsDisposed) return Unreadable();
            try
            {
                var snapshot = ReadLocked();
                _log?.ClearOnce("read-failed");
                return snapshot;
            }
            catch (Exception e)
            {
                // Last line: an unreadable temperature is null, never an exception on the sensor thread.
                _log?.Once("read-failed", $"temperature read failed, reporting no temperatures: {e.GetType().Name}: {e.Message}");
                return Unreadable();
            }
        }
    }

    private TemperatureSnapshot Unreadable() => new(null, null, _gpuRequired, [], _pawnIoMissing, false);

    private TemperatureSnapshot ReadLocked()
    {
        double? cpu = null, gpu = null;
        var fans = new List<BoardFan>();
        var readings = new List<(ReadingPart, TemperatureReading)>();
        bool lhmHasGpu = false;
        if (_opened)
        {
            bool failed = false;
            IHardware[] parts = [];
            try
            {
                lock (_hub.Gate) parts = [.. _computer.Hardware];
            }
            catch (Exception e) { failed = true; LogReadFailure(e); }

            // One part failing (an update that throws) never hides the others.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var hardware in parts)
            {
                var id = hardware.Identifier.ToString();
                var own = new List<(ReadingPart, TemperatureReading)>();
                if (hardware.HardwareType != HardwareType.Storage) seen.Add(id);
                try
                {
                    if (hardware.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd) lhmHasGpu = true;
                    if (hardware.HardwareType == HardwareType.Motherboard)
                    {
                        // Board chips update and write this part's SuperIO sub-hardware: the gate serialises them.
                        lock (_hub.Gate)
                        {
                            UpdateTree(hardware);
                            foreach (var sub in hardware.SubHardware) AddFans(sub, fans);
                            AddReadings(hardware, ReadingPart.Motherboard, own);
                        }
                        Keep(id, own, readings);
                        continue;
                    }
                    if (hardware.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd)
                    {
                        // Graphics card fan chips update and write this part: the GPU gate serialises them (never the board's gate,
                        // so a stalled card driver never holds back a board fan request).
                        lock (_hub.GpuGate)
                        {
                            UpdateTree(hardware);
                            gpu ??= Temperature(hardware, GpuSensor);
                            AddReadings(hardware, ReadingPart.Gpu, own);
                        }
                        Keep(id, own, readings);
                        continue;
                    }
                    if (hardware.HardwareType == HardwareType.Storage) continue; // the drive thread's
                    UpdateTree(hardware); // CPU: outside both gates (no fan chip touches it)
                    if (hardware.HardwareType == HardwareType.Cpu)
                    {
                        cpu ??= Temperature(hardware, IntelCpuSensor) ?? Temperature(hardware, AmdCpuSensor);
                        AddReadings(hardware, ReadingPart.Cpu, own);
                    }
                    else AddReadings(hardware, ReadingPart.Other, own);
                    Keep(id, own, readings);
                }
                catch (Exception e)
                {
                    failed = true;
                    LogReadFailure(e);
                    if (_lastPart.TryGetValue(id, out var last)) readings.AddRange(Emptied(last));
                }
            }
            // A part missing from this round's list (the GPU retoggle rebuilds it) keeps its columns too.
            foreach (var (id, last) in _lastPart)
                if (!seen.Contains(id)) readings.AddRange(Emptied(last));
            if (!failed) _log?.ClearOnce("lhm-read");

            if (_gpuRequired && !lhmHasGpu) RetoggleGpuIfDue();
            else if (lhmHasGpu) _log?.ClearOnce("gpu-retoggle");

            // Until the drives have read once (or 30 s passed), per-core readings wait, so a many-core CPU never takes the drives' columns.
            if (!DrivesSettled()) readings.RemoveAll(x => x.Item1 == ReadingPart.Other && x.Item2.Name.StartsWith("CPU", StringComparison.Ordinal));
            try { readings.AddRange(DriveReadings()); }
            catch (Exception e) { _log?.Once("drive-read", $"drive temperature read failed: {e.GetType().Name}: {e.Message}"); }
        }

        if (gpu is null && _gpuRequired) gpu = ReadNvml();
        else if (gpu is not null) _log?.ClearOnce("nvml");

        return new TemperatureSnapshot(cpu, gpu, _gpuRequired, fans, _pawnIoMissing, fans.Count > 0, ReadingNames.Order(readings));
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _nvml?.Dispose();
            _nvml = null;
        }
        _driveStop.Set();
        _driveThread?.Join(TimeSpan.FromSeconds(2)); // a hung drive query is left behind (background thread)
        // Never closes the Computer itself: the hub decides (it never closes after a board write).
        if (_ownsHub) _hub.Dispose();
    }

    private void Keep(string id, List<(ReadingPart, TemperatureReading)> own, List<(ReadingPart, TemperatureReading)> into)
    {
        _lastPart[id] = own;
        into.AddRange(own);
    }

    private static IEnumerable<(ReadingPart, TemperatureReading)> Emptied(IEnumerable<(ReadingPart, TemperatureReading)> readings) =>
        readings.Select(x => (x.Item1, x.Item2 with { C = null }));

    /// <summary>True once the drive thread has read once, after <see cref="DriveHeadStart"/>, or when there is no drive thread.</summary>
    private bool DrivesSettled() =>
        _driveThread is null || _driveRead is not null || (_madeAt is { } made && TryNow() is { } now && now - made >= DriveHeadStart);

    private void LogReadFailure(Exception e) =>
        _log?.Once("lhm-read", $"temperature read failed: {e.GetType().Name}: {e.Message}");

    private static void UpdateTree(IHardware hardware)
    {
        hardware.Update();
        foreach (var sub in hardware.SubHardware) UpdateTree(sub);
    }

    private static double? Temperature(IHardware hardware, string name)
    {
        foreach (var sensor in hardware.Sensors)
        {
            if (sensor.SensorType == SensorType.Temperature && sensor.Name == name && Finite(sensor.Value) is { } v) return v;
        }
        return null;
    }

    /// <summary>
    /// Every temperature sensor of the part and its sub-parts. A CPU's per-core readings are ordered after the drives (their name stays
    /// a CPU name).
    /// </summary>
    private static void AddReadings(IHardware hardware, ReadingPart part, List<(ReadingPart, TemperatureReading)> into)
    {
        foreach (var sensor in hardware.Sensors)
        {
            if (sensor.SensorType != SensorType.Temperature || !ReadingNames.IsTemperature(sensor.Name)) continue;
            var order = part == ReadingPart.Cpu && ReadingNames.IsPerCore(sensor.Name) ? ReadingPart.Other : part;
            into.Add((order, new TemperatureReading("lhm|" + sensor.Identifier, ReadingNames.Plain(part, hardware.Name, sensor.Name),
                ReadingNames.Sane(Finite(sensor.Value)))));
        }
        foreach (var sub in hardware.SubHardware) AddReadings(sub, part, into);
    }

    private static void AddFans(IHardware hardware, List<BoardFan> fans)
    {
        foreach (var sensor in hardware.Sensors)
        {
            if (sensor.SensorType == SensorType.Fan && Finite(sensor.Value) is { } rpm)
                fans.Add(new BoardFan(sensor.Name, (int)Math.Round(rpm)));
        }
        foreach (var sub in hardware.SubHardware) AddFans(sub, fans);
    }

    private static double? Finite(float? value) => value is { } f && float.IsFinite(f) ? f : null;

    /// <summary>
    /// The clock, or null when it cannot be read (<see cref="SystemClock"/> throws if the OS call fails). A failed
    /// clock read only postpones the 30 s retries; it never throws away the sensor values already read.
    /// </summary>
    private TimeSpan? TryNow()
    {
        try
        {
            var now = _clock.Now;
            _log?.ClearOnce("clock");
            return now;
        }
        catch (Exception e)
        {
            _log?.Once("clock", $"clock read failed, GPU retries postponed: {e.GetType().Name}: {e.Message}");
            return null;
        }
    }

    private void RetoggleGpuIfDue()
    {
        if (TryNow() is not { } now) return;
        if (_lastGpuToggle is not { } last)
        {
            _lastGpuToggle = now; // the clock failed at construction: the count starts now
            return;
        }
        if (now - last < GpuRetry) return;
        _lastGpuToggle = now;
        try
        {
            // Changes the Computer's hardware list. Only the card side walks it after the hub opened (card list, card lookup), under
            // GpuGate; the board chip list was built at open. So never the board's Gate here: a card driver hanging in this
            // re-init must not hold back a board fan.
            lock (_hub.GpuGate)
            {
                _computer.IsGpuEnabled = false;
                _computer.IsGpuEnabled = true;
            }
            _log?.Once("gpu-retoggle", "discrete GPU not seen by the temperature library; reopening its GPU part every 30 s");
        }
        catch (Exception e)
        {
            _log?.Once("gpu-retoggle-failed", $"reopening the GPU part failed: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>NVML fallback; opened on first need; while it cannot open, or once reads keep failing, retried every 30 s.</summary>
    private double? ReadNvml()
    {
        if (_nvml is null)
        {
            var now = TryNow();
            if (_lastNvmlTry is { } last && (now is null || now.Value - last < GpuRetry)) return null;
            _lastNvmlTry = now; // stays null when the clock failed, so the next read tries again
            _nvml = NvmlGpu.TryOpen();
            if (_nvml is null) return null;
        }
        var c = _nvml.ReadCoreC();
        if (c is null)
        {
            // A driver reset or update leaves this session dead for good: close it, and the 30 s retry opens a new one. Not at the
            // first miss: one bad read alone would then cost 30 s without a reading.
            if (++_nvmlMisses < NvmlMissesToReopen) return null;
            _nvmlMisses = 0;
            _nvml.Dispose();
            _nvml = null;
            _lastNvmlTry = TryNow();
        }
        else
        {
            _nvmlMisses = 0;
            _log?.Once("nvml", "GPU temperature read through nvml.dll (the temperature library has none)");
        }
        return c;
    }
}
