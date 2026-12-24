using System.Globalization;
using Gust.Core;
using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Devices.Board;
using Gust.Core.Devices.Thermaltake;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Lighting;
using Gust.Core.Logging;
using Gust.Core.Safety;
using Gust.Core.Sensors;
using Gust.Core.Settings;
using Gust.Core.Telemetry;
using Gust.Core.Time;

namespace Gust.Core.Engine;

/// <summary>
/// The service's control core (spec §8, v2 §5-6): the control tick, the fail-safe, and what the tray is told.
/// <para>
/// Targets. Each fan belongs to a group (its assignment when that group exists, else its source kind's default
/// group). Each group has its own speed (Manual, or Auto through its own curve, input and smoother, at least its
/// floor); each controlled fan's target is that speed, at least its own minimum, or 100% when SpeedPolicy forces
/// its device. A fan is controlled when it is a USB controller fan or the user handed it over; every other fan is
/// left alone: read for display, never written (not even by a fail-safe), and not watched by the safety monitor.
/// </para>
/// <para>
/// Hand-back. Apply (pipe thread) only edits settings: it moves the fan key from HandedOver to Releasing (saved, so a restart finishes
/// the job). A releasing fan is still controlled: every fail-safe (start, resume, latch, final, reopen, a newly opened device) writes it
/// 100%, and while SpeedPolicy forces its device it gets 100% from the tick as usual; otherwise the tick writes it nothing (no group
/// speed). The release itself (<see cref="IReleasableFanController.ReleaseAsync"/>) is sent by the control tick, after that tick's speed
/// writes are awaited, only when that tick did not force the fan's device and never while Latched or after the final fail-safe: the
/// tick is the only thread that writes normal speeds, so no normal write can overtake a release, and no hand-back happens during a
/// fail-safe. A release that succeeds removes the key from Releasing (saved); a failed one makes the fan's target 100 (written at Fan
/// priority by the next decision, so a header the board will not take back never sits at a stale speed) and is retried every tick until
/// it succeeds or the fan is handed over again (which moves it back to HandedOver and its group speed). Only a fan that is handed over (or already releasing) can be
/// handed back. The device stays watched while it has a releasing fan. A latch or reopen 100% Urgent write queued just before a
/// release can land after it, leaving that header in software mode at 100%: safe, and accepted. A hand-back after the final fail-safe
/// is saved but its release never runs in this process, so the header stays at 100% until the service starts again, when the tick
/// releases it once temperatures are normal.
/// </para>
/// <para>
/// Threading contract. One private lock guards all in-memory state (settings, SafetyMonitor, smoothers,
/// rule state, targets). It is never held across device I/O, any await, or a log write (FileLog can block
/// on a stalled disk): TickAsync decides under the lock, releases it, does the device I/O, re-takes it to
/// record results, and writes its log lines last.
/// </para>
/// <para>
/// Lock-free members, so the watchdog path works even while a bug holds the lock: ControlAge,
/// TemperatureAge, ControllerHealth, BuildHeartbeat, LatchAllAsync, EnterFinalFailSafeAsync (and
/// ReopenAsync). They read Volatile fields, an immutable <see cref="ControllerEntry"/> array that is
/// replaced whole (Interlocked.Exchange, under the lock) whenever it changes, and the handed-over and
/// releasing sets, replaced whole when settings load, a hand-over command changes them, or a release succeeds. Stuck and the round-trip age
/// are computed at read time from each controller's own thread-safe IsStuck and LastGoodRoundTrip, so they
/// stay live while a tick is hung; only NotObeying keeps the last tick's value.
/// </para>
/// <para>
/// Safety paths act before they log: the 100% writes are queued (and, for the final fail-safe, every
/// controller sealed) before the first log line, so a stalled disk can delay the log, never the fans.
/// </para>
/// <para>
/// Final fail-safe. After EnterFinalFailSafeAsync nothing writes below 100%: the Final flag makes every
/// later tick and lighting submit return at once, each queue is sealed (only Urgent writes still run), and
/// any path that opens or reopens a controller checks Final right after, sealing it and writing 100% Urgent.
/// Final and the controller array are both written with full fences, so an open that races the final
/// fail-safe is caught by one side or the other.
/// </para>
/// <para>
/// A controller Windows lists but that cannot be opened is present and not gone: it has an entry with no
/// controller, its round-trip age counts from when it was first seen, so after 10 s it is stuck (alarm,
/// heartbeat, tray covers it). The open is retried at every 5 s re-enumeration.
/// </para>
/// <para>
/// Devices that are not USB controllers (v2 §6). A watched one that is stuck sends every controlled fan to 100% (SpeedPolicy's
/// StuckMeansAllFans). Only a USB controller is ever restarted. A newly opened one with a controlled fan gets 100% Urgent from
/// the re-enumeration itself, before the tick writes its group speed. A controlled fan whose reading stays away from its target
/// is flagged as possibly written by another app (<see cref="PortState.OtherWriter"/>) and rewritten.
/// </para>
/// </summary>
public sealed class GustEngine : IWatchdogTarget
{
    private const int FullSpeed = 100;
    private static readonly TimeSpan EnumerateEvery = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FanReadEvery = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan HistoryEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SmoothingWindow = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan GroupInputStaleAfter = TimeSpan.FromSeconds(10);    // older than this: the group's input is missing
    private static readonly TimeSpan RestartEvery = TimeSpan.FromSeconds(60);           // USB restart, per controller
    private readonly Dictionary<string, TimeSpan> _lastRestart = new(StringComparer.Ordinal); // under its own lock
    private static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(10);            // SafetyMonitor's rule
    private static readonly TimeSpan LatchControlAge = TimeSpan.FromSeconds(5);        // ServiceWatchdogRules' rule
    private static readonly TimeSpan LatchTemperatureAge = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LatchClearAfter = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LatchRewriteEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan FailSafeWriteWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SecondTryLimit = TimeSpan.FromSeconds(1.5); // plus one reply wait stays inside FailSafeWriteWait
    private const long NoTime = long.MinValue;
    private const int MaxHandedOver = 256, MaxAssignments = 256; // SettingsValidator's limits

    /// <param name="Controller">Null while the controller is listed but could not be opened.</param>
    /// <param name="OpenedAt">When this handle was opened (or, with no handle, when the key was first seen; for a key that went gone with fans
    /// running, when it went), or counting last restarted (start, resume): the round-trip age counts from here until the first good round
    /// trip. On a gone entry: when it went gone.</param>
    /// <param name="NotObeying">From the last finished tick.</param>
    /// <param name="Source">The source that listed it.</param>
    /// <param name="Fans">Its fans, from <see cref="IFanSource.DescribeFans"/> when the entry was made (also with no handle).</param>
    private sealed record ControllerEntry(ControllerInfo Info, IFanController? Controller, bool Gone, TimeSpan OpenedAt, bool NotObeying,
        IFanSource Source, IReadOnlyList<FanDescriptor> Fans)
    {
        public string Key => Info.Key;
    }

    private enum LogKind { Info, Error, Once, ClearOnce }

    /// <summary>A log line decided under the lock, written after it is released.</summary>
    private readonly record struct LogOp(LogKind Kind, string Text, string? OnceKey = null);

    private sealed record FullSpeedWrite(string Key, int Port, Task<SpeedWrite> Task);

    private sealed record FullSpeedResult(string Key, int Port, bool Acked, string? Why);

    private readonly IReadOnlyList<IFanSource> _sources;
    private readonly HashSet<string> _loggedOnce = new(StringComparer.Ordinal); // error lines logged once ever; under its own lock
    private readonly SettingsStore _store;
    private readonly FileLog _log;
    private readonly IClock _clock;
    private readonly object _lock = new();
    private readonly object _saveLock = new();

    // ---- Lock-free state ----
    private ControllerEntry[] _entries = [];   // read with Volatile.Read; replaced with Interlocked.Exchange under _lock
    private long _controlRefTicks;              // ControlAge counts from here
    private long _tempRefTicks;                 // TemperatureAge counts from here
    private int _latched;                       // 0/1
    private int _final;                         // 0/1, permanent
    private long _latchWritesTicks = NoTime;
    private IReadOnlySet<string> _handedOver = new HashSet<string>(StringComparer.Ordinal); // read with Volatile.Read; replaced whole under _lock
    private IReadOnlySet<string> _releasing = new HashSet<string>(StringComparer.Ordinal);  // settings.Releasing, published like _handedOver

    // ---- Guarded by _lock ----
    private GustSettings _settings = GustSettings.Default;
    private IReadOnlyList<KnownFanApp> _runningFanApps = [];
    private readonly List<string> _fanAppCloses = [];   // ids queued by CloseFanApp, taken by the guard
    private readonly SafetyMonitor _monitor;
    private readonly Dictionary<string, PeakHoldSmoother> _smoothers = new(StringComparer.Ordinal); // by group id
    private readonly EmergencyRule _emergency = new();
    private readonly Dictionary<(string Key, int Port), int> _targets = [];   // controlled fans only
    private readonly HashSet<(string Key, int Port)> _dirty = [];
    private readonly HashSet<(string Key, int Port)> _leftAloneSpun = [];     // left-alone fans that have shown RPM (display only)
    private readonly HashSet<(string Key, int Port)> _otherWriter = [];       // controlled non-USB fans whose reading differs from the target
    private readonly TemperatureAverage _cpuAvg, _gpuAvg; // 10 s averages: shown, group inputs, emergency rule (steady-temps spec)
    private readonly Dictionary<string, TemperatureAverage> _readingAvgs = new(StringComparer.Ordinal); // each reading's 10 s average, by key (shown only)
    private Dictionary<string, int> _groupSpeeds = new(StringComparer.Ordinal); // as of the last tick
    private HashSet<string> _groupInputMissing = new(StringComparer.Ordinal);   // Auto groups whose input was missing at the last tick
    private List<(string Id, string Name)> _groupInputAlarms = [];               // ...of those, the ones with a present controlled fan
    private readonly Dictionary<(string Key, int Port), FanReading?> _readings = [];
    private readonly HashSet<string> _openFailed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _releaseFailed = new(StringComparer.Ordinal); // releasing fan keys whose last release attempt failed: held at 100%
    private IReadOnlySet<string> _forcedLastTick = new HashSet<string>(StringComparer.Ordinal); // devices SpeedPolicy forced at the last decision
    private Dictionary<string, string> _activeAlarms = new(StringComparer.Ordinal);
    private readonly HistoryBuffer _history = new();
    private readonly SeriesRegistry _readingSeries = new(); // the history's reading columns (at most 64), under _lock
    private readonly SeriesRegistry _groupSeries = new(SeriesRegistry.MaxReadings); // the history's group columns, under _lock
    private TimeSpan? _readingsAt; // when _temps arrived, for the readings' freshness
    private TemperatureSnapshot? _temps;
    private TimeSpan? _lastEnumerate, _lastFanRead, _lastHistory, _latchOkSince;
    private bool _maxNow, _trayHold, _pipeHold;

    /// <param name="sources">Where devices come from, in order: a device key reported by two sources is kept from the first. Ids must be unique.</param>
    public GustEngine(IReadOnlyList<IFanSource> sources, SettingsStore settings, FileLog log, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(clock);
        if (sources.Any(x => x is null)) throw new ArgumentException("A fan source is null.", nameof(sources));
        if (sources.GroupBy(x => x.Id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } dup)
            throw new ArgumentException($"Fan source id {dup.Key} is used by more than one source.", nameof(sources));
        _sources = [.. sources];
        _store = settings;
        _log = log;
        _clock = clock;
        _monitor = new SafetyMonitor(clock);
        _cpuAvg = new TemperatureAverage(clock, GroupInputStaleAfter);
        _gpuAvg = new TemperatureAverage(clock, GroupInputStaleAfter);
        var now = clock.Now.Ticks;
        _controlRefTicks = now;
        _tempRefTicks = now;
    }

    /// <summary>The Thermaltake controllers only (v1).</summary>
    public GustEngine(IControllerDiscovery discovery, SettingsStore settings, FileLog log, IClock clock, IDeviceRestarter? restarter = null)
        : this([new ThermaltakeSource(discovery, restarter)], settings, log, clock)
    {
    }

    // ---- Lock-free members ----

