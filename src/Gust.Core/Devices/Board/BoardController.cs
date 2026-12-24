using Gust.Core.Time;

namespace Gust.Core.Devices.Board;

/// <summary>
/// A motherboard fan chip behind <see cref="IFanController"/>. One dedicated background worker takes
/// requests (Urgent first, then Fan; first in, first out within a priority) and runs each chip call inside
/// <c>lock (gate)</c>, the hub lock. A caller never waits longer than <see cref="RequestTimeoutMs"/>: the
/// task completes false/null, the request stays queued and may still run later. The seal and floor checks
/// run again when the request executes. After <see cref="Seal"/> only Urgent writes of exactly 100 run.
/// <see cref="Dispose"/> never writes: no SetDefault, no hub access.
/// </summary>
public sealed class BoardController : IReleasableFanController
{
    public const int RequestTimeoutMs = 1000;
    public const int RefreshReuseMs = 500;
    public const int MinWritePercent = 30;

    private static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ReuseWindow = TimeSpan.FromMilliseconds(RefreshReuseMs);

    private sealed class Request
    {
        public required Action Run;
        public required Action Abandon; // completes the caller's task false/null without touching the chip
        public RequestPriority Priority;
        public bool IsWrite;
        public bool IsRelease;
        public int Port;
        public int Percent; // writes only
        public bool StandsIn;   // under _q: it replaced a fail-safe write that must land, so its own caller cannot withdraw it
        public bool CallerGone; // under _q: the caller stopped waiting (an Urgent write still runs)
    }

    private readonly IBoardChip _chip;
    private readonly object _gate;
    private readonly IClock _clock;
    private readonly object _q = new(); // guards the queues, _disposed and the health fields
    private readonly List<Request> _urgent = [];
    private readonly List<Request> _fan = [];
    private readonly Thread _worker;
    private readonly Action? _noFans;

    private volatile bool _disposed; // written under _q
    private volatile bool _sealed;
    private volatile bool _reuseCleared;
    private TimeSpan? _lastGood;
    private TimeSpan? _firstFailure;

    // Worker-only (chip calls are serialised on the worker): the last refresh.
    private IReadOnlyList<BoardHeader>? _headers;
    private TimeSpan? _lastRefresh;

