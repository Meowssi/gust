using Gust.Core.Devices;
using Gust.Core.Time;

namespace Gust.Core.Safety;

/// <summary>
/// Decides when Gust stops trusting its temperature readings or a controller (spec §8 Fail safe, Fans).
/// Every age counts from the last good event, or, when there has been none, from construction, the
/// last <see cref="Rearm"/>, or the moment the controller became present; never from "never".
/// Outputs are evaluated against <see cref="IClock.Now"/> when read. Not thread-safe: the engine calls
/// it under its lock.
/// </summary>
public sealed class SafetyMonitor
{
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(10);        // older than this is stale
    private static readonly TimeSpan RecoveryAfter = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan NotObeyingAfter = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StalledAfter = TimeSpan.FromSeconds(5);
    private const int Tolerance = 2;
    private const int StallMinTarget = 30;

    private enum TempState { Startup, Ok, Failed }

    private sealed class PortState
    {
        public bool HasSpun;
        public TimeSpan? ZeroSince;
        public TimeSpan? BelowSince;
        public int Target;
    }

    private sealed record RoundTrip(TimeSpan? LastGood, bool IsStuck);

    private readonly IClock _clock;

    // Temperatures.
    private TimeSpan _countStart;
    private TimeSpan? _cpuGood, _gpuGood;
    private bool _cpuNull, _gpuNull;
    private bool _gpuRequired;
    private TempState _state = TempState.Startup;
    private TimeSpan? _freshSince;

    // Controllers.
    private readonly HashSet<string> _present = [];
    private readonly Dictionary<string, TimeSpan> _presentSince = [];
    private readonly Dictionary<string, RoundTrip> _roundTrips = [];
    private readonly HashSet<string> _goneWithFans = [];
    private readonly HashSet<string> _goneQuiet = [];
    private readonly Dictionary<string, SortedDictionary<int, PortState>> _ports = [];

    public SafetyMonitor(IClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        _countStart = clock.Now;
    }

    // ---- Inputs ----

    public void ReportTemperatures(double? cpuC, double? gpuC, bool gpuRequired)
    {
        var now = _clock.Now;
        Evaluate(now); // catch a lapse since the last report before this one refreshes the ages

        // A NaN or infinite value is no reading: it counts as null and does not refresh the good time.
        _gpuRequired = gpuRequired;
        _cpuNull = !IsGood(cpuC);
        if (!_cpuNull) _cpuGood = now;
        _gpuNull = !IsGood(gpuC);
        if (!_gpuNull) _gpuGood = now;

        Evaluate(now);
    }

    public void ReportPresent(IReadOnlyCollection<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var now = _clock.Now;
        var next = keys.ToHashSet();

        foreach (var key in _present.Where(k => !next.Contains(k)).ToList())
        {
            var hadFans = _ports.TryGetValue(key, out var ports) && ports.Values.Any(p => p.HasSpun);
            (hadFans ? _goneWithFans : _goneQuiet).Add(key);
            _present.Remove(key);
            _presentSince.Remove(key);
            _roundTrips.Remove(key);
        }

        foreach (var key in next.Where(k => !_present.Contains(k)))
        {
            _present.Add(key);
            _presentSince[key] = now;
            _goneWithFans.Remove(key);
            _goneQuiet.Remove(key);
            if (_ports.TryGetValue(key, out var ports))
                foreach (var p in ports.Values) { p.ZeroSince = null; p.BelowSince = null; } // timers restart; "has spun" stays
        }
    }

    /// <summary>
    /// Stops watching a device that is no longer watched though still listed (its last controlled fan was handed back): it is
    /// dropped without counting as gone, with its round trips and ports, so it raises no stuck, gone, stalled or not-obeying alarm.
    /// </summary>
    public void Forget(string key)
    {
        _present.Remove(key);
        _presentSince.Remove(key);
        _roundTrips.Remove(key);
        _goneWithFans.Remove(key);
        _goneQuiet.Remove(key);
        _ports.Remove(key);
    }