    /// <summary>Now minus the last of: construction, the start of StartAsync, the end of a TickAsync, the start of OnResumeAsync.</summary>
    public TimeSpan ControlAge => _clock.Now - TimeSpan.FromTicks(Volatile.Read(ref _controlRefTicks));

    /// <summary>Now minus the last time every required source had a value (or construction, StartAsync, OnResumeAsync before one).</summary>
    public TimeSpan TemperatureAge => _clock.Now - TimeSpan.FromTicks(Volatile.Read(ref _tempRefTicks));

    /// <summary>Watched devices only (<see cref="IsWatched"/>): a left-alone device is never reopened by the watchdog.</summary>
    public IReadOnlyList<(string Key, bool Stuck, bool Gone)> ControllerHealth
    {
        get
        {
            var now = _clock.Now;
            return Entries.Where(IsWatched).Select(e => (e.Key, IsStuck(e, now), e.Gone)).ToList();
        }
    }

    internal bool Latched => Volatile.Read(ref _latched) != 0;

    internal bool Final => Volatile.Read(ref _final) != 0;

    public Heartbeat BuildHeartbeat()
    {
        var now = _clock.Now;
        var entries = Entries;
        return new Heartbeat(
            MessageCodec.ProtocolVersion,
            Ms(now - TimeSpan.FromTicks(Volatile.Read(ref _tempRefTicks))),
            Ms(now - TimeSpan.FromTicks(Volatile.Read(ref _controlRefTicks))),
            entries.Where(e => e.Source.Kind == FanSourceKind.UsbController)
                .Select(e => new HeartbeatController(e.Key, Ms(RoundTripAge(e, now)), e.NotObeying, e.Gone)).ToList(),
            _sources.Select(s =>
            {
                var present = entries.Where(e => !e.Gone && ReferenceEquals(e.Source, s) && IsWatched(e)).ToList(); // a left-alone device is not counted
                return new HeartbeatSource(s.Id, present.Count, !present.Any(e => IsStuck(e, now) || e.NotObeying));
            }).ToList(),
            BuildInfo.Number);
    }

    /// <summary>
    /// Sets Latched. Writes 100% Urgent to every port of every present controller only when Latched was off
    /// or the last latch writes are 10 s old, so repeated calls each second cost nothing. The writes are
    /// queued at once (before any log line) and awaited together, up to 2 s. TickAsync clears Latched after
    /// 30 s of normal ticks.
    /// </summary>
    public async Task LatchAllAsync(string reason)
    {
        var now = _clock.Now;
        var newly = Interlocked.Exchange(ref _latched, 1) == 0;
        var last = Volatile.Read(ref _latchWritesTicks);
        if (!newly && last != NoTime && now.Ticks - last < LatchRewriteEvery.Ticks) return;
        Volatile.Write(ref _latchWritesTicks, now.Ticks);
        var writes = QueueFullSpeed(Entries);
        if (newly) _log.Error($"Latched all fans at 100% ({reason})");
        var results = await AwaitFullSpeedAsync(writes).ConfigureAwait(false);
        var (acked, total) = Count(results);
        if (acked < total) _log.Error($"Latch: {acked} of {total} writes acknowledged{Missed(results)}");
    }

    /// <summary>
    /// Permanent. Sets Final (every later tick and lighting submit returns at once), seals every controller
    /// (no Fan or Lighting write from a tick in progress can reach a device), queues 100% Urgent to every
    /// port, and only then logs; awaits the writes, up to 2 s. Nothing runs after this to write a port again, so a USB
    /// controller write that is not acknowledged is sent once more within that time (<see cref="WithSecondTry"/>).
    /// </summary>
    public async Task EnterFinalFailSafeAsync(string reason)
    {
        Interlocked.Exchange(ref _final, 1); // full fence: see the class remarks
        var entries = Entries;
        foreach (var e in entries) SealQuietly(e.Controller);
        var writes = WithSecondTry(entries, QueueFullSpeed(entries));
        _log.Error($"Final fail-safe ({reason}): controllers sealed, all fans set to 100%");
        var results = await AwaitFullSpeedAsync(writes).ConfigureAwait(false);
        var (acked, total) = Count(results);
        _log.Error($"Final fail-safe: {acked} of {total} writes acknowledged{SecondTries(results)}{Missed(results)}");
    }

    /// <summary>
    /// The watchdog's stuck-controller path: reopen on a fresh handle, then 100% Urgent to that controller.
    /// Logged once per stuck run (cleared by the tick when the controller answers again). A listed controller
    /// that could not be opened has no handle: the tick's 5 s re-enumeration retries its open. A left-alone device
    /// (not <see cref="IsWatched"/>) is never reopened. Only a USB controller source is restarted when the fresh handle takes no write.
    /// </summary>
    public async Task ReopenAsync(string key)
    {
        var entry = Entries.FirstOrDefault(e => !e.Gone && e.Key == key);
        if (entry is null || !IsWatched(entry) || entry.Controller is not { } controller) return;
        controller.Reopen();
        if (Final) SealQuietly(controller);
        var results = await AwaitFullSpeedAsync(QueueFullSpeed([entry])).ConfigureAwait(false);
        var (acked, total) = Count(results);
        _log.Once("reopen:" + key, $"Controller {key} stuck; reopened on a fresh handle, {acked} of {total} writes at 100% acknowledged{Missed(results)}");
        // In the background: pnputil can take seconds, and the watchdog abandons (and counts toward exit) a
        // reopen still running after 5 s.
        if (acked == 0 && total > 0 && entry.Source.Kind == FanSourceKind.UsbController) _ = Task.Run(() => RestartDevice(entry.Source, key));
    }

    /// <summary>
    /// A fresh handle took no write: restart the controller's USB device (at most once a minute per controller,
    /// never after the final fail-safe). Live, a frozen Riing Quad answered again only after this. The device
    /// then disconnects and reconnects; the tick's re-enumeration opens it again, and (outside the final fail-safe) its fans' normal
    /// targets are applied again, since every target of a newly opened device counts as unwritten.
    /// </summary>
    private void RestartDevice(IFanSource source, string key)
    {
        if (Final) return;
        var now = _clock.Now;
        lock (_lastRestart)
        {
            if (_lastRestart.TryGetValue(key, out var last) && now - last < RestartEvery) return;
            _lastRestart[key] = now;
        }
        bool ok;
        try { ok = source.TryRestartDevice(key); }
        catch (Exception) { ok = false; }
        _log.Error(ok
            ? $"Controller {key} still not answering after a reopen; restarted its USB device"
            : $"Controller {key} still not answering after a reopen; its USB device could not be restarted");
    }

    // ---- Start, resume, tick ----

    /// <summary>Loads settings, opens every listed controller (with init), re-arms the start-up fail-safe, writes 100% Urgent to all.</summary>
    public async Task StartAsync()
    {
        Volatile.Write(ref _controlRefTicks, _clock.Now.Ticks);
        var settings = _store.Load();
        PublishHandedOver(settings); // before any 100% write: a handed-over fan gets the start's writes too
        var logs = new List<LogOp>();
        var listed = EnumerateQuietly(logs)?.Listed ?? [];
        var (opened, failed) = Open(listed);

        ControllerEntry[] entries;
        lock (_lock)
        {
            var now = _clock.Now;
            _settings = settings;
            entries = listed.Select(l => NewEntry(l.Source, l.Info, opened.GetValueOrDefault(l.Info.Key), now, logs)).ToArray();
            Publish(entries);
            _monitor.ReportPresent(PresentKeysLocked(entries));
            RearmLocked(now);
            _lastEnumerate = now;
            foreach (var e in entries) HoldAtFullSpeedLocked(e);
        }
        if (Final) foreach (var e in entries) SealQuietly(e.Controller);
        var results = await AwaitFullSpeedAsync(QueueFullSpeed(entries)).ConfigureAwait(false);
        MarkUnacknowledged(results);

        LogOpened(opened.Values, failed, logs);
        Emit(logs);
        _log.Info(entries.Length == 0
            ? "Started: no controllers found; retrying every 5 s"
            : $"Started: {entries.Length} controllers ({string.Join(", ", entries.Select(e => e.Key))}); all fans 100% until temperatures are read");
        var (acked, total) = Count(results);
        _log.Info($"Start: {acked} of {total} writes at 100% acknowledged{Missed(results)}");
    }

    /// <summary>
    /// Treated like a service start: resets the control age and the temperature time and re-arms, so the
    /// reading from before sleep no longer counts and fans stay at 100% until a new one arrives; reopens
    /// every watched device (<see cref="IsWatched"/>) on a fresh handle; writes 100% Urgent to every controlled fan.
    /// </summary>
    public async Task OnResumeAsync()
    {
        Volatile.Write(ref _controlRefTicks, _clock.Now.Ticks);
        ControllerEntry[] present;
        lock (_lock)
        {
            var now = _clock.Now;
            RearmLocked(now);
            _lastEnumerate = null; // look for changes at the next tick
            var entries = Entries.Select(e => e.Gone ? e : e with { OpenedAt = now }).ToArray(); // a gone entry keeps the time it went
            Publish(entries);
            present = entries.Where(e => !e.Gone).ToArray();
            foreach (var e in present) HoldAtFullSpeedLocked(e);
        }
        foreach (var e in present)
        {
            if (IsWatched(e)) e.Controller?.Reopen(); // a left-alone device is never reopened
            if (Final) SealQuietly(e.Controller);
        }
        var results = await AwaitFullSpeedAsync(QueueFullSpeed(present)).ConfigureAwait(false);
        MarkUnacknowledged(results);
        _log.Info("Resumed: controllers reopened; all fans 100% until temperatures are read");
        var (acked, total) = Count(results);
        _log.Info($"Resume: {acked} of {total} writes at 100% acknowledged{Missed(results)}");
    }

    /// <summary>
    /// The control tick, every 1 s on the control thread: re-enumerate every 5 s; read every port every 2 s;
    /// decide targets (curve through the smoother, emergency rule, SpeedPolicy); write changed, mismatched or
    /// unacknowledged ports; history every 10 s; then the log lines. Returns at once after the final fail-safe.
    /// </summary>
    public async Task TickAsync()
    {
        if (Final) return;

        var logs = new List<LogOp>(); // every line of this tick is written after its speed writes, and also when the tick throws
        var finished = false;
        try
        {
            bool enumerate;
            lock (_lock)
            {
                var now = _clock.Now;
                enumerate = _lastEnumerate is not { } at || now - at >= EnumerateEvery;
                if (enumerate) _lastEnumerate = now;
            }
            if (enumerate) await ReEnumerateAsync(logs).ConfigureAwait(false);
            if (Final) return;

            bool read;
            lock (_lock)
            {
                var now = _clock.Now;
                read = _lastFanRead is not { } at || now - at >= FanReadEvery;
                if (read) _lastFanRead = now;
            }
            var present = Entries.Where(e => !e.Gone).ToArray();
            var readings = read ? await ReadAllAsync(present).ConfigureAwait(false) : null;
            if (Final) return; // a tick held in a read while the final fail-safe ran writes nothing

            List<(IFanController Controller, string Key, int Port, int Percent)> writes;
            lock (_lock) writes = DecideLocked(present, readings, logs);
            if (Final) return; // (and the sealed queues refuse a Fan write that slips past this check)

            var results = await Task.WhenAll(writes.Select(w => w.Controller.SetSpeedAsync(w.Port, w.Percent, RequestPriority.Fan, CancellationToken.None))).ConfigureAwait(false);
            var failedKeys = new HashSet<string>(StringComparer.Ordinal);
            var ackedKeys = new HashSet<string>(StringComparer.Ordinal);
            lock (_lock)
            {
                for (var i = 0; i < writes.Count; i++)
                {
                    var (_, key, port, _) = writes[i];
                    if (results[i]) { _dirty.Remove((key, port)); ackedKeys.Add(key); }
                    else { _dirty.Add((key, port)); failedKeys.Add(key); } // written again next tick
                }
            }
            foreach (var key in failedKeys)
                logs.Add(new LogOp(LogKind.Once, $"Controller {key} did not acknowledge a speed write; retrying every second", "writefail:" + key));
            foreach (var key in ackedKeys.Except(failedKeys))
                logs.Add(new LogOp(LogKind.ClearOnce, "", "writefail:" + key));

            await ReleasePendingAsync(present, logs).ConfigureAwait(false); // after this tick's writes: none can overtake a release
            finished = true;
        }
        finally { Emit(logs); }
        if (finished) Volatile.Write(ref _controlRefTicks, _clock.Now.Ticks);
    }

