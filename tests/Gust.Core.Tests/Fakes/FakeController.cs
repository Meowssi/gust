using Gust.Core.Devices;
using Gust.Core.Devices.Board;

namespace Gust.Core.Tests.Fakes;

/// <summary>One speed request as the fake saw it: port, percent, priority, and <see cref="FakeClock.Now"/> at the call.</summary>
public readonly record struct FakeWrite(int Port, int Percent, RequestPriority Priority, TimeSpan At);

/// <summary>
/// Thread-safe fake controller with five ports. A write that reaches the "device" sets that port's
/// speed; a read reports it (or <see cref="SetReportedOverride"/>) with the port's RPM. Seal works like
/// the real queue: from then on only Urgent requests reach the device. <see cref="Attempts"/> records
/// every SetSpeedAsync call, <see cref="Writes"/> only those that reached the device. It can also give a fan back to the
/// hardware (<see cref="IReleasableFanController"/>): <see cref="Events"/> lists, in order, every write and release that reached
/// the device ("set {port} {percent}", "release {port}").
/// </summary>
public sealed class FakeController : IReleasableFanController
{
    private readonly object _lock = new();
    private readonly FakeClock _clock;
    private readonly List<FakeWrite> _attempts = [];
    private readonly List<FakeWrite> _writes = [];
    private readonly List<string> _events = [];
    private int _releaseAttempts;
    private bool _failRelease;
    private readonly int[] _speed = new int[6];
    private readonly int?[] _reportedOverride = new int?[6];
    private readonly int[] _rpm = new int[6];
    private readonly Dictionary<int, (TaskCompletionSource Entered, TaskCompletionSource<bool> Release)> _readGates = [];
    private TimeSpan? _lastGood;
    private bool _sealed;
    private bool _failWrites;
    private bool _stuck;
    private bool _throwOnWrite;
    private int _reopenCount;
    private int _readCount;
    private int _lightingCount;
    private bool _disposed;

    public FakeController(ControllerInfo info, FakeClock clock)
    {
        Info = info;
        _clock = clock;
        for (var p = 1; p <= 5; p++) _rpm[p] = 1000 + 100 * p;
    }

    public ControllerInfo Info { get; }

    public IReadOnlyList<FakeWrite> Attempts { get { lock (_lock) return _attempts.ToArray(); } }
    public IReadOnlyList<FakeWrite> Writes { get { lock (_lock) return _writes.ToArray(); } }
    /// <summary>Every write and release that reached the device, in order: "set {port} {percent}" or "release {port}".</summary>
    public IReadOnlyList<string> Events { get { lock (_lock) return _events.ToArray(); } }
    /// <summary>Every ReleaseAsync call, refused or not.</summary>
    public int ReleaseAttempts { get { lock (_lock) return _releaseAttempts; } }
    public int ReopenCount { get { lock (_lock) return _reopenCount; } }
    public int ReadCount { get { lock (_lock) return _readCount; } }
    public int LightingCount { get { lock (_lock) return _lightingCount; } }
    public bool Sealed { get { lock (_lock) return _sealed; } }
    public bool Disposed { get { lock (_lock) return _disposed; } }

    /// <summary>The percent of the last write that reached the device on <paramref name="port"/>, or null.</summary>
    public FakeWrite? LastWrite(int port)
    {
        lock (_lock)
        {
            for (var i = _writes.Count - 1; i >= 0; i--)
                if (_writes[i].Port == port) return _writes[i];
            return null;
        }
    }

    public void SetReportedOverride(int port, int? percent) { lock (_lock) _reportedOverride[port] = percent; }

    /// <summary>While set, speed writes are not acknowledged (false), and do not reach the device.</summary>
    public void SetFailWrites(bool fail) { lock (_lock) _failWrites = fail; }

    private readonly HashSet<int> _failPorts = [];
    private string? _whyNot;
    private int _hangPort;

    /// <summary>Speed writes to <paramref name="port"/> are not acknowledged and do not reach the device.</summary>
    public void FailPort(int port) { lock (_lock) _failPorts.Add(port); }

    /// <summary>Only the next speed write to <paramref name="port"/> returns false and does not reach the device.</summary>
    public void FailPortOnce(int port) { lock (_lock) _failOnce.Add(port); }

    private readonly HashSet<int> _failOnce = [];

    /// <summary>The reason <see cref="SetSpeedExplainedAsync"/> gives for a write that was not acknowledged.</summary>
    public void SetWhyNot(string? why) { lock (_lock) _whyNot = why; }

    /// <summary>Speed writes to <paramref name="port"/> never complete.</summary>
    public void HangPort(int port) { lock (_lock) _hangPort = port; }

    public async Task<SpeedWrite> SetSpeedExplainedAsync(int port, int percent, RequestPriority p, CancellationToken ct)
    {
        var acked = await SetSpeedAsync(port, percent, p, ct).ConfigureAwait(false);
        lock (_lock) return new SpeedWrite(acked, acked ? null : _whyNot);
    }