    /// <summary>Stops watching one fan (handed back): its port state is dropped, so it raises no stalled or not-obeying alarm.</summary>
    public void ForgetFan(string key, int port)
    {
        if (_ports.TryGetValue(key, out var ports)) ports.Remove(port);
    }

    /// <param name="lastGood"><see cref="IClock.Now"/> at the controller's last good round trip, or null if none yet.</param>
    public void ReportRoundTrip(string key, TimeSpan? lastGood, bool isStuck) =>
        _roundTrips[key] = new RoundTrip(lastGood, isStuck);

    public void ReportFan(string key, FanReading reading, int targetPercent)
    {
        var now = _clock.Now;
        if (!_ports.TryGetValue(key, out var ports)) _ports[key] = ports = [];
        if (!ports.TryGetValue(reading.Port, out var p)) ports[reading.Port] = p = new PortState();

        p.Target = targetPercent;
        if (reading.Rpm > 0) { p.HasSpun = true; p.ZeroSince = null; }
        else p.ZeroSince ??= now;

        if (targetPercent - reading.SpeedPercent > Tolerance) p.BelowSince ??= now;
        else p.BelowSince = null;
    }

    /// <summary>Back to the start-up fail-safe (service start, resume): fans stay at 100% until every required source is fresh.</summary>
    public void Rearm()
    {
        var now = _clock.Now;
        _countStart = now;
        _cpuGood = _gpuGood = null;
        _cpuNull = _gpuNull = false;
        _state = TempState.Startup;
        _freshSince = null;
        foreach (var key in _present) _presentSince[key] = now;
        foreach (var p in _ports.Values.SelectMany(ports => ports.Values)) { p.ZeroSince = null; p.BelowSince = null; } // "has spun" stays
    }

    // ---- Outputs ----

    public bool AllFansFailSafe
    {
        get
        {
            Evaluate(_clock.Now);
            return _state != TempState.Ok;
        }
    }

    /// <summary>Age of the oldest required source's last good reading (from construction or <see cref="Rearm"/> before the first).</summary>
    public TimeSpan TemperatureAge
    {
        get
        {
            var now = _clock.Now;
            var age = now - (_cpuGood ?? _countStart);
            if (_gpuRequired) age = Max(age, now - (_gpuGood ?? _countStart));
            return age;
        }
    }

    public IReadOnlySet<string> Stuck
    {
        get
        {
            var now = _clock.Now;
            var stuck = new HashSet<string>();
            foreach (var key in _present)
            {
                _roundTrips.TryGetValue(key, out var rt);
                var since = rt?.LastGood ?? _presentSince[key];
                if (rt is { IsStuck: true } || now - since >= StuckAfter) stuck.Add(key);
            }
            return stuck;
        }
    }

    public IReadOnlySet<string> GoneWithFans => _goneWithFans.ToHashSet();

    public IReadOnlySet<string> GoneQuiet => _goneQuiet.ToHashSet();

    /// <summary>Controllers with a port more than 2 points below target for 10 s continuously. Gone controllers are left out.</summary>
    public IReadOnlySet<string> NotObeying
    {
        get
        {
            var now = _clock.Now;
            return LiveKeys()
                .Where(k => _ports[k].Values.Any(p => p.BelowSince is { } since && now - since >= NotObeyingAfter))
                .ToHashSet();
        }
    }

    /// <summary>Ports that have spun since start, then read 0 RPM for 5 s with a target of 30% or more. Gone controllers are left out.</summary>
    public IReadOnlyList<(string Key, int Port)> StalledFans
    {
        get
        {
            var now = _clock.Now;
            var stalled = new List<(string Key, int Port)>();
            foreach (var key in LiveKeys().Order(StringComparer.Ordinal))
                foreach (var (port, p) in _ports[key])
                    if (p.HasSpun && p.ZeroSince is { } since && now - since >= StalledAfter && p.Target >= StallMinTarget)
                        stalled.Add((key, port));
            return stalled;
        }
    }