    // ---- Inputs ----

    public void OnTemperatures(TemperatureSnapshot s)
    {
        ArgumentNullException.ThrowIfNull(s);
        lock (_lock)
        {
            var now = _clock.Now;
            _temps = s;
            _readingsAt = now;
            foreach (var r in s.Readings ?? [])
            {
                if (r.C is not null) _readingSeries.Column(r.Key, r.Name); // a column once it has read; at most 64
                if (!_readingAvgs.TryGetValue(r.Key, out var avg)) _readingAvgs[r.Key] = avg = new TemperatureAverage(_clock, GroupInputStaleAfter);
                avg.Add(r.C);
            }
            _cpuAvg.Add(s.CpuPackageC);
            _gpuAvg.Add(s.GpuCoreC);
            _monitor.ReportTemperatures(s.CpuPackageC, s.GpuCoreC, s.GpuRequired);
            if (IsReading(s.CpuPackageC) && (!s.GpuRequired || IsReading(s.GpuCoreC)))
                Volatile.Write(ref _tempRefTicks, _clock.Now.Ticks);
        }
    }

    public void OnTrayHello()
    {
        lock (_lock)
        {
            if (!_trayHold) return;
            _trayHold = false;
        }
        _log.Info("Tray connected; 100% hold released");
    }

    /// <summary>A clean tray quit changes nothing.</summary>
    public void OnTrayGoodbye() => _log.Info("Tray said goodbye");

    /// <summary>Holds every fan at 100% until a tray says hello, with no time limit, so the tray watchdog and the service never fight.</summary>
    public void OnTrayLostWithoutGoodbye()
    {
        lock (_lock)
        {
            if (_trayHold) return;
            _trayHold = true;
        }
        _log.Error("Tray disconnected without goodbye; holding all fans at 100% until a tray connects");
    }

    /// <summary>While the pipe cannot be served, every fan is held at 100%.</summary>
    public void SetPipeHealthy(bool ok)
    {
        lock (_lock)
        {
            if (_pipeHold == !ok) return;
            _pipeHold = !ok;
        }
        if (ok) _log.Info("Pipe healthy; hold released");
        else _log.Error("Pipe unavailable; holding all fans at 100%");
    }

    /// <summary>
    /// Applies a tray command. Anything invalid (wrong version, a value SettingsValidator rejects, an unknown group, a value below
    /// the group's floor, not a command) is ignored and logged, and changes nothing. The global commands (setMode, setAllManual)
    /// change every group except pump groups; picking a mode (setMode, setGroupMode) ends Max now. Hand-over needs a present fan
    /// Gust can set (not a USB controller fan); hand-back only records the release, which the next tick sends. A fan may be put in
    /// a group while it is not present.
    /// </summary>
    public void Apply(object command)
    {
        var name = command is null ? null : MessageCodec.TypeName(command);
        if (name is null)
        {
            _log.Error($"Ignored unknown command {command?.GetType().Name ?? "null"}");
            return;
        }
        var v = command switch
        {
            SetSpeedChoice c => c.V,
            SetMode c => c.V,
            SetAllManual c => c.V,
            SetGroupMode c => c.V,
            SetGroupManual c => c.V,
            SetGroupCurve c => c.V,
            SetGroupInput c => c.V,
            SetLighting c => c.V,
            SetGroupLighting c => c.V,
            SetFanLighting c => c.V,
            MaxNow c => c.V,
            GetHistory c => c.V,
            SetHandedOver c => c.V,
            SetFanGroup c => c.V,
            SetCase c => c.V,
            SetCaseDesign c => c.V,
            SetRadiatorSides c => c.V,
            SetFanSlot c => c.V,
            CloseFanApp c => c.V,
            SetFanAppAutoClose c => c.V,
            _ => (int?)null,
        };
        if (v is null)
        {
            _log.Error($"Ignored {name}: not a command");
            return;
        }
        var invalid = v != MessageCodec.ProtocolVersion
            ? $"version {v} is not {MessageCodec.ProtocolVersion}"
            : MessageCodec.Validate(command!);
        if (invalid is not null)
        {
            _log.Error($"Ignored {name}: {invalid}");
            return;
        }

        string? line = null;
        var save = true;
        lock (_lock)
        {
            switch (command)
            {
                case SetSpeedChoice c:
                    UpdateGroupsLocked(_ => true, g => SpeedChoiceRules.Apply(g, c.Choice));
                    _maxNow = false;
                    line = $"Fan speed set to {c.Choice} (pumps 100%)";
                    break;
                // Global commands change every non-pump group, gone controllers' groups included; a graphics-card group with no present
                // controlled fan keeps its own settings (GlobalGroupFilterLocked). Pump groups are never changed: they keep their >= 70% floor.
                case SetMode c:
                    UpdateGroupsLocked(GlobalGroupFilterLocked(), g => g with { Mode = c.Mode });
                    _maxNow = false; // Max now lasts until a mode is picked again
                    line = $"Mode set to {c.Mode}";
                    break;
                case SetAllManual c:
                    UpdateGroupsLocked(GlobalGroupFilterLocked(), g => g with { ManualSpeed = c.Percent });
                    line = $"All fans manual {c.Percent}% (pump groups left as they are)";
                    break;
                case SetGroupMode c:
                    if (FindGroupLocked(c.GroupId) is not { } modeGroup) { invalid = $"no group {c.GroupId}"; break; }
                    UpdateGroupsLocked(g => g.Id == modeGroup.Id, g => g with { Mode = c.Mode });
                    _maxNow = false;
                    line = $"Group {modeGroup.Name} mode set to {c.Mode}";
                    break;
                case SetGroupManual c:
                    if (FindGroupLocked(c.GroupId) is not { } manualGroup) { invalid = $"no group {c.GroupId}"; break; }
                    if (SettingsValidator.ValidateSpeed(c.Percent, FanFloors.For(manualGroup.Kind)) is { } badSpeed)
                    {
                        invalid = $"group {manualGroup.Id}: {badSpeed}";
                        break;
                    }
                    UpdateGroupsLocked(g => g.Id == manualGroup.Id, g => g with { ManualSpeed = c.Percent });
                    line = $"Group {manualGroup.Name} manual {c.Percent}%";
                    break;
                case SetGroupCurve c:
                    if (FindGroupLocked(c.GroupId) is not { } curveGroup) { invalid = $"no group {c.GroupId}"; break; }
                    if (SettingsValidator.ValidateCurve(c.Points, FanFloors.For(curveGroup.Kind)) is { } badCurve)
                    {
                        invalid = $"group {curveGroup.Id}: {badCurve}";
                        break;
                    }
                    UpdateGroupsLocked(g => g.Id == curveGroup.Id, g => g with { Curve = [.. c.Points] });
                    line = $"Group {curveGroup.Name} curve set: " + string.Join(", ", c.Points.Select(p => $"{p.TempC} °C {p.SpeedPercent}%"));
                    break;
                case SetGroupInput c:
                    if (FindGroupLocked(c.GroupId) is not { } inputGroup) { invalid = $"no group {c.GroupId}"; break; }
                    UpdateGroupsLocked(g => g.Id == inputGroup.Id, g => g with { Input = c.Input });
                    line = $"Group {inputGroup.Name} input set to {c.Input}";
                    break;
                case SetLighting c:
                    _settings = _settings with { Lighting = c.Lighting, GroupLighting = null, FanLighting = null }; // "All fans" sets every fan
                    line = $"Lighting set for all fans: {Describe(c.Lighting)}";
                    break;
                case SetGroupLighting c:
                {
                    if (FindGroupLocked(c.GroupId) is not { } lookGroup) { invalid = $"no group {c.GroupId}"; break; }
                    var looks = new Dictionary<string, LightingSettings>(_settings.GroupLooks, StringComparer.Ordinal);
                    if (c.Lighting is not null && !looks.ContainsKey(lookGroup.Id) && looks.Count >= SettingsValidator.MaxLooks)
                    {
                        invalid = $"already {SettingsValidator.MaxLooks} group looks";
                        break;
                    }
                    if (c.Lighting is null) looks.Remove(lookGroup.Id);
                    else looks[lookGroup.Id] = c.Lighting;
                    _settings = _settings with { GroupLighting = looks.Count == 0 ? null : looks };
                    line = c.Lighting is null ? $"Group {lookGroup.Name} lighting follows all fans again" : $"Lighting set for group {lookGroup.Name}: {Describe(c.Lighting)}";
                    break;
                }
                case SetFanLighting c:
                {
                    var looks = new Dictionary<string, LightingSettings>(_settings.FanLooks, StringComparer.Ordinal);
                    if (c.Lighting is not null && !looks.ContainsKey(c.FanKey) && looks.Count >= SettingsValidator.MaxLooks)
                    {
                        // Full: looks of fans not plugged in now make room (the window cannot reach them to clear them).
                        var present = Entries.Where(en => !en.Gone).SelectMany(en => en.Fans).Select(f => f.Key.ToString()).ToHashSet(StringComparer.Ordinal);
                        foreach (var stale in looks.Keys.Where(k => !present.Contains(k)).ToList()) looks.Remove(stale);
                    }
                    if (c.Lighting is not null && !looks.ContainsKey(c.FanKey) && looks.Count >= SettingsValidator.MaxLooks)
                    {
                        invalid = $"already {SettingsValidator.MaxLooks} fan looks";
                        break;
                    }
                    if (c.Lighting is null) looks.Remove(c.FanKey);
                    else looks[c.FanKey] = c.Lighting;
                    _settings = _settings with { FanLighting = looks.Count == 0 ? null : looks };
                    line = c.Lighting is null ? $"Fan {c.FanKey} lighting follows its group again" : $"Lighting set for fan {c.FanKey}: {Describe(c.Lighting)}";
                    break;
                }
                case SetHandedOver { On: true } c:
                {
                    // A releasing fan is still controlled: turning it back on only cancels the release, so it needs neither a present
                    // device nor a time before the final fail-safe. Any other fan becomes newly written, which needs both.
                    var cancelsRelease = _settings.ReleasingKeys.Contains(c.FanKey);
                    if (!cancelsRelease && Final) { invalid = "the final fail-safe has run"; break; } // nothing writes a new fan after it
                    if (HandOverRefusalLocked(c.FanKey, needPresent: !cancelsRelease) is { } noHandOver) { invalid = noHandOver; break; }
                    if (!_settings.HandedOver.Contains(c.FanKey))
                    {
                        if (_settings.HandedOver.Count >= MaxHandedOver) { invalid = $"already {MaxHandedOver} handed-over fans"; break; }
                        _settings = _settings with { HandedOver = [.. _settings.HandedOver, c.FanKey] };
                    }
                    if (cancelsRelease) _settings = _settings with { Releasing = [.. _settings.ReleasingKeys.Where(k => k != c.FanKey)] };
                    _releaseFailed.Remove(c.FanKey); // back to its group speed
                    PublishHandedOver(_settings);
                    RewatchLocked();
                    line = $"Fan {c.FanKey} handed over to Gust";
                    break;
                }
                case SetHandedOver c:
                    if (HandOverRefusalLocked(c.FanKey, needPresent: false) is { } noHandBack) { invalid = noHandBack; break; }
                    // Never a release for a fan that was not handed over: that would write a left-alone fan.
                    var releasing = _settings.ReleasingKeys.Contains(c.FanKey);
                    if (!_settings.HandedOver.Contains(c.FanKey) && !releasing)
                    {
                        invalid = $"fan {c.FanKey} is not handed over";
                        break;
                    }
                    if (!releasing && _settings.ReleasingKeys.Count >= MaxHandedOver) { invalid = $"already {MaxHandedOver} fans being given back"; break; }
                    // Moved, not dropped: the fan stays controlled (every fail-safe writes it 100%) until a tick releases it.
                    _settings = _settings with
                    {
                        HandedOver = [.. _settings.HandedOver.Where(k => k != c.FanKey)],
                        Releasing = releasing ? [.. _settings.ReleasingKeys] : [.. _settings.ReleasingKeys, c.FanKey],
                    };
                    if (!releasing) _releaseFailed.Remove(c.FanKey);
                    PublishHandedOver(_settings);
                    ForgetFanLocked(c.FanKey); // no fan alarms while it is being given back
                    RewatchLocked();
                    line = $"Fan {c.FanKey} handed back to its own control";
                    break;
                case SetFanGroup c:
                    if (FindGroupLocked(c.GroupId) is not { } fanGroup) { invalid = $"no group {c.GroupId}"; break; }
                    if (!_settings.Assignments.ContainsKey(c.FanKey) && _settings.Assignments.Count >= MaxAssignments)
                    {
                        invalid = $"already {MaxAssignments} fan assignments";
                        break;
                    }
                    _settings = _settings with { Assignments = new(_settings.Assignments, StringComparer.Ordinal) { [c.FanKey] = fanGroup.Id } };
                    line = $"Fan {c.FanKey} moved to group {fanGroup.Name}";
                    break;
                case SetCase c:
                {
                    var next = CaseSetupRules.WithCase(_settings.Case, c.CaseId, c.Template, c.Radiator, out var why);
                    if (next is null) { invalid = why; break; }
                    _settings = _settings with { Case = next };
                    line = $"Case set to {CaseSetupRules.Model(next).Name} ({next.Template})";
                    break;
                }
                case SetCaseDesign c:
                {
                    var next = CaseSetupRules.WithDesign(_settings.Case, c.Design, out var why);
                    if (next is null) { invalid = why; break; }
                    _settings = _settings with { Case = next };
                    line = $"Case set to an AI model: {c.Design.CaseName} ({c.Design.Mounts.Count} fan positions)";
                    break;
                }
                case SetRadiatorSides c:
                {
                    var next = CaseSetupRules.WithBothSides(_settings.Case, c.Both, out var why);
                    if (next is null) { invalid = why; break; }
                    _settings = _settings with { Case = next };
                    line = c.Both ? "Radiator set to have fans on both sides" : "Radiator set to have fans on one side";
                    break;
                }
                case SetFanSlot c:
                {
                    var next = CaseSetupRules.WithSlot(_settings.Case, c.FanKey, c.Slot, out var why);
                    if (next is null) { invalid = why; break; }
                    _settings = _settings with { Case = next };
                    line = string.IsNullOrEmpty(c.Slot) ? $"Fan {c.FanKey} taken out of its case slot" : $"Fan {c.FanKey} placed in case slot {c.Slot}";
                    break;
                }
                case CloseFanApp or SetFanAppAutoClose when KnownFanApps.Find(command is CloseFanApp x ? x.AppId : ((SetFanAppAutoClose)command).AppId) is null:
                    invalid = "unknown fan app";
                    break;
                case CloseFanApp c:
                    // Queued even when the app is not running (the guard then finds nothing); the engine closes nothing itself.
                    if (!_fanAppCloses.Contains(c.AppId)) _fanAppCloses.Add(c.AppId);
                    save = false;
                    line = $"Asked to close {KnownFanApps.Find(c.AppId)?.Name ?? c.AppId}";
                    break;
                case SetFanAppAutoClose c:
                {
                    var wasOn = _settings.AutoClose.Contains(c.AppId);
                    if (wasOn == c.On) { save = false; break; }
                    _settings = _settings with { AutoCloseApps = [.. _settings.AutoClose.Where(i => i != c.AppId), .. c.On ? [c.AppId] : Array.Empty<string>()] };
                    line = c.On ? $"Gust will close {KnownFanApps.Find(c.AppId)?.Name ?? c.AppId} whenever it runs (the user chose this)"
                                : $"Gust leaves {KnownFanApps.Find(c.AppId)?.Name ?? c.AppId} alone again";
                    break;
                }
                case MaxNow c:
                    _maxNow = c.On;
                    save = false; // not saved across restarts
                    line = c.On ? "Max now on" : "Max now off";
                    break;
                default: // getHistory: the service answers it through GetHistoryWithColumns()
                    save = false;
                    break;
            }
        }
        if (invalid is not null)
        {
            _log.Error($"Ignored {name}: {invalid}");
            return;
        }
        if (line is not null) _log.Info(line);
        if (save) SaveSettings();
    }