    /// <summary>While set, releases are refused (false) and do not reach the device.</summary>
    public void SetFailRelease(bool fail) { lock (_lock) _failRelease = fail; }

    private bool _failReads;

    /// <summary>When set, every read returns null (a failed read).</summary>
    public void SetFailReads(bool fail) { lock (_lock) _failReads = fail; }

    /// <summary>Like the real board controller: refused after Seal (and while <see cref="SetFailRelease"/>).</summary>
    public Task<bool> ReleaseAsync(int port, CancellationToken ct)
    {
        Action? during;
        lock (_lock)
        {
            _releaseAttempts++;
            if (_sealed || _disposed || _failRelease) return Task.FromResult(false);
            _events.Add($"release {port}");
            _lastGood = _clock.Now;
            during = _duringRelease;
            _duringRelease = null;
        }
        during?.Invoke(); // outside the lock: the test acts while the release is in flight
        return Task.FromResult(true);
    }

    private Action? _duringRelease;

    /// <summary>Runs once, inside the next release that reaches the device, before it completes.</summary>
    public void DuringNextRelease(Action a) { lock (_lock) _duringRelease = a; }

    /// <summary>While set, SetSpeedAsync returns a faulted task (IOException "device write threw").</summary>
    public void SetThrowOnWrite(bool fail) { lock (_lock) _throwOnWrite = fail; }

    /// <summary>The next read of <paramref name="port"/> waits until Release is completed; Entered completes when it starts waiting.</summary>
    public (TaskCompletionSource Entered, TaskCompletionSource<bool> Release) BlockNextRead(int port)
    {
        var gate = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
                    new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (_lock) _readGates[port] = gate;
        return gate;
    }

    public async Task<FanReading?> ReadFanAsync(int port, RequestPriority p, CancellationToken ct)
    {
        // Like the real queue: the seal refuses a request when it is taken; a read already in progress finishes.
        (TaskCompletionSource Entered, TaskCompletionSource<bool> Release)? gate = null;
        lock (_lock)
        {
            _readCount++;
            if (_sealed && p != RequestPriority.Urgent) return null;
            if (_readGates.Remove(port, out var g)) gate = g;
        }
        if (gate is { } held)
        {
            held.Entered.TrySetResult();
            await held.Release.Task.ConfigureAwait(false);
        }
        lock (_lock)
        {
            if (_disposed || _failReads) return null;
            _lastGood = _clock.Now;
            return new FanReading(port, _reportedOverride[port] ?? _speed[port], _rpm[port]);
        }
    }

    /// <summary>When set, called (outside the fake's lock) after a Fan-priority write reached the device, with its port.</summary>
    public Action<int>? AfterFanWrite { get; set; }

    public Task<bool> SetSpeedAsync(int port, int percent, RequestPriority p, CancellationToken ct)
    {
        var result = SetSpeedLocked(port, percent, p);
        if (p == RequestPriority.Fan && result.IsCompletedSuccessfully && result.Result) AfterFanWrite?.Invoke(port);
        return result;
    }

    private Task<bool> SetSpeedLocked(int port, int percent, RequestPriority p)
    {
        lock (_lock)
        {
            var w = new FakeWrite(port, percent, p, _clock.Now);
            _attempts.Add(w);
            if (_throwOnWrite) return Task.FromException<bool>(new IOException("device write threw"));
            if (_failOnce.Remove(port)) return Task.FromResult(false);
            if (port == _hangPort) return new TaskCompletionSource<bool>().Task;
            if ((_sealed && p != RequestPriority.Urgent) || _disposed || _failWrites || _failPorts.Contains(port)) return Task.FromResult(false);
            _writes.Add(w);
            _events.Add($"set {port} {percent}");
            _speed[port] = percent;
            _lastGood = _clock.Now;
            return Task.FromResult(true);
        }
    }

    public void SubmitLighting(int port, ReadOnlySpan<Rgb> leds)
    {
        lock (_lock)
        {
            if (_sealed || _disposed) return;
            _lightingCount++;
            if (leds.Length > 0) _firstLed[port] = leds[0];
        }
    }

    private readonly Dictionary<int, Rgb> _firstLed = [];

    /// <summary>The first LED of the port's last lighting frame, or null when it had none.</summary>
    public Rgb? FirstLed(int port) { lock (_lock) return _firstLed.TryGetValue(port, out var c) ? c : null; }

    public TimeSpan? LastGoodRoundTrip { get { lock (_lock) return _lastGood; } }

    /// <summary>The queue's own stuck flag; false unless <see cref="SetStuck"/>.</summary>
    public bool IsStuck { get { lock (_lock) return _stuck; } }

    public void SetStuck(bool stuck) { lock (_lock) _stuck = stuck; }

    public void Reopen() { lock (_lock) _reopenCount++; }

    public void Seal() { lock (_lock) _sealed = true; }

    public void Dispose() { lock (_lock) _disposed = true; }
}