    /// <summary>True when the port has never shown RPM since start ("no fan").</summary>
    public bool IsNoFan(string key, int port) =>
        !(_ports.TryGetValue(key, out var ports) && ports.TryGetValue(port, out var p) && p.HasSpun);

    public bool NeedsRewrite(int reportedPercent, int targetPercent) =>
        Math.Abs(reportedPercent - targetPercent) > Tolerance;

    /// <summary>One short plain-English line per active condition.</summary>
    public IReadOnlyList<string> AlarmTexts
    {
        get
        {
            var now = _clock.Now;
            var lines = new List<string>();
            if (AllFansFailSafe)
            {
                // At start and resume only an unreadable source is worth a line; a missing first reading is just waiting.
                var startup = _state == TempState.Startup;
                lines.AddRange(SourceAlarms("CPU", _cpuGood, _cpuNull, now, nullOnly: startup));
                if (_gpuRequired) lines.AddRange(SourceAlarms("GPU", _gpuGood, _gpuNull, now, nullOnly: startup));
                if (lines.Count == 0)
                {
                    if (startup) lines.Add("Waiting for temperature readings");
                    else if (_freshSince is { } since)
                        lines.Add($"Temperatures back; resuming in {Seconds(RecoveryAfter - (now - since))} s");
                }
            }
            foreach (var key in Stuck.Order(StringComparer.Ordinal)) lines.Add($"Controller {key} stopped answering");
            foreach (var key in _goneWithFans.Order(StringComparer.Ordinal)) lines.Add($"Controller {key} disconnected with fans running");
            foreach (var key in NotObeying.Order(StringComparer.Ordinal)) lines.Add($"Controller {key} not obeying speed");
            foreach (var (key, port) in StalledFans) lines.Add($"Fan stalled: {key} port {port}");
            return lines;
        }
    }

    // ---- Internals ----

    private static bool SourceFresh(TimeSpan? good, bool lastWasNull, TimeSpan now) =>
        !lastWasNull && good is { } at && now - at <= StaleAfter;

    private bool Fresh(TimeSpan now) =>
        SourceFresh(_cpuGood, _cpuNull, now) && (!_gpuRequired || SourceFresh(_gpuGood, _gpuNull, now));

    /// <summary>
    /// Start-up clears on the first all-fresh moment. Ok fails as soon as a required source is null or stale.
    /// Failed clears only after 30 s of continuous freshness. Freshness can only begin at a report and only
    /// lapse with time, so evaluating at each report and each read catches every change.
    /// </summary>
    private void Evaluate(TimeSpan now)
    {
        var fresh = Fresh(now);
        switch (_state)
        {
            case TempState.Startup:
                if (fresh) _state = TempState.Ok;
                break;
            case TempState.Ok:
                if (!fresh) { _state = TempState.Failed; _freshSince = null; }
                break;
            case TempState.Failed:
                if (!fresh) { _freshSince = null; break; }
                _freshSince ??= now;
                if (now - _freshSince.Value >= RecoveryAfter) { _state = TempState.Ok; _freshSince = null; }
                break;
        }
    }

    private IEnumerable<string> SourceAlarms(string name, TimeSpan? good, bool lastWasNull, TimeSpan now, bool nullOnly)
    {
        if (lastWasNull) yield return $"{name} temperature could not be read";
        else if (!nullOnly && !SourceFresh(good, lastWasNull, now))
            yield return $"{name} temperature not read for {Seconds(now - (good ?? _countStart))} s";
    }

    private IEnumerable<string> LiveKeys() =>
        _ports.Keys.Where(k => !_goneWithFans.Contains(k) && !_goneQuiet.Contains(k));

    private static bool IsGood(double? c) => c is { } v && double.IsFinite(v);

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private static int Seconds(TimeSpan t) => (int)Math.Ceiling(Math.Max(0, t.TotalSeconds));
}