    /// <summary>
    /// Test hook: replaces the settings in memory (not validated, not saved), and the handed-over set with them. The safety
    /// monitor's present set is left as it was.
    /// </summary>
    internal void SetSettingsForTest(GustSettings s)
    {
        ArgumentNullException.ThrowIfNull(s);
        lock (_lock)
        {
            _settings = s;
            PublishHandedOver(s);
        }
    }

    // ---- Outputs ----

    public State BuildState()
    {
        lock (_lock)
        {
            var stuck = _monitor.Stuck;
            var stalled = _monitor.StalledFans.ToHashSet();
            var entries = Entries;
            var controllers = entries.Select(e => new ControllerState(
                e.Key, e.Info.ProductId, e.Info.Family, e.Info.Tested, e.Gone,
                !e.Gone && stuck.Contains(e.Key),
                e.Fans.Select(fan =>
                {
                    var port = fan.Key.Index;
                    _readings.TryGetValue((e.Key, port), out var r);
                    var controlled = IsControlled(e.Source, fan);
                    // Target: the last speed sent (for a releasing fan too: its last group speed, or 100 once forced or a release failed); 100 when none yet.
                    return new PortState(port, r?.Rpm, r?.SpeedPercent, controlled ? _targets.GetValueOrDefault((e.Key, port), FullSpeed) : FullSpeed,
                        NoFanLocked(e, fan), stalled.Contains((e.Key, port)), controlled,
                        fan.Name, fan.Capabilities.HasFlag(FanCapabilities.SetSpeed), controlled && _otherWriter.Contains((e.Key, port)),
                        controlled && IsReleasing(e.Source, fan));
                }).ToList(), e.Source.Id)).ToList();

            // Each group's present fans (controlled or not), and the highest target among its present controlled fans.
            var fanKeys = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var highest = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var e in entries)
            {
                if (e.Gone) continue;
                foreach (var fan in e.Fans)
                {
                    var id = GroupOfLocked(e.Source.Kind, fan).Id;
                    if (!fanKeys.TryGetValue(id, out var keys)) fanKeys[id] = keys = [];
                    keys.Add(fan.Key.ToString());
                    if (!IsControlled(e.Source, fan)) continue;
                    if (IsReleasing(e.Source, fan)) continue; // not run at the group speed
                    var target = _targets.GetValueOrDefault((e.Key, fan.Key.Index), FullSpeed);
                    highest[id] = highest.TryGetValue(id, out var h) ? Math.Max(h, target) : target;
                }
            }
            var groups = _settings.Groups.Select(g => new GroupState(
                g.Id, g.Name, g.Kind, g.Mode, g.ManualSpeed, [.. g.Curve], g.Input, FanFloors.For(g.Kind),
                highest.TryGetValue(g.Id, out var t) ? t : _groupSpeeds.GetValueOrDefault(g.Id, FullSpeed),
                _groupInputMissing.Contains(g.Id),
                fanKeys.TryGetValue(g.Id, out var k) ? k : [])).ToList();

            return new State(
                MessageCodec.ProtocolVersion,
                _cpuAvg.Value, _gpuAvg.Value,
                _temps?.PawnIoMissing ?? false, _temps?.BoardFansAvailable ?? false, _temps?.BoardFans ?? [],
                controllers, groups, _maxNow, _settings.Lighting,
                AlarmTextsLocked(), FanAppsLocked(), ReadingStatesLocked(), _settings.Case,
                [.. _settings.GroupLooks.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => new KeyedLighting(kv.Key, kv.Value))],
                [.. _settings.FanLooks.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => new KeyedLighting(kv.Key, kv.Value))]);
        }
    }

    /// <summary>Under _lock. Every reading column with its fresh value (null when none), in column order.</summary>
    private List<ReadingState> ReadingStatesLocked()
    {
        var values = ReadingValuesLocked();
        return [.. _readingSeries.Items.Select((r, i) => new ReadingState(r.Key, r.Name, values[i]))];
    }

    /// <summary>The running apps, plus any app set to close on its own (running or not), in the list's order.</summary>
    private List<FanAppState> FanAppsLocked()
    {
        var autoClose = _settings.AutoClose;
        var running = _runningFanApps.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        return [.. KnownFanApps.All.Where(a => running.Contains(a.Id) || autoClose.Contains(a.Id))
            .Select(a => new FanAppState(a.Id, a.Name, running.Contains(a.Id), autoClose.Contains(a.Id)))];
    }

    /// <summary>Called by the service's guard every 2 s with the known fan apps that are running now.</summary>
    public void SetRunningFanApps(IReadOnlyList<KnownFanApp> running)
    {
        ArgumentNullException.ThrowIfNull(running);
        lock (_lock) _runningFanApps = [.. running];
    }

    /// <summary>The ids of the apps the user asked to close once (<see cref="CloseFanApp"/>); the queue is cleared.</summary>
    public IReadOnlyList<string> TakeFanAppCloses()
    {
        lock (_lock)
        {
            var ids = _fanAppCloses.ToList();
            _fanAppCloses.Clear();
            return ids;
        }
    }

    /// <summary>A snapshot of the ids the user set to close on their own.</summary>
    public IReadOnlyCollection<string> AutoCloseFanApps
    {
        get { lock (_lock) return [.. _settings.AutoClose]; }
    }

    /// <summary>The history with its column names (readings, groups), for the pipe's history reply.</summary>
    public (IReadOnlyList<HistorySample> Samples, IReadOnlyList<SeriesInfo> Readings, IReadOnlyList<SeriesInfo> Groups) GetHistoryWithColumns()
    {
        lock (_lock) return (_history.Snapshot(), _readingSeries.Snapshot(), _groupSeries.Snapshot());
    }

    /// <summary>
    /// One temperature-log row as of now: the control temperatures (none when older than 10 s), every reading of the latest snapshot
    /// (its value none when the snapshot is older than 10 s), and every group's target speed and average rpm.
    /// </summary>
    public TempLogRow LogRow()
    {
        lock (_lock)
        {
            var now = _clock.Now;
            var fresh = _readingsAt is { } at && now - at <= GroupInputStaleAfter;
            var readings = (_temps?.Readings ?? []).Select(r => r with { C = fresh ? Finite(r.C) : null }).ToList();
            var state = BuildState();
            var rpm = GroupAverages.From(state);
            var groups = state.Groups.Select(g => new TempLogGroup(g.Id, g.Name, g.TargetPercent, rpm.GetValueOrDefault(g.Id))).ToList();
            return new TempLogRow(_clock.UtcNow, _cpuAvg.Value, _gpuAvg.Value, readings, groups);
        }
    }

    /// <summary>
    /// Under _lock. One history sample: CPU and GPU (10 s averages), every reading column's 10 s average (none when it has no read at
    /// most 10 s old), and each group's average rpm (<see cref="GroupAverages"/>) and speed, by group column.
    /// </summary>
    private HistorySample HistorySampleLocked(double? cpu, double? gpu)
    {
        var state = BuildState();
        var rpm = GroupAverages.From(state);
        foreach (var g in state.Groups) _groupSeries.Column(g.Id, g.Name);
        var groupRpm = new int[_groupSeries.Items.Count];
        var groupPercent = new int?[_groupSeries.Items.Count];
        foreach (var g in state.Groups)
            if (_groupSeries.Find(g.Id) is { } col)
            {
                groupRpm[col] = rpm.GetValueOrDefault(g.Id);
                groupPercent[col] = g.TargetPercent;
            }
        return new HistorySample(_clock.UtcNow, cpu, gpu, groupRpm, ReadingValuesLocked(), groupPercent);
    }

    /// <summary>Under _lock. One value per reading column: its 10 s average (none when it has no finite read at most 10 s old).</summary>
    private double?[] ReadingValuesLocked()
    {
        var items = _readingSeries.Items;
        var values = new double?[items.Count];
        for (var i = 0; i < items.Count; i++)
            values[i] = _readingAvgs.TryGetValue(items[i].Key, out var avg) ? avg.Value : null;
        return values;
    }

    /// <summary>
    /// Renders one frame of the current look per LED count and submits it to every lit, controlled fan (Lighting, with LEDs) of every
    /// present controller; a left-alone fan gets no frame. No-op after the final fail-safe.
    /// </summary>
    public void SubmitLightingFrame(TimeSpan t)
    {
        if (Final) return;
        var frames = new Dictionary<(LightingSettings, int), Rgb[]>();
        foreach (var e in Entries)
        {
            if (e.Gone || e.Controller is null) continue;
            if (Final) return;
            foreach (var fan in e.Fans)
            {
                if (!fan.Capabilities.HasFlag(FanCapabilities.Lighting) || fan.Leds <= 0 || !IsControlled(e.Source, fan)) continue;
                LightingSettings look;
                lock (_lock) look = LookOfLocked(e.Source.Kind, fan);
                if (!frames.TryGetValue((look, fan.Leds), out var leds))
                {
                    leds = new Rgb[fan.Leds];
                    EffectRenderer.Render(look, t, leds);
                    frames[(look, fan.Leds)] = leds;
                }
                e.Controller.SubmitLighting(fan.Key.Index, leds);
            }
        }
    }

    /// <summary>Under _lock. The fan's look: its own, else its group's, else "All fans" (spec §2.7).</summary>
    private LightingSettings LookOfLocked(FanSourceKind kind, FanDescriptor fan) =>
        LightingLooks.For(_settings, fan.Key.ToString(), GroupOfLocked(kind, fan).Id);

    /// <summary>
    /// For the lighting loop: a short text that changes whenever any look changes, and whether any look a lit fan could show is
    /// animated (then frames go out at the governor's rate).
    /// </summary>
    public (string Signature, bool Animated) LightingSignature()
    {
        lock (_lock)
        {
            var looks = new[] { _settings.Lighting }.Concat(_settings.GroupLooks.Values).Concat(_settings.FanLooks.Values).ToList();
            var signature = string.Join(';', new[] { Describe(_settings.Lighting) }
                .Concat(_settings.GroupLooks.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"g:{kv.Key}={Describe(kv.Value)}"))
                .Concat(_settings.FanLooks.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"f:{kv.Key}={Describe(kv.Value)}"))
                // A fan moved to another group can change its look with no look changing.
                .Concat(_settings.Assignments.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"a:{kv.Key}={kv.Value}")));
            return (signature, looks.Any(l => EffectRenderer.IsAnimated(l.Effect)));
        }
    }

    private static string Describe(LightingSettings l) =>
        $"{l.Effect}, colour {l.Color.R},{l.Color.G},{l.Color.B}, brightness {l.BrightnessPercent}%, speed {l.Speed}";

    /// <summary>Test hook: holds the engine's lock until disposed (on the same thread).</summary>
    internal IDisposable HoldLockForTest()
    {
        Monitor.Enter(_lock);
        return new LockRelease(_lock);
    }

    private sealed class LockRelease(object gate) : IDisposable
    {
        private bool _released;

        public void Dispose()
        {
            if (_released) return;
            _released = true;
            Monitor.Exit(gate);
        }
    }

    // ---- Tick internals ----

    /// <summary>
    /// Under _lock. Records the readings, decides each group's speed and each controlled fan's target, and returns the writes to
    /// make; log lines go to <paramref name="logs"/>. A left-alone fan is read for display only: it is not reported to the safety
    /// monitor (no alarms for it) and never written.
    /// </summary>
    private List<(IFanController Controller, string Key, int Port, int Percent)> DecideLocked(
        ControllerEntry[] present, Dictionary<(string Key, int Port), FanReading?>? readings, List<LogOp> logs)
    {
        var now = _clock.Now;
        UpdateLatchLocked(now, logs);

        if (readings is not null)
            foreach (var e in present)
                foreach (var fan in e.Fans)
                {
                    var k = (e.Key, fan.Key.Index);
                    if (!readings.TryGetValue(k, out var reading)) continue;
                    _readings[k] = reading;
                    if (reading is not { } r)
                    {
                        _otherWriter.Remove(k); // no reading: nothing shows another app writing it now
                        continue;
                    }
                    if (IsControlled(e.Source, fan) && !IsReleasing(e.Source, fan)) _monitor.ReportFan(e.Key, r, _targets.GetValueOrDefault(k, FullSpeed));
                    else if (r.Rpm > 0) _leftAloneSpun.Add(k); // left alone, or being given back: display only
                }
        foreach (var e in present)
        {
            if (IsWatched(e)) _monitor.ReportRoundTrip(e.Key, e.Controller?.LastGoodRoundTrip, e.Controller?.IsStuck ?? false);
            if (e.Controller is not null && !IsStuck(e, now)) logs.Add(new LogOp(LogKind.ClearOnce, "", "reopen:" + e.Key)); // the stuck run is over
        }

        // The 10 s averages (finite or null) are shown, logged and drive the groups; the emergency rule also sees the latest raw
        // reads for its backstop and its not-a-number rule.
        var cpu = _cpuAvg.Value;
        var gpu = _gpuAvg.Value;
        _emergency.Update(cpu, gpu, _temps?.CpuPackageC, _temps?.GpuCoreC);

        // Each group's speed. An input is missing when it has had no finite reading since start or resume, or its last one is
        // older than 10 s; an Auto group with a missing input pushes nothing into its smoother and runs at 100%.
        var cpuInput = cpu;
        var gpuInput = gpu;
        var groupSpeeds = new Dictionary<string, int>(StringComparer.Ordinal);
        var inputMissing = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in _settings.Groups)
        {
            if (groupSpeeds.ContainsKey(g.Id)) continue; // (validated settings never repeat an id)
            var temp = g.Input switch
            {
                GroupInput.Cpu => cpuInput,
                GroupInput.Gpu => gpuInput,
                _ => Hotter(cpuInput, gpuInput),
            };
            var auto = g.Mode == FanMode.Auto;
            int? curveSpeed = null;
            if (auto && temp is { } t) curveSpeed = SmootherLocked(g.Id).Push(new FanCurve(g.Curve).SpeedFor(t));
            if (auto && temp is null) inputMissing.Add(g.Id);
            groupSpeeds[g.Id] = GroupPolicy.Speed(new GroupPolicyInput(g.Mode, g.ManualSpeed, curveSpeed, auto && temp is null, FanFloors.For(g.Kind)));
        }

        var notObeying = _monitor.NotObeying;
        var input = new PolicyInput(
            _maxNow, _emergency.Active, _monitor.AllFansFailSafe, Latched, _trayHold, _pipeHold,
            _monitor.GoneWithFans, _monitor.Stuck, notObeying, present.Select(e => e.Key).ToList(),
            present.Where(e => e.Source.Kind != FanSourceKind.UsbController && IsWatched(e)).Select(e => e.Key).ToHashSet(StringComparer.Ordinal));
        var forced = SpeedPolicy.ForcedFull(input);
        _forcedLastTick = forced;

        var writes = new List<(IFanController, string, int, int)>();
        var controlledTargets = new List<(GroupSettings Group, int Target)>(); // every present controlled fan
        var anyChange = false;
        foreach (var e in present)
        {
            foreach (var fan in e.Fans)
            {
                var port = fan.Key.Index;
                if (!IsControlled(e.Source, fan)) // left alone: read, never written
                {
                    _targets.Remove((e.Key, port));
                    _dirty.Remove((e.Key, port));
                    _otherWriter.Remove((e.Key, port));
                    continue;
                }
                var releasing = IsReleasing(e.Source, fan);
                var releaseFailed = releasing && _releaseFailed.Contains(fan.Key.ToString());
                if (releasing && !releaseFailed && !forced.Contains(e.Key))
                {
                    // Being given back, no fail-safe holds its device, and no release has failed yet: no write (the tick's release step
                    // hands it back). Its target and due flag stay as they were: the last speed really sent, so a later 100% (fail-safe or a
                    // failed release) is a change and is written.
                    _otherWriter.Remove((e.Key, port));
                    continue;
                }
                var group = GroupOfLocked(e.Source.Kind, fan);
                var groupSpeed = groupSpeeds.TryGetValue(group.Id, out var speed) ? speed : FullSpeed;
                // A releasing fan here is forced or its release failed (the board keeps it in software mode): 100%, never a group speed.
                var target = forced.Contains(e.Key) || releasing ? FullSpeed : GroupPolicy.FanSpeed(groupSpeed, FanFloors.Effective(group.Kind, fan.MinPercent));
                controlledTargets.Add((group, target));
                var changed = !_targets.TryGetValue((e.Key, port), out var old) || old != target;
                anyChange |= changed;
                _targets[(e.Key, port)] = target;
                if (e.Controller is null) continue; // listed but not opened: nothing to write to yet
                var mismatchKey = $"mismatch:{e.Key}:{port}";
                var write = changed || _dirty.Contains((e.Key, port));
                if (changed)
                {
                    logs.Add(new LogOp(LogKind.ClearOnce, "", mismatchKey));
                    _otherWriter.Remove((e.Key, port));
                }
                else if (readings is not null && readings.TryGetValue((e.Key, port), out var reading) && reading is { } r)
                {
                    if (_monitor.NeedsRewrite(r.SpeedPercent, target))
                    {
                        write = true;
                        if (e.Source.Kind == FanSourceKind.UsbController)
                            logs.Add(new LogOp(LogKind.Once, $"Controller {e.Key} port {port} reports {r.SpeedPercent}%, target {target}%; rewriting", mismatchKey));
                        else
                        {
                            _otherWriter.Add((e.Key, port));
                            logs.Add(new LogOp(LogKind.Once,
                                $"Fan {fan.Key} reports {r.SpeedPercent}%, target {target}%; another app may be writing this fan; rewriting", mismatchKey));
                        }
                    }
                    else
                    {
                        logs.Add(new LogOp(LogKind.ClearOnce, "", mismatchKey));
                        _otherWriter.Remove((e.Key, port));
                    }
                }
                if (write) writes.Add((e.Controller, e.Key, port, target));
            }
        }

        _groupSpeeds = groupSpeeds;
        _groupInputMissing = inputMissing;
        var withFans = controlledTargets.Select(f => f.Group.Id).ToHashSet(StringComparer.Ordinal);
        _groupInputAlarms = _settings.Groups.Where(g => inputMissing.Contains(g.Id) && withFans.Contains(g.Id))
            .DistinctBy(g => g.Id).Select(g => (g.Id, g.Name)).ToList();

        if (anyChange && controlledTargets.Count > 0)
        {
            var modes = controlledTargets.Select(f => f.Group.Mode).Distinct().ToList();
            var modeText = modes.Count > 1 ? "Mixed" : modes[0] == FanMode.Auto ? "Auto" : "Manual";
            // A value whose latest read failed is logged as n/a, not as its average, so the line shows which sensor failed.
            var cpuShown = IsReading(_temps?.CpuPackageC) ? cpu : null;
            var gpuShown = IsReading(_temps?.GpuCoreC) ? gpu : null;
            logs.Add(new LogOp(LogKind.Info, TargetLine(SpeedPolicy.Reason(input, modeText), controlledTargets, _settings.Groups, cpuShown, gpuShown)));
        }

        // NotObeying for the lock-free heartbeat, as of this tick.
        var entries = Entries;
        if (entries.Any(e => e.NotObeying != (!e.Gone && notObeying.Contains(e.Key))))
            Publish(entries.Select(e => e with { NotObeying = !e.Gone && notObeying.Contains(e.Key) }).ToArray());

        AlarmChangesLocked(logs);

        if (_lastHistory is not { } h || now - h >= HistoryEvery)
        {
            _lastHistory = now;
            _history.Add(HistorySampleLocked(cpu, gpu));
        }
        return writes;
    }

    /// <summary>Under _lock. Each group has its own smoother (10 s window), made when first needed.</summary>
    private PeakHoldSmoother SmootherLocked(string groupId)
    {
        if (!_smoothers.TryGetValue(groupId, out var smoother)) _smoothers[groupId] = smoother = new PeakHoldSmoother(_clock, SmoothingWindow);
        return smoother;
    }

    /// <summary>
    /// Under _lock. The fan's group: its assignment when that group exists; else, for a fan that is likely a pump, the pump group
    /// (or the first pump-kind group); else its source kind's default group (USB controller and motherboard fans: case; graphics card
    /// fans: gpu), else the case group.
    /// </summary>
    private GroupSettings GroupOfLocked(FanSourceKind kind, FanDescriptor fan)
    {
        if (_settings.Assignments.TryGetValue(fan.Key.ToString(), out var id) && FindGroupLocked(id) is { } assigned) return assigned;
        if (fan.LikelyPump
            && (FindGroupLocked(GustSettings.PumpId) is { Kind: GroupKind.Pump } p ? p : _settings.Groups.FirstOrDefault(g => g.Kind == GroupKind.Pump)) is { } pump)
            return pump;
        var fallback = kind == FanSourceKind.GraphicsCard ? GustSettings.GpuId : GustSettings.CaseId;
        return FindGroupLocked(fallback) ?? FindGroupLocked(GustSettings.CaseId) ?? GustSettings.Default.Group(GustSettings.CaseId);
    }

    /// <summary>
    /// Under _lock. The groups the global commands (setMode, setAllManual) change: every group that is not a pump group, except a
    /// graphics-card group with no present controlled fan (the default gpu group keeps its Auto default until a card is handed over).
    /// Case and custom groups are always changed, even while their controller is gone, so a returning controller follows the global
    /// value (as in v1). Must match <see cref="Tray.StateView.ControlGroups"/>.
    /// </summary>
    private Func<GroupSettings, bool> GlobalGroupFilterLocked()
    {
        var withFans = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in Entries)
        {
            if (e.Gone) continue;
            foreach (var fan in e.Fans)
                if (IsControlled(e.Source, fan) && !IsReleasing(e.Source, fan)) withFans.Add(GroupOfLocked(e.Source.Kind, fan).Id);
        }
        return g => g.Kind switch
        {
            GroupKind.Pump => false,
            GroupKind.Gpu => withFans.Contains(g.Id),
            _ => true,
        };
    }

    private GroupSettings? FindGroupLocked(string id) => _settings.Groups.FirstOrDefault(g => g.Id == id);

    private void UpdateGroupsLocked(Func<GroupSettings, bool> which, Func<GroupSettings, GroupSettings> change) =>
        _settings = _settings with { Groups = [.. _settings.Groups.Select(g => which(g) ? change(g) : g)] };

    /// <summary>Under _lock. Latched clears once control age ≤ 5 s and temperature age ≤ 10 s have both held continuously for 30 s.</summary>
    private void UpdateLatchLocked(TimeSpan now, List<LogOp> logs)
    {
        if (!Latched)
        {
            _latchOkSince = null;
            return;
        }
        if (ControlAge > LatchControlAge || TemperatureAge > LatchTemperatureAge)
        {
            _latchOkSince = null;
            return;
        }
        _latchOkSince ??= now;
        if (now - _latchOkSince.Value < LatchClearAfter) return;
        _latchOkSince = null;
        Volatile.Write(ref _latched, 0);
        logs.Add(new LogOp(LogKind.Info, "Latch cleared: control tick and temperatures normal for 30 s"));
    }

    /// <summary>
    /// Adds its log lines to <paramref name="logs"/>: the tick writes them after its speed writes.
    /// <para>
    /// Time budget: the 100% Urgent writes to a newly opened non-USB device with a controlled fan (heldNew) are awaited here, up to 2 s
    /// (<see cref="FailSafeWriteWait"/>), and that adds to this tick. With the 1 s per-request limit on the tick's reads and writes, the
    /// tick stays under the watchdog's 5 s latch (<see cref="LatchControlAge"/>); keep it so when adding any other await here. (The
    /// after-final writes below add up to 2 s more, but only once Final is set, when control age no longer matters.)
    /// </para>
    /// </summary>
    private async Task ReEnumerateAsync(List<LogOp> logs)
    {
        if (EnumerateQuietly(logs) is not { } listing) return; // every source failed: nothing changes
        // A source that failed to list keeps its devices as they are (not gone, not reopened) until it lists again.
        var kept = Entries.Where(e => !e.Gone && listing.FailedSources.Contains(e.Source.Id)).Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
        var listed = listing.Listed.Where(l => !kept.Contains(l.Info.Key)).ToList();
        var sourceOf = listed.ToDictionary(l => l.Info.Key, l => l.Source, StringComparer.Ordinal);
        var seen = listed.Select(l => l.Info.Key).Concat(kept).ToHashSet(StringComparer.Ordinal);
        var withHandle = Entries.Where(e => !e.Gone && e.Controller is not null).Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
        var (opened, failed) = Open(listed.Where(l => !withHandle.Contains(l.Info.Key)));

        var goneNow = new List<ControllerEntry>();
        ControllerEntry[] added, heldNew;
        lock (_lock)
        {
            var now = _clock.Now;
            var list = new List<ControllerEntry>();
            var changed = false;
            var goneWithFans = _monitor.GoneWithFans;
            foreach (var e in Entries)
            {
                if (!e.Gone && !seen.Contains(e.Key))
                {
                    goneNow.Add(e);
                    _openFailed.Remove(e.Key); // a failure to open after it comes back is news
                    // The time it went; a key already out of reach (gone with fans, never reopened) keeps its first one.
                    var wentAt = e.Controller is null && goneWithFans.Contains(e.Key) ? e.OpenedAt : now;
                    list.Add(e with { Gone = true, NotObeying = false, OpenedAt = wentAt });
                    RemoveTargetsLocked(e.Key); // written afresh if it comes back
                    _dirty.RemoveWhere(d => d.Key == e.Key);
                    _otherWriter.RemoveWhere(d => d.Key == e.Key);
                    changed = true;
                }
                else list.Add(e);
            }
            added = opened.Values.Select(c => NewEntry(sourceOf[c.Info.Key], c.Info, c, now, logs)).ToArray();
            foreach (var a in added)
            {
                Replace(list, a);
                // Re-apply everything when a controller appears (spec §8): a target recorded while it had no
                // handle was never written, so no target counts as already written.
                RemoveTargetsLocked(a.Key);
                _dirty.RemoveWhere(d => d.Key == a.Key);
                _otherWriter.RemoveWhere(d => d.Key == a.Key);
            }
            // A new device that is not a USB controller, with a controlled fan, gets 100% first (below), like a start. Held here,
            // after RemoveTargetsLocked, so the tick's next decision sees a change from 100 and writes the group speed.
            heldNew = added.Where(a => a.Source.Kind != FanSourceKind.UsbController && a.Fans.Any(f => IsControlled(a.Source, f))).ToArray();
            foreach (var a in heldNew) HoldAtFullSpeedLocked(a);
            foreach (var info in failed.Keys)
            {
                // Listed but not opened: present and not gone. Its round-trip age counts from when it was first
                // seen (kept while it stays listed and unopened); a key that went gone with fans running counts
                // from when it went, so the tray covers it at once, and PresentKeysLocked keeps its all-fans cause.
                var i = list.FindIndex(x => x.Key == info.Key);
                if (i >= 0 && !list[i].Gone) continue;
                var since = i >= 0 && goneWithFans.Contains(info.Key) ? list[i].OpenedAt : now;
                Replace(list, NewEntry(sourceOf[info.Key], info, null, since, logs));
                changed = true;
            }
            changed |= added.Length > 0;
            if (changed)
            {
                Publish(list.ToArray());
                _monitor.ReportPresent(PresentKeysLocked(list));
            }
        }

        var heldResults = heldNew.Length > 0 ? await AwaitFullSpeedAsync(QueueFullSpeed(heldNew)).ConfigureAwait(false) : [];
        MarkUnacknowledged(heldResults);

        // Opening after final: Publish above was a full fence, so either EnterFinalFailSafeAsync saw these entries or we see Final.
        if (added.Length > 0 && Final)
        {
            foreach (var a in added) SealQuietly(a.Controller);
            await AwaitFullSpeedAsync(QueueFullSpeed(added)).ConfigureAwait(false);
        }

        var disposeErrors = new List<string>();
        foreach (var g in goneNow)
        {
            try { g.Controller?.Dispose(); }
            catch (Exception ex) { disposeErrors.Add($"Closing controller {g.Key} failed: {ex.Message}"); }
        }
        LogOpened(opened.Values, failed, logs);
        foreach (var a in heldNew)
        {
            var mine = heldResults.Where(r => r.Key == a.Key).ToList();
            var (acked, total) = Count(mine);
            logs.Add(new LogOp(LogKind.Info, $"Controller {a.Key} found with fans Gust controls: {acked} of {total} writes at 100% acknowledged{Missed(mine)}"));
        }
        foreach (var g in goneNow) logs.Add(new LogOp(LogKind.Info, $"Controller {g.Key} disconnected"));
        foreach (var line in disposeErrors) logs.Add(new LogOp(LogKind.Error, line));
    }

    /// <summary>
    /// Under _lock. The keys the safety monitor counts as present: every watched entry (<see cref="IsWatched"/>) not gone, except a
    /// key that went gone with fans running and is listed again without a handle. Its fans are still out of reach, so it stays an
    /// all-fans cause (GoneWithFans) until it opens. A key unopenable since start is present and covered as stuck. A device whose
    /// fans are all left alone is never present to the monitor, so it can never be stuck, gone with fans, or force a fan to 100%.
    /// </summary>
    private List<string> PresentKeysLocked(IEnumerable<ControllerEntry> entries)
    {
        var goneWithFans = _monitor.GoneWithFans;
        return entries.Where(e => !e.Gone && IsWatched(e) && (e.Controller is not null || !goneWithFans.Contains(e.Key))).Select(e => e.Key).ToList();
    }

    private static void Replace(List<ControllerEntry> list, ControllerEntry entry)
    {
        var i = list.FindIndex(x => x.Key == entry.Key);
        if (i >= 0) list[i] = entry;
        else list.Add(entry);
    }

    /// <summary>
    /// Lists the devices of every source, in source order; its log lines go to <paramref name="logs"/> (FileLog's ClearOnce takes the
    /// file lock too). A source that throws is logged once per failure run and contributes nothing; the others go on. A key listed twice
    /// keeps the first: within one source silently (as v1), across sources with one error line per key. Null only when every source threw.
    /// </summary>
    private (List<(IFanSource Source, ControllerInfo Info)> Listed, HashSet<string> FailedSources)? EnumerateQuietly(List<LogOp> logs)
    {
        var listed = new List<(IFanSource Source, ControllerInfo Info)>();
        var failedSources = new HashSet<string>(StringComparer.Ordinal);
        var owner = new Dictionary<string, IFanSource>(StringComparer.Ordinal);
        foreach (var source in _sources)
        {
            IReadOnlyList<ControllerInfo> infos;
            try
            {
                infos = source.Enumerate() ?? [];
                logs.Add(new LogOp(LogKind.ClearOnce, "", "enumerate:" + source.Id));
            }
            catch (Exception ex)
            {
                logs.Add(new LogOp(LogKind.Once, $"Listing controllers failed: {ex.Message}; retrying every 5 s", "enumerate:" + source.Id));
                failedSources.Add(source.Id);
                continue;
            }
            foreach (var info in infos)
            {
                if (info is null) continue;
                if (owner.TryGetValue(info.Key, out var first))
                {
                    if (!ReferenceEquals(first, source) && FirstLog("duplicate:" + info.Key))
                        logs.Add(new LogOp(LogKind.Error, $"Device key {info.Key} is reported by two sources ({first.Id}, {source.Id}); ignoring the one from {source.Id}"));
                    continue;
                }
                owner[info.Key] = source;
                listed.Add((source, info));
            }
        }
        if (_sources.Count > 0 && failedSources.Count == _sources.Count) return null;
        return (listed, failedSources);
    }

    /// <summary>True the first time <paramref name="key"/> is seen, so its error line is logged once.</summary>
    private bool FirstLog(string key)
    {
        lock (_loggedOnce) return _loggedOnce.Add(key);
    }

    /// <summary>
    /// Opens each controller with init. A failed open (IOException from the real discovery) is never fatal:
    /// the key is returned in failed with its message, and retried at the next re-enumeration. Logs nothing:
    /// the caller logs after its fail-safe work (<see cref="LogOpened"/>).
    /// </summary>
    private static (Dictionary<string, IFanController> Opened, Dictionary<ControllerInfo, string> Failed) Open(
        IEnumerable<(IFanSource Source, ControllerInfo Info)> devices)
    {
        var opened = new Dictionary<string, IFanController>(StringComparer.Ordinal);
        var failed = new Dictionary<ControllerInfo, string>();
        foreach (var (source, info) in devices)
        {
            try { opened[info.Key] = source.Open(info, sendInit: true); }
            catch (Exception ex) { failed[info] = ex.Message; }
        }
        return (opened, failed);
    }

    /// <summary>Connected lines, and "could not open" once per failure run, added to <paramref name="logs"/>.</summary>
    private void LogOpened(IEnumerable<IFanController> opened, Dictionary<ControllerInfo, string> failed, List<LogOp> logs)
    {
        var firstFailures = new List<(string Key, string Message)>();
        var connected = opened.ToList();
        lock (_lock)
        {
            foreach (var c in connected) _openFailed.Remove(c.Info.Key);
            foreach (var (info, message) in failed) if (_openFailed.Add(info.Key)) firstFailures.Add((info.Key, message));
        }
        foreach (var c in connected)
            logs.Add(new LogOp(LogKind.Info, $"Controller {c.Info.Key} connected ({c.Info.Family}, 0x{c.Info.ProductId:X4}, {(c.Info.Tested ? "tested" : "untested")})"));
        foreach (var (key, message) in firstFailures) logs.Add(new LogOp(LogKind.Error, $"Could not open controller {key}: {message}; retrying every 5 s"));
    }

    private static async Task<Dictionary<(string Key, int Port), FanReading?>> ReadAllAsync(ControllerEntry[] present)
    {
        var reads = new List<(string Key, int Port, Task<FanReading?> Task)>();
        foreach (var e in present)
        {
            if (e.Controller is null) continue;
            foreach (var fan in e.Fans)
                if (fan.Capabilities.HasFlag(FanCapabilities.Read))
                    reads.Add((e.Key, fan.Key.Index, e.Controller.ReadFanAsync(fan.Key.Index, RequestPriority.Fan, CancellationToken.None)));
        }
        await Task.WhenAll(reads.Select(r => r.Task)).ConfigureAwait(false);
        return reads.ToDictionary(r => (r.Key, r.Port), r => r.Task.Result);
    }

    /// <summary>
    /// Lock-free. Queues 100% Urgent to every controlled fan (<see cref="IsControlled"/>) of every present, opened entry, all at once.
    /// No retry, no throttle: the queue's Urgent rules apply. A fan left alone is never written, not even here.
    /// </summary>
    private List<FullSpeedWrite> QueueFullSpeed(IEnumerable<ControllerEntry> entries)
    {
        var writes = new List<FullSpeedWrite>();
        foreach (var e in entries)
        {
            if (e.Gone || e.Controller is null) continue;
            foreach (var fan in e.Fans)
            {
                if (!IsControlled(e.Source, fan)) continue;
                var port = fan.Key.Index;
                Task<SpeedWrite> w;
                try { w = e.Controller.SetSpeedExplainedAsync(port, FullSpeed, RequestPriority.Urgent, CancellationToken.None); }
                catch (Exception ex) { w = Task.FromResult(new SpeedWrite(false, $"error: {ex.Message}")); }
                _ = w.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default); // observed
                writes.Add(new FullSpeedWrite(e.Key, port, w));
            }
        }
        return writes;
    }

    /// <summary>
    /// Each USB controller write, tried once more as soon as it comes back not acknowledged. Every first write is already queued, so a
    /// second one never goes ahead of them. One still waiting after <see cref="SecondTryLimit"/> is not sent.
    /// </summary>
    private static List<FullSpeedWrite> WithSecondTry(ControllerEntry[] entries, List<FullSpeedWrite> writes)
    {
        var usb = entries.Where(e => !e.Gone && e.Controller is not null && e.Source.Kind == FanSourceKind.UsbController)
            .ToDictionary(e => e.Key, e => e.Controller!, StringComparer.Ordinal);
        var limit = new CancellationTokenSource(SecondTryLimit).Token;
        return [.. writes.Select(w => usb.TryGetValue(w.Key, out var c) ? w with { Task = SecondTryAsync(c, w, limit) } : w)];
    }

    /// <summary>Acknowledged on the second try: <see cref="SpeedWrite.Why"/> keeps the first one's reason, for the log.</summary>
    private static async Task<SpeedWrite> SecondTryAsync(IFanController controller, FullSpeedWrite write, CancellationToken limit)
    {
        var first = await Outcome(write.Task).ConfigureAwait(false);
        if (first.Acked) return first;
        var why = first.Why ?? NoReason;
        if (limit.IsCancellationRequested) return new SpeedWrite(false, $"{why}; no time for a second try");
        SpeedWrite second;
        try { second = await Outcome(controller.SetSpeedExplainedAsync(write.Port, FullSpeed, RequestPriority.Urgent, limit)).ConfigureAwait(false); }
        catch (Exception ex) { second = new SpeedWrite(false, $"error: {ex.Message}"); }
        if (second.Acked) return new SpeedWrite(true, why);
        var again = second.Why ?? NoReason;
        return new SpeedWrite(false, again == why ? $"{why}, twice" : $"{why}; second try: {again}");
    }

    /// <summary>Never faults, and never continues on the caller's thread.</summary>
    private static async Task<SpeedWrite> Outcome(Task<SpeedWrite> write)
    {
        await ((Task)write).ConfigureAwait(ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.SuppressThrowing);
        return write.IsCompletedSuccessfully ? write.Result
            : new SpeedWrite(false, write.IsFaulted ? $"error: {write.Exception!.GetBaseException().Message}" : "cancelled");
    }

    private const string NoReason = "no reason given";

    /// <summary>For the log: empty, or "; on the second try: key port 3 (why the first one missed)".</summary>
    private static string SecondTries(List<FullSpeedResult> results) => Named("on the second try", results.Where(r => r.Acked && r.Why is not null));

    /// <summary>Awaits queued 100% writes together, up to 2 s; one result per write (not finished in time counts as not acknowledged).</summary>
    private static async Task<List<FullSpeedResult>> AwaitFullSpeedAsync(List<FullSpeedWrite> writes)
    {
        try { await Task.WhenAll(writes.Select(w => w.Task)).WaitAsync(FailSafeWriteWait).ConfigureAwait(false); }
        catch (Exception) { /* timed out or a write failed: counted below */ }
        return writes.Select(Result).ToList();
    }

    private static FullSpeedResult Result(FullSpeedWrite w)
    {
        var t = w.Task;
        if (!t.IsCompleted) return new(w.Key, w.Port, false, $"not finished within {FailSafeWriteWait.TotalSeconds:0} s");
        if (t.IsCompletedSuccessfully) return new(w.Key, w.Port, t.Result.Acked, t.Result.Why);
        return new(w.Key, w.Port, false, t.IsFaulted ? $"error: {t.Exception!.GetBaseException().Message}" : "cancelled");
    }

    private static (int Acked, int Total) Count(List<FullSpeedResult> results) =>
        (results.Count(r => r.Acked), results.Count);

    /// <summary>
    /// For the log: empty when every write was acknowledged, else "; not acknowledged: key port 3 (why); key ports 1, 2 (why)",
    /// one group per controller and reason.
    /// </summary>
    private static string Missed(List<FullSpeedResult> results) => Named("not acknowledged", results.Where(r => !r.Acked));

    private static string Named(string what, IEnumerable<FullSpeedResult> results)
    {
        var groups = results
            .GroupBy(r => (r.Key, Why: OneLine(r.Why ?? NoReason)))
            .Select(g => $"{g.Key.Key} {(g.Count() == 1 ? "port" : "ports")} {string.Join(", ", g.Select(r => r.Port))} ({g.Key.Why})")
            .ToList();
        return groups.Count == 0 ? "" : $"; {what}: " + string.Join("; ", groups);
    }

    /// <summary>A reason can carry an exception's own line breaks; a log entry is one line.</summary>
    private static string OneLine(string text) => string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>A 100% write that was not acknowledged leaves its port due, so the next tick writes it again.</summary>
    private void MarkUnacknowledged(List<FullSpeedResult> results)
    {
        lock (_lock)
            foreach (var (key, port, acked, _) in results)
                if (!acked) _dirty.Add((key, port));
    }

    /// <summary>Under _lock. Back to the start-up fail-safe: no reading counts until a new one arrives (group inputs too).</summary>
    private void RearmLocked(TimeSpan now)
    {
        _monitor.Rearm();
        Volatile.Write(ref _tempRefTicks, now.Ticks);
        _temps = null;
        _cpuAvg.Reset();
        _gpuAvg.Reset();
        _readingAvgs.Clear();
        _lastFanRead = null;
    }

    /// <summary>
    /// Under _lock. The controller is about to get fail-safe 100% writes: each controlled fan's target is 100. Ports are left
    /// due until <see cref="MarkUnacknowledged"/> has the results; an acknowledged one is not written again.
    /// </summary>
    private void HoldAtFullSpeedLocked(ControllerEntry e)
    {
        foreach (var fan in e.Fans)
            if (IsControlled(e.Source, fan)) _targets[(e.Key, fan.Key.Index)] = FullSpeed;
        _dirty.RemoveWhere(d => d.Key == e.Key);
    }

    /// <summary>Under _lock. Forgets every fan target of the device.</summary>
    private void RemoveTargetsLocked(string key)
    {
        foreach (var k in _targets.Keys.Where(k => k.Key == key).ToList()) _targets.Remove(k);
    }

    /// <summary>
    /// Under _lock. Why a hand-over (or, with <paramref name="needPresent"/> false, a hand-back) of <paramref name="fanKey"/> is
    /// refused, or null. A USB controller fan is always controlled. A hand-over needs a present device with that fan and SetSpeed.
    /// </summary>
    private string? HandOverRefusalLocked(string fanKey, bool needPresent)
    {
        var found = false;
        foreach (var e in Entries)
        {
            if (e.Gone) continue;
            foreach (var fan in e.Fans)
            {
                if (fan.Key.ToString() != fanKey) continue;
                if (e.Source.Kind == FanSourceKind.UsbController) return $"fan {fanKey} is a USB controller fan: Gust always controls it";
                found |= fan.Capabilities.HasFlag(FanCapabilities.SetSpeed);
            }
        }
        return needPresent && !found ? $"no present fan {fanKey} that Gust can set" : null;
    }

    /// <summary>
    /// Under _lock. A fan handed back is no longer watched: the safety monitor forgets its port (no stalled or not-obeying alarm), and its
    /// other-writer flag is cleared.
    /// </summary>
    private void ForgetFanLocked(string fanKey)
    {
        foreach (var e in Entries)
            foreach (var fan in e.Fans)
                if (fan.Key.ToString() == fanKey)
                {
                    _monitor.ForgetFan(e.Key, fan.Key.Index);
                    _otherWriter.Remove((e.Key, fan.Key.Index));
                }
    }

    /// <summary>
    /// Under _lock, after the handed-over set changed. A device that is no longer watched (its last controlled fan was handed back)
    /// is forgotten by the safety monitor, not counted as gone, so it raises no stuck or gone alarm; a newly watched one becomes
    /// present to it.
    /// </summary>
    private void RewatchLocked()
    {
        var entries = Entries;
        foreach (var e in entries)
            if (!IsWatched(e)) _monitor.Forget(e.Key);
        _monitor.ReportPresent(PresentKeysLocked(entries));
    }

    /// <summary>
    /// The tick's hand-back step, after its speed writes. Each releasing fan key (settings.Releasing) on a present, opened, releasable
    /// device that is not a USB controller, and that this tick's decision did not force to 100%, is released: every release sent at once
    /// (each request gives up by itself), each checked against Final and Latched right before it is sent; awaited outside the lock,
    /// results recorded under it. A key with no present device, or whose device a fail-safe holds, stays releasing. A success leaves
    /// Releasing, and the settings are saved after the lock is released.
    /// </summary>
    private async Task ReleasePendingAsync(ControllerEntry[] present, List<LogOp> logs)
    {
        var todo = new List<(string FanKey, string EntryKey, IReleasableFanController Controller, int Port)>();
        lock (_lock)
        {
            var forced = _forcedLastTick;
            foreach (var key in _settings.ReleasingKeys)
            {
                foreach (var e in present)
                {
                    if (e.Gone || e.Source.Kind == FanSourceKind.UsbController || e.Controller is not IReleasableFanController releasable) continue;
                    if (e.Fans.FirstOrDefault(f => f.Key.ToString() == key) is not { } fan) continue;
                    if (!forced.Contains(e.Key)) todo.Add((key, e.Key, releasable, fan.Key.Index)); // never hand back during a fail-safe
                    break;
                }
            }
        }
        if (todo.Count == 0) return;

        var sent = new List<(string FanKey, string EntryKey, int Port, Task<bool> Task)>();
        foreach (var (key, entryKey, controller, port) in todo)
        {
            if (Final || Latched) break; // never hand a fan back after the final fail-safe, nor while latched
            Task<bool> t;
            try { t = controller.ReleaseAsync(port, CancellationToken.None); }
            catch (Exception) { t = Task.FromResult(false); }
            sent.Add((key, entryKey, port, t));
        }
        try { await Task.WhenAll(sent.Select(x => x.Task)).ConfigureAwait(false); }
        catch (Exception) { /* a faulted release counts as failed below */ }

        var save = false;
        lock (_lock)
        {
            foreach (var (key, entryKey, port, t) in sent)
            {
                var ok = t.IsCompletedSuccessfully && t.Result;
                var still = _settings.ReleasingKeys.Contains(key); // false when it was handed over again meanwhile
                if (ok && still)
                {
                    _settings = _settings with { Releasing = [.. _settings.ReleasingKeys.Where(k => k != key)] };
                    _releaseFailed.Remove(key);
                    ForgetFanLocked(key);
                    save = true;
                    logs.Add(new LogOp(LogKind.ClearOnce, "", "release:" + key));
                    logs.Add(new LogOp(LogKind.Info, $"Fan {key} is given back to its own control; if it does not return to its own speed, restart the PC"));
                }
                else if (ok)
                {
                    // Handed over again while the release was in flight: the board has it back, but the engine still holds its old
                    // target. Due, so the next tick writes its group speed (a left-alone fan's due flag is dropped by the decision).
                    _dirty.Add((entryKey, port));
                }
                else if (!ok && still)
                {
                    // The header stays in software mode at its last speed, and reads may still work (the board never turns stuck):
                    // the next decision writes it 100% until a release succeeds or it is handed over again.
                    _releaseFailed.Add(key);
                    logs.Add(new LogOp(LogKind.Once, $"Could not give fan {key} back to its own control; holding it at 100% and retrying every second", "release:" + key));
                }
            }
            if (save)
            {
                PublishHandedOver(_settings);
                RewatchLocked(); // a device with no controlled fan left is no longer watched
            }
        }
        if (save) SaveSettings(); // outside the lock (file I/O); like the tick's log lines, after its speed writes
    }

    /// <summary>
    /// Lock-free readers see the new handed-over and releasing sets whole. Called under _lock (or before the first entry is published) when
    /// settings load, a hand-over command changes them, or a release succeeds.
    /// </summary>
    private void PublishHandedOver(GustSettings s)
    {
        Volatile.Write(ref _handedOver, new HashSet<string>(s.HandedOver, StringComparer.Ordinal));
        Volatile.Write(ref _releasing, new HashSet<string>(s.ReleasingKeys, StringComparer.Ordinal));
    }

    /// <summary>Under _lock. Replaces the controller array (full fence).</summary>
    private void Publish(ControllerEntry[] entries) => Interlocked.Exchange(ref _entries, entries);

    private ControllerEntry[] Entries => Volatile.Read(ref _entries);

    private static void SealQuietly(IFanController? c)
    {
        if (c is null) return;
        try { c.Seal(); }
        catch (Exception) { /* a disposed or broken controller cannot be written anyway */ }
    }

    private void SaveSettings()
    {
        lock (_saveLock)
        {
            GustSettings s;
            lock (_lock) s = _settings;
            try { _store.Save(s); }
            catch (Exception ex) { _log.Error($"Could not save settings: {ex.Message}"); }
        }
    }

    private void Emit(List<LogOp> logs)
    {
        foreach (var op in logs)
        {
            switch (op.Kind)
            {
                case LogKind.Info: _log.Info(op.Text); break;
                case LogKind.Error: _log.Error(op.Text); break;
                case LogKind.Once: _log.Once(op.OnceKey!, op.Text); break;
                case LogKind.ClearOnce: _log.ClearOnce(op.OnceKey!); break;
            }
        }
    }

    // ---- Alarms ----

    private const string WaitingKey = "waiting";

    /// <summary>
    /// Under _lock. Active alarm conditions by a stable key (texts with countdowns would change every second).
    /// Before any reading since start or resume, the all-fans hold is the normal start-up wait, not an alarm.
    /// </summary>
    private Dictionary<string, string> AlarmConditionsLocked()
    {
        var alarms = new Dictionary<string, string>(StringComparer.Ordinal);
        if (_monitor.AllFansFailSafe)
        {
            if (_temps is null) alarms[WaitingKey] = "Waiting for temperature readings";
            else alarms["temps"] = "Temperatures not fresh: all fans 100%";
        }
        if (_emergency.Active) alarms["emergency"] = "Emergency temperature: all fans 100%";
        foreach (var (id, name) in GroupInputAlarmsLocked()) alarms["groupinput:" + id] = GroupInputText(name);
        foreach (var k in _monitor.Stuck.Order(StringComparer.Ordinal)) alarms["stuck:" + k] = $"Controller {k} stopped answering";
        foreach (var k in _monitor.GoneWithFans.Order(StringComparer.Ordinal)) alarms["gone:" + k] = $"Controller {k} disconnected with fans running";
        foreach (var k in _monitor.NotObeying.Order(StringComparer.Ordinal)) alarms["notobeying:" + k] = $"Controller {k} not obeying speed";
        foreach (var (k, p) in _monitor.StalledFans) alarms[$"stalled:{k}:{p}"] = $"Fan stalled: {k} port {p}";
        return alarms;
    }

    private void AlarmChangesLocked(List<LogOp> logs)
    {
        var now = AlarmConditionsLocked();
        foreach (var (key, text) in now)
        {
            if (_activeAlarms.ContainsKey(key)) continue;
            logs.Add(key == WaitingKey ? new LogOp(LogKind.Info, text) : new LogOp(LogKind.Error, "Alarm: " + text));
        }
        foreach (var (key, text) in _activeAlarms)
        {
            if (now.ContainsKey(key)) continue;
            logs.Add(new LogOp(LogKind.Info, key == WaitingKey ? "Temperature readings arrived" : "Alarm cleared: " + text));
        }
        _activeAlarms = now;
    }

    /// <summary>
    /// Under _lock. Auto groups with a present controlled fan whose input was missing at the last tick. Not before the first reading
    /// since start or resume (the normal wait), and not while the all-fans fail-safe already has every fan at 100%.
    /// </summary>
    private IReadOnlyList<(string Id, string Name)> GroupInputAlarmsLocked() =>
        _temps is null || _monitor.AllFansFailSafe ? [] : _groupInputAlarms;

    private static string GroupInputText(string name) => $"Group {name}: its temperature input is not reading; its fans are at 100%";

    /// <summary>Under _lock. The plain-English lines the tray shows.</summary>
    private List<string> AlarmTextsLocked()
    {
        var lines = _monitor.AlarmTexts.ToList();
        if (_emergency.Active) lines.Add("Emergency temperature: all fans 100%");
        foreach (var (_, name) in GroupInputAlarmsLocked()) lines.Add(GroupInputText(name));
        if (Latched) lines.Add("Control loop was slow: all fans latched at 100%");
        if (_trayHold) lines.Add("Tray closed without goodbye: all fans 100% until it reconnects");
        if (_pipeHold) lines.Add("Pipe unavailable: all fans 100%");
        return lines;
    }

    // ---- Small helpers ----

    /// <summary>
    /// A present entry with its fans. A source whose DescribeFans throws gives the device no fans (nothing read or written on it) and
    /// logs once per device: one bad source never stops the other devices' start-up or fail-safe writes. Null entries in its list are
    /// dropped (logged once per device), so they never reach IsControlled under the lock before the start-up 100% writes.
    /// </summary>
    private ControllerEntry NewEntry(IFanSource source, ControllerInfo info, IFanController? controller, TimeSpan openedAt, List<LogOp> logs)
    {
        IReadOnlyList<FanDescriptor> fans;
        try
        {
            fans = source.DescribeFans(info) ?? [];
            if (fans.Any(f => f is null))
            {
                fans = fans.Where(f => f is not null).ToList();
                if (FirstLog($"describenull:{source.Id}|{info.Key}"))
                    logs.Add(new LogOp(LogKind.Error, $"Describing fans of {info.Key} listed a null entry; it was skipped"));
            }
        }
        catch (Exception ex)
        {
            fans = [];
            if (FirstLog($"describe:{source.Id}|{info.Key}")) logs.Add(new LogOp(LogKind.Error, $"Describing fans of {info.Key} failed: {ex.Message}"));
        }
        return new(info, controller, false, openedAt, false, source, fans);
    }

    /// <summary>
    /// Lock-free. Gust writes this fan: one it can set that is a USB controller fan, that the user handed over, or that the user handed
    /// back and Gust has not yet given back (releasing: fail-safes still write it 100%). Every other fan is left alone (read, never written).
    /// </summary>
    private bool IsControlled(IFanSource s, FanDescriptor f) =>
        f.Capabilities.HasFlag(FanCapabilities.SetSpeed)
        && (s.Kind == FanSourceKind.UsbController || Volatile.Read(ref _handedOver).Contains(f.Key.ToString()) || IsReleasing(s, f));

    /// <summary>Lock-free. A non-USB fan the user handed back that Gust has not yet given back to its hardware.</summary>
    private bool IsReleasing(IFanSource s, FanDescriptor f) =>
        s.Kind != FanSourceKind.UsbController && Volatile.Read(ref _releasing).Contains(f.Key.ToString());

    /// <summary>The safety monitor watches a device of a USB controller source, or one with a fan Gust controls; not a left-alone device.</summary>
    private bool IsWatched(ControllerEntry e) =>
        e.Source.Kind == FanSourceKind.UsbController || e.Fans.Any(f => IsControlled(e.Source, f));

    /// <summary>Under _lock. "No fan": never shown RPM since start (the monitor's view for a controlled fan; a releasing one is not reported to it).</summary>
    private bool NoFanLocked(ControllerEntry e, FanDescriptor fan) =>
        IsControlled(e.Source, fan) && !IsReleasing(e.Source, fan) ? _monitor.IsNoFan(e.Key, fan.Key.Index) : !_leftAloneSpun.Contains((e.Key, fan.Key.Index));

    private bool IsStuck(ControllerEntry e, TimeSpan now) =>
        !e.Gone && ((e.Controller?.IsStuck ?? false) || RoundTripAge(e, now) >= StuckAfter);

    private static TimeSpan RoundTripAge(ControllerEntry e, TimeSpan now) => now - (e.Controller?.LastGoodRoundTrip ?? e.OpenedAt);

    private static long Ms(TimeSpan age) => Math.Max(0, (long)age.TotalMilliseconds);

    private static bool IsReading(double? c) => c is { } v && double.IsFinite(v);

    private static double? Finite(double? c) => IsReading(c) ? c : null;

    /// <summary>
    /// The hotter of two group inputs; null when neither has a value. Inputs are always finite or null (<see cref="TemperatureAverage"/>): a
    /// non-finite reading never becomes an input, and the emergency rule and safety monitor act on it instead.
    /// </summary>
    private static double? Hotter(double? cpu, double? gpu) => (cpu, gpu) switch
    {
        (null, null) => null,
        ({ } c, null) => c,
        (null, { } g) => g,
        ({ } c, { } g) => Math.Max(c, g),
    };

    /// <summary>
    /// One speed when every present controlled fan has the same target; otherwise one entry per group that has such fans (its highest
    /// target), in settings order.
    /// </summary>
    private static string TargetLine(string reason, List<(GroupSettings Group, int Target)> fans, IReadOnlyList<GroupSettings> groups, double? cpu, double? gpu)
    {
        string speeds;
        if (fans.Select(f => f.Target).Distinct().Count() == 1) speeds = $" {fans[0].Target}%";
        else
        {
            var order = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < groups.Count; i++) order.TryAdd(groups[i].Id, i);
            speeds = ": " + string.Join(", ", fans.GroupBy(f => f.Group.Id, StringComparer.Ordinal)
                .OrderBy(g => order.GetValueOrDefault(g.Key, int.MaxValue))
                .Select(g => $"{g.First().Group.Name} {g.Max(f => f.Target)}%"));
        }
        return $"{reason}{speeds} ({Temp("CPU", cpu)}, {Temp("GPU", gpu)})";
    }

    private static string Temp(string name, double? c) =>
        IsReading(c) ? $"{name} {c!.Value.ToString("0.0", CultureInfo.InvariantCulture)} °C" : $"{name} n/a";
}