    /// <param name="noFans">Called (from the worker) when a read answers but lists no fans, so that the source looks at the chip again.</param>
    public BoardController(ControllerInfo info, IBoardChip chip, object gate, IClock clock, Action? noFans = null)
    {
        Info = info;
        _noFans = noFans;
        _chip = chip;
        _gate = gate;
        _clock = clock;
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "Gust board " + info.DevicePath };
        _worker.Start();
    }

    public ControllerInfo Info { get; }

    public TimeSpan? LastGoodRoundTrip { get { lock (_q) return _lastGood; } }

    public bool IsStuck
    {
        get
        {
            lock (_q) return _firstFailure is { } f && _clock.Now - f >= StuckAfter;
        }
    }

    public void SubmitLighting(int port, ReadOnlySpan<Rgb> leds) { }

    /// <summary>Clears the reuse cache only (the next read refreshes). Writes nothing to the chip.</summary>
    public void Reopen() => _reuseCleared = true; // the worker owns _lastRefresh, so this only raises a flag

    public void Seal() => _sealed = true;

    /// <summary>
    /// Writes nothing (no SetDefault, no hub access) and abandons every queued request. No chip call starts after it returns, but one
    /// already inside the hub lock may still be running; the hub may close the chip safely afterwards provided the hub takes the gate
    /// (the hub lock) before closing, which waits that call out.
    /// </summary>
    public void Dispose()
    {
        List<Request> pending;
        lock (_q)
        {
            if (_disposed) return;
            _disposed = true;
            pending = [.. _urgent, .. _fan];
            _urgent.Clear();
            _fan.Clear();
            Monitor.PulseAll(_q);
        }
        foreach (var r in pending) r.Abandon();
    }

    public Task<FanReading?> ReadFanAsync(int port, RequestPriority p, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromResult<FanReading?>(null);
        var tcs = new TaskCompletionSource<FanReading?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var req = Enqueue(p, false, port, () => tcs.TrySetResult(DoRead(port)), () => tcs.TrySetResult(null));
        return WaitAsync(tcs, req, _ => null, null, ct);
    }

    public async Task<bool> SetSpeedAsync(int port, int percent, RequestPriority p, CancellationToken ct) =>
        (await SetSpeedExplainedAsync(port, percent, p, ct).ConfigureAwait(false)).Acked;

    public Task<SpeedWrite> SetSpeedExplainedAsync(int port, int percent, RequestPriority p, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromResult(new SpeedWrite(false, Cancelled));
        if (!WriteAllowed(percent, p)) return Task.FromResult(new SpeedWrite(false, Refused));
        var tcs = new TaskCompletionSource<SpeedWrite>(TaskCreationOptions.RunContinuationsAsynchronously);
        var req = Enqueue(p, true, port, () => tcs.TrySetResult(DoWrite(port, percent, p)),
            () => tcs.TrySetResult(new SpeedWrite(false, _disposed ? Closed : "not sent: dropped from the queue")), percent: percent);
        return WaitAsync(tcs, req,
            waiting => new SpeedWrite(false, waiting
                ? $"not sent yet: still waiting after {RequestTimeoutMs} ms" // behind another call; an Urgent write may still land
                : $"no answer within {RequestTimeoutMs} ms"),
            new SpeedWrite(false, Cancelled), ct);
    }

    private const string Cancelled = "not sent: cancelled";
    private const string Closed = "not sent: the controller was closed";
    private const string Refused = "not sent: sealed or below the lowest allowed speed";

    public Task<bool> ReleaseAsync(int port, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || _sealed) return Task.FromResult(false);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var req = Enqueue(RequestPriority.Fan, false, port, () => tcs.TrySetResult(DoRelease(port)), () => tcs.TrySetResult(false), isRelease: true);
        return WaitAsync(tcs, req, _ => false, false, ct);
    }

    // --- caller side -------------------------------------------------------------------------

    private bool WriteAllowed(int percent, RequestPriority p)
    {
        if (percent < MinWritePercent || percent > 100) return false;
        return !_sealed || (p == RequestPriority.Urgent && percent == 100);
    }

    /// <summary>Queues the request. Returns null when the controller is disposed (the request was abandoned).</summary>
    private Request? Enqueue(RequestPriority p, bool isWrite, int port, Action run, Action abandon, bool isRelease = false, int percent = 0)
    {
        var req = new Request { Run = run, Abandon = abandon, Priority = p, IsWrite = isWrite, IsRelease = isRelease, Port = port, Percent = percent };
        List<Request>? dropped = null;
        lock (_q)
        {
            if (_disposed) { dropped = [req]; req = null!; }
            else if (p == RequestPriority.Urgent)
            {
                // An Urgent write for a port makes older queued Fan writes for it stale: they never run. A queued release for it
                // never runs either: an Urgent write is a fail-safe 100%, and a hand-back must not land after it (the release
                // fails, so the engine holds the fan at 100% and retries once no fail-safe holds it).
                if (isWrite)
                {
                    static bool Stale(Request r, int port) => (r.IsWrite || r.IsRelease) && r.Port == port;
                    dropped = _fan.Where(r => Stale(r, port)).ToList();
                    _fan.RemoveAll(r => Stale(r, port));
                    // While a chip hangs, the watchdog repeats its 100% every few seconds: this one stands in for the earlier ones
                    // that nobody waits for any more, so one per fan is queued however long the hang lasts.
                    if (_urgent.RemoveAll(r => r.CallerGone && SameWrite(r, req)) > 0) req.StandsIn = true;
                }
                _urgent.Add(req);
                Monitor.Pulse(_q);
            }
            else
            {
                _fan.Add(req);
                Monitor.Pulse(_q);
            }
        }
        if (dropped is not null) foreach (var d in dropped) d.Abandon();
        return req;
    }

    private bool IsWaiting(Request req)
    {
        lock (_q) return _urgent.Contains(req) || _fan.Contains(req);
    }

    /// <summary>Removes a waiting Urgent write when an equal one is queued after it, which then stands in for it (the last always stays).</summary>
    private void GiveWayToLaterTwin(Request req)
    {
        lock (_q)
        {
            var at = _urgent.IndexOf(req);
            if (at < 0 || _urgent.FindIndex(at + 1, r => SameWrite(r, req)) is not (>= 0 and var twin)) return;
            _urgent[twin].StandsIn = true;
            _urgent.RemoveAt(at);
        }
    }

    private static bool SameWrite(Request a, Request b) => a.IsWrite && b.IsWrite && a.Port == b.Port && a.Percent == b.Percent;

    /// <summary>Removes the request when it has not started. True when it was still waiting.</summary>
    private bool TryRemove(Request req)
    {
        lock (_q) return _urgent.Remove(req) || _fan.Remove(req);
    }

    /// <summary><paramref name="timedOut"/> is told whether the request had not started when the wait ran out.</summary>
    private async Task<T> WaitAsync<T>(TaskCompletionSource<T> tcs, Request? req, Func<bool, T> timedOut, T cancelled, CancellationToken ct)
    {
        if (tcs.Task.IsCompleted) return tcs.Task.Result;
        try
        {
            return await tcs.Task.WaitAsync(TimeSpan.FromMilliseconds(RequestTimeoutMs), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // A cancellation is never a device failure. A request that has not started never runs, unless it stands in for a
            // fail-safe write: that one still has to land.
            if (req is not null)
                lock (_q)
                {
                    req.CallerGone = true;
                    if (!req.StandsIn) TryRemove(req);
                }
            return cancelled;
        }
        catch (TimeoutException)
        {
            var waiting = req is not null && IsWaiting(req);
            // A waiting non-Urgent request is withdrawn: after a hang a stale backlog must not run.
            // An Urgent one (a 100% fail-safe write) stays queued and still lands, unless the same write is queued again behind it.
            if (req is not null) lock (_q) req.CallerGone = true;
            if (req?.Priority == RequestPriority.Urgent) GiveWayToLaterTwin(req);
            else if (req is not null) TryRemove(req);
            if (!tcs.Task.IsCompleted) NoteFailure();
            return tcs.Task.IsCompleted ? tcs.Task.Result : timedOut(waiting);
        }
    }

    // --- health ------------------------------------------------------------------------------

    private void NoteFailure()
    {
        lock (_q) _firstFailure ??= _clock.Now;
    }

    private void NoteSuccess()
    {
        lock (_q)
        {
            _lastGood = _clock.Now;
            _firstFailure = null;
        }
    }

    // --- worker ------------------------------------------------------------------------------

    private void WorkerLoop()
    {
        while (true)
        {
            Request r;
            lock (_q)
            {
                while (!_disposed && _urgent.Count == 0 && _fan.Count == 0) Monitor.Wait(_q);
                if (_disposed) return;
                var list = _urgent.Count > 0 ? _urgent : _fan;
                r = list[0];
                list.RemoveAt(0);
            }
            try { r.Run(); }
            catch { r.Abandon(); }
        }
    }

    /// <summary>
    /// Runs a chip call under the hub lock; a throw is a failure, anything else a good round trip.
    /// Refused (ObjectDisposedException, not a device failure) once disposed, checked again inside the lock,
    /// so no chip call starts after Dispose returns (one already inside the lock finishes; see <see cref="Dispose"/>). <paramref name="allowed"/> is re-checked inside the lock
    /// too, immediately before the call; returns false (nothing sent) when it says no. The remaining window
    /// is a Seal() landing between that check and the chip call: Seal does not take the hub lock, because it
    /// must never wait on a hung chip.
    /// </summary>
    private bool CallGuarded(Action f, Func<bool>? allowed = null)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(BoardController));
        try
        {
            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(BoardController));
                if (allowed is not null && !allowed()) return false;
                f();
            }
            NoteSuccess();
            return true;
        }
        catch (ObjectDisposedException) when (_disposed) { throw; }
        catch
        {
            NoteFailure();
            throw;
        }
    }

    private T Call<T>(Func<T> f)
    {
        T result = default!;
        CallGuarded(() => result = f());
        return result;
    }

    private IReadOnlyList<BoardHeader> RefreshCore(bool forceIfFlagged)
    {
        bool cleared = forceIfFlagged && _reuseCleared;
        if (cleared) _reuseCleared = false;
        if (!cleared && _headers is { } h && _lastRefresh is { } t && _clock.Now - t < ReuseWindow && _clock.Now >= t)
            return h;
        var fresh = Call(_chip.Refresh);
        _headers = fresh;
        if (fresh.Count == 0) _noFans?.Invoke();
        _lastRefresh = _clock.Now;
        return fresh;
    }

    private FanReading? DoRead(int port)
    {
        IReadOnlyList<BoardHeader> headers;
        try { headers = RefreshCore(true); }
        catch { return null; }
        var header = headers.FirstOrDefault(x => x.Index == port);
        return header is null ? null : new FanReading(port, header.Percent ?? 0, header.Rpm ?? 0);
    }

    private SpeedWrite DoWrite(int port, int percent, RequestPriority p)
    {
        if (!WriteAllowed(percent, p)) return new SpeedWrite(false, Refused); // seal and floor, again at execution
        bool unknown = false;
        try
        {
            var header = (_headers ?? RefreshCore(false)).FirstOrDefault(x => x.Index == port);
            if (header is null && _headers is not null)
            {
                // The cache may be old; look once more before refusing.
                header = RefreshCore(false).FirstOrDefault(x => x.Index == port);
            }
            if (header is null) return new SpeedWrite(false, "not sent: no such header");
            if (!header.HasControl) return new SpeedWrite(false, "not sent: the header has no speed control");
        }
        catch
        {
            // Headers unknown. A fail-safe 100% is still attempted; any other write is not.
            unknown = true;
        }
        if (unknown && !(p == RequestPriority.Urgent && percent == 100)) return new SpeedWrite(false, "not sent: the headers could not be read");
        try
        {
            return CallGuarded(() => _chip.SetSoftware(port, percent), () => WriteAllowed(percent, p))
                ? new SpeedWrite(true)
                : new SpeedWrite(false, Refused);
        }
        catch (ObjectDisposedException) when (_disposed) { return new SpeedWrite(false, Closed); }
        catch (Exception ex) { return new SpeedWrite(false, $"chip error: {ex.Message}"); }
    }

    private bool DoRelease(int port)
    {
        if (_sealed) return false;
        try { return CallGuarded(() => _chip.SetDefault(port), () => !_sealed); }
        catch { return false; }
    }
}
