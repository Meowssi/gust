using System.Diagnostics;
using Gust.Core.Devices.Thermaltake;
using Gust.Core.Time;

namespace Gust.Core.Devices;

public enum RequestPriority { Urgent = 0, Fan = 1, Lighting = 2 }

/// <summary>
/// The one path to a controller. A single worker thread takes the highest-priority waiting request
/// (Urgent, then Fan, then Lighting; first in, first out within a priority), flushes the input buffer
/// (not for lighting), writes, and when a reply is expected reads until a reply that <see cref="TtProtocol.Matches"/> the
/// request arrives or <see cref="ReplyTimeoutMs"/> passes. Replies that do not match (a late reply for
/// another port, a foreign ack) are discarded, never handed to the wrong request.
/// <para>
/// Health: a failed write, a read timeout and a failed read are failures; a matched reply resets the
/// count and sets <see cref="LastGoodRoundTrip"/>. <see cref="FailuresBeforeReopen"/> failures in a row
/// reopen the controller. A Stuck read abandons the handle at once (reopen) and sets
/// <see cref="IsStuck"/> until a matched reply arrives on a fresh handle. Requests without a reply
/// (Init) and every lighting report count neither way: a dead handle is found by fan reads.
/// </para>
/// </summary>
public sealed class DeviceQueue : IDisposable
{
    /// <summary>Real-time reply budget per request (spec §7: measured round trips are 1–13 ms).</summary>
    public const int ReplyTimeoutMs = 250;
    public const int FailuresBeforeReopen = 3;

    private static readonly TimeSpan WorkerJoinTimeout = TimeSpan.FromSeconds(1);

    /// <summary>After a failed open, the next open attempt waits at least this long (real time): no retry storm.</summary>
    private static readonly TimeSpan OpenRetryInterval = TimeSpan.FromSeconds(1);
    private const long NoRoundTrip = long.MinValue;

    /// <summary>A request (one report) or a lighting frame (one or more reports, keyed by port).</summary>
    private sealed class Work
    {
        public required byte[][] Reports;
        public int Next;
        public RequestPriority Priority;
        public bool ExpectReply;
        public int ReplyTimeoutMs = DeviceQueue.ReplyTimeoutMs;
        public int? Port;
        public TaskCompletionSource<byte[]?>? Completion;
        public Action<string>? WhyNot; // told why, just before Completion gets null
        public LinkedListNode<Work>? Node; // non-null while waiting in a list
        public CancellationTokenRegistration Registration;
    }

    private readonly object _gate = new();
    private readonly Func<IHidTransport> _openTransport;
    private readonly IClock _clock;
    private readonly int _inputReportLength;
    private readonly LinkedList<Work>[] _waiting = [new(), new(), new()]; // indexed by RequestPriority
    private readonly Dictionary<int, Work> _framesByPort = new();          // lighting frames not yet started
    private readonly Thread _worker;

    // Guarded by _gate.
    private Work? _frameInProgress;
    private bool _disposed;
    private bool _reopenRequested;

    // Written under _gate; volatile so the worker can re-check it just before a write.
    private volatile bool _sealed;

    // Worker thread only (after construction).
    private IHidTransport? _transport;
    private long _lastFailedOpenTimestamp; // Stopwatch timestamp; 0 = no failed open yet

    // Written by the worker, read from any thread without blocking.
    private long _lastGoodTicks = NoRoundTrip;
    private volatile int _consecutiveFailures;
    private volatile bool _isStuck;

    public DeviceQueue(Func<IHidTransport> openTransport, IClock clock, int inputReportLength)
    {
        ArgumentNullException.ThrowIfNull(openTransport);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfLessThan(inputReportLength, 1);
        _openTransport = openTransport;
        _clock = clock;
        _inputReportLength = inputReportLength;
        _transport = openTransport();
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "Gust device queue" };
        _worker.Start();
    }

    /// <summary><see cref="IClock.Now"/> at the last matched reply; null until the first one.</summary>
    public TimeSpan? LastGoodRoundTrip
    {
        get
        {
            long ticks = Volatile.Read(ref _lastGoodTicks);
            return ticks == NoRoundTrip ? null : TimeSpan.FromTicks(ticks);
        }
    }

    public int ConsecutiveFailures => _consecutiveFailures;

    public bool IsStuck => _isStuck;

    /// <summary>
    /// Queues one report. With <paramref name="expectReply"/>: the matched reply, or null on timeout or
    /// failure. Without: the request array itself once written, or null if the write failed. Null at once
    /// when sealed (non-Urgent), disposed, or cancelled before it started; null when a reopen fails it
    /// while waiting (non-Urgent). <paramref name="replyTimeoutMs"/> is the reply budget (default
    /// <see cref="ReplyTimeoutMs"/>); only the controller save asks for more.
    /// <para><paramref name="whyNot"/> is told, for the log, why the result is null, before the task completes.
    /// It may be called under the queue's lock, so it must only record the text.</para>
    /// </summary>
    public Task<byte[]?> RequestAsync(byte[] report, RequestPriority priority, bool expectReply, CancellationToken ct,
        int replyTimeoutMs = ReplyTimeoutMs, Action<string>? whyNot = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentOutOfRangeException.ThrowIfLessThan(replyTimeoutMs, 1);
        if (priority == RequestPriority.Lighting && expectReply)
            throw new ArgumentException("Lighting reports never wait for a reply.", nameof(expectReply));
        if (ct.IsCancellationRequested)
        {
            whyNot?.Invoke(Cancelled);
            return Task.FromResult<byte[]?>(null);
        }

        var work = new Work
        {
            Reports = [report],
            Priority = priority,
            ExpectReply = expectReply,
            ReplyTimeoutMs = replyTimeoutMs,
            Completion = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously),
            WhyNot = whyNot,
        };
        lock (_gate)
        {
            if (_disposed || (_sealed && priority != RequestPriority.Urgent))
            {
                whyNot?.Invoke(_disposed ? Closed : Sealed);
                return Task.FromResult<byte[]?>(null);
            }
            if (priority == RequestPriority.Urgent && TtProtocol.IsSetSpeed(report)) DropStaleSpeeds(report);
            work.Node = _waiting[(int)priority].AddLast(work);
            if (ct.CanBeCanceled)
                work.Registration = ct.Register(static s => { var (q, w) = ((DeviceQueue, Work))s!; q.CancelWaiting(w); }, (this, work));
            Monitor.PulseAll(_gate);
        }
        return work.Completion.Task;
    }

    /// <summary>
    /// Fire-and-forget. Queues one frame for <paramref name="port"/>, sent in order at Lighting priority
    /// with no reply expected. A frame for the same port that has not started yet is replaced (it keeps
    /// its place in line). Ignored when sealed or disposed.
    /// </summary>
    public void SubmitLightingFrame(int port, IReadOnlyList<byte[]> reports)
    {
        ArgumentNullException.ThrowIfNull(reports);
        if (reports.Count == 0) return;
        var copy = reports.ToArray();
        lock (_gate)
        {
            if (_disposed || _sealed) return;
            if (_framesByPort.TryGetValue(port, out var pending))
            {
                pending.Reports = copy;
                return;
            }
            var frame = new Work { Reports = copy, Priority = RequestPriority.Lighting, Port = port };
            frame.Node = _waiting[(int)RequestPriority.Lighting].AddLast(frame);
            _framesByPort[port] = frame;
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>
    /// Fails every waiting non-Urgent request (null) and drops waiting lighting frames; the worker then
    /// abandons the handle and opens a fresh one before it takes the next request, so waiting Urgent
    /// requests run on the new handle.
    /// </summary>
    public void Reopen()
    {
        lock (_gate)
        {
            if (_disposed) return;
            FailWaiting(includeUrgent: false);
            _reopenRequested = true;
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>
    /// Permanent. Waiting and later non-Urgent requests complete with null and are never written;
    /// Urgent requests still run. A write already in progress finishes.
    /// </summary>
    public void Seal()
    {
        lock (_gate)
        {
            _sealed = true;
            FailWaiting(includeUrgent: false);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            FailWaiting(includeUrgent: true);
            Monitor.PulseAll(_gate);
        }
        if (Thread.CurrentThread != _worker) _worker.Join(WorkerJoinTimeout);
    }

    /// <summary>
    /// Under _gate. An Urgent speed (a fail-safe's 100%) runs before waiting Fan requests, so an older Fan speed for the same port
    /// would land after it and lower the fan again. Such a write is dropped; the engine sees it as not acknowledged. One that is not slower stays: it is a second chance.
    /// </summary>
    private void DropStaleSpeeds(byte[] urgent)
    {
        var fan = _waiting[(int)RequestPriority.Fan];
        for (var node = fan.First; node is not null;)
        {
            var next = node.Next;
            var work = node.Value;
            if (TtProtocol.IsSetSpeed(work.Reports[0]) && work.Reports[0][3] == urgent[3] && work.Reports[0][5] < urgent[5])
            {
                fan.Remove(node);
                work.Node = null;
                work.Registration.Unregister();
                GiveUp(work, "not sent: replaced by a 100% write");
            }
            node = next;
        }
    }

    private void CancelWaiting(Work work)
    {
        lock (_gate)
        {
            if (work.Node is null) return; // already started or completed
            work.Node.List!.Remove(work.Node);
            work.Node = null;
            GiveUp(work, Cancelled);
        }
    }

    private const string Cancelled = "not sent: cancelled";
    private const string Closed = "not sent: the controller was closed";
    private const string Sealed = "not sent: the controller is sealed";

    private static void GiveUp(Work work, string why)
    {
        work.WhyNot?.Invoke(why);
        work.Completion?.TrySetResult(null);
    }

    /// <summary>Under _gate.</summary>
    private void FailWaiting(bool includeUrgent)
    {
        for (int p = includeUrgent ? 0 : 1; p < _waiting.Length; p++)
        {
            foreach (var work in _waiting[p])
            {
                work.Node = null;
                work.Registration.Unregister();
                GiveUp(work, includeUrgent ? Closed : "not sent: dropped from the queue"); // only Dispose fails Urgent
            }
            _waiting[p].Clear();
        }
        _framesByPort.Clear();
        _frameInProgress = null;
    }

    /// <summary>Under _gate. Takes the next report to send, highest priority first.</summary>
    private bool TryTake(out Work? work, out byte[]? report)
    {
        work = null;
        report = null;
        foreach (var priority in (ReadOnlySpan<RequestPriority>)[RequestPriority.Urgent, RequestPriority.Fan])
        {
            var list = _waiting[(int)priority];
            if (list.First is { } node)
            {
                list.RemoveFirst();
                work = Start(node.Value);
                report = work.Reports[work.Next++];
                return true;
            }
        }

        // Lighting: finish the frame in progress (Fan and Urgent may cut in between its reports).
        if (_frameInProgress is null && _waiting[(int)RequestPriority.Lighting].First is { } next)
        {
            _waiting[(int)RequestPriority.Lighting].RemoveFirst();
            _frameInProgress = Start(next.Value);
            if (_frameInProgress.Port is int port) _framesByPort.Remove(port);
        }
        if (_frameInProgress is { } frame)
        {
            work = frame;
            report = frame.Reports[frame.Next++];
            if (frame.Next >= frame.Reports.Length) _frameInProgress = null;
            return true;
        }
        return false;
    }

    private static Work Start(Work work)
    {
        work.Node = null;
        work.Registration.Unregister();
        return work;
    }

    private void WorkerLoop()
    {
        while (true)
        {
            Work? work;
            byte[]? report;
            bool reopen = false;
            bool stop = false;
            lock (_gate)
            {
                while (true)
                {
                    if (_disposed)
                    {
                        stop = true;
                        work = null;
                        report = null;
                        break;
                    }
                    if (_reopenRequested)
                    {
                        _reopenRequested = false;
                        reopen = true;
                        work = null;
                        report = null;
                        break;
                    }
                    if (TryTake(out work, out report)) break;
                    Monitor.Wait(_gate);
                }
            }

            if (stop)
            {
                DisposeTransport(_transport, inBackground: false); // outside _gate: a hung Dispose blocks only this thread
                _transport = null;
                return;
            }
            if (reopen)
            {
                SwapTransport();
                continue;
            }

            try
            {
                Execute(work!, report!);
            }
            catch (Exception ex)
            {
                GiveUp(work!, $"error: {ex.Message}");
            }
        }
    }

    private void Execute(Work work, byte[] report)
    {
        bool urgent = work.Priority == RequestPriority.Urgent;
        bool countsTowardHealth = work.Priority != RequestPriority.Lighting && work.ExpectReply;
        bool last = work.Next >= work.Reports.Length;

        // Seal() may have landed while this request was being taken: refuse before any open.
        if (RefusedBySeal(work, last)) return;

        // No handle: Urgent work (fail-safe writes, with or without a reply) always tries to open one,
        // ignoring the retry interval; Fan reads try within it. Lighting and Fan no-reply work never
        // drive open attempts and complete with null.
        if (_transport is null && (urgent || countsTowardHealth)) _transport = TryOpen(ignoreRetryInterval: urgent);
        var transport = _transport;

        // ...or while the handle was being opened: re-check just before the write.
        if (RefusedBySeal(work, last)) return;

        long writeStarted = Stopwatch.GetTimestamp();
        bool wrote = transport is not null && TryWrite(transport, report, flush: work.Priority != RequestPriority.Lighting);
        string NotWritten() => transport is null
            ? "not sent: the controller could not be opened"
            : $"the write failed after {Stopwatch.GetElapsedTime(writeStarted).TotalMilliseconds:0} ms";

        if (!countsTowardHealth)
        {
            // Counts neither as failure nor success.
            if (!last) return;
            if (wrote) work.Completion?.TrySetResult(report);
            else GiveUp(work, NotWritten());
            return;
        }

        if (!wrote)
        {
            Fail(work, NotWritten());
            return;
        }

        switch (AwaitReply(transport!, report, work.ReplyTimeoutMs, out var reply, out int ignored))
        {
            case ReadResultKind.Data:
                _consecutiveFailures = 0;
                Volatile.Write(ref _lastGoodTicks, _clock.Now.Ticks);
                _isStuck = false; // a matched reply on the handle opened after the stuck read
                work.Completion?.TrySetResult(reply);
                break;
            case ReadResultKind.Stuck:
                _isStuck = true;
                ReopenFromWorker();
                GiveUp(work, "the read hung; the handle was abandoned");
                break;
            case ReadResultKind.Failed:
                Fail(work, "reading the reply failed");
                break;
            default: // Timeout
                Fail(work, $"no reply within {work.ReplyTimeoutMs} ms" + ignored switch
                {
                    0 => "",
                    1 => ", 1 other reply ignored",
                    _ => $", {ignored} other replies ignored",
                });
                break;
        }
    }

    private bool RefusedBySeal(Work work, bool last)
    {
        if (work.Priority == RequestPriority.Urgent || !_sealed) return false;
        if (last) GiveUp(work, Sealed);
        return true;
    }

    private void Fail(Work work, string why)
    {
        int failures = _consecutiveFailures + 1;
        _consecutiveFailures = failures;
        if (failures >= FailuresBeforeReopen) ReopenFromWorker();
        GiveUp(work, why);
    }

    private void ReopenFromWorker()
    {
        lock (_gate)
        {
            if (_disposed) return;
            FailWaiting(includeUrgent: false);
            _reopenRequested = false;
        }
        SwapTransport();
    }

    /// <summary>Worker only. The old handle is disposed on a background thread so a hung Dispose cannot block the worker.</summary>
    private void SwapTransport()
    {
        DisposeTransport(_transport, inBackground: true);
        _transport = null;
        _consecutiveFailures = 0;
        _transport = TryOpen();
    }

    /// <summary>
    /// Worker only. At most one attempt per <see cref="OpenRetryInterval"/> after a failed one, except for
    /// Urgent work (<paramref name="ignoreRetryInterval"/>), whose fail-safe write must never be dropped by
    /// the interval; its failed open still records the time. A skipped or failed attempt returns null, and
    /// a read that asked counts it as a failed write. Opens after a success (a reopen) are not delayed.
    /// </summary>
    private IHidTransport? TryOpen(bool ignoreRetryInterval = false)
    {
        if (!ignoreRetryInterval && _lastFailedOpenTimestamp != 0
            && Stopwatch.GetElapsedTime(_lastFailedOpenTimestamp) < OpenRetryInterval)
            return null;
        try
        {
            var transport = _openTransport();
            _lastFailedOpenTimestamp = 0;
            return transport;
        }
        catch (Exception)
        {
            _lastFailedOpenTimestamp = Stopwatch.GetTimestamp();
            return null;
        }
    }

    private static void DisposeTransport(IHidTransport? transport, bool inBackground)
    {
        if (transport is null) return;
        if (inBackground) _ = Task.Run(() => DisposeQuietly(transport));
        else DisposeQuietly(transport);
    }

    private static void DisposeQuietly(IHidTransport transport)
    {
        try { transport.Dispose(); }
        catch (Exception) { /* the handle is being abandoned anyway */ }
    }

    /// <summary>
    /// Drops late replies before the write, except for lighting: a frame expects no reply, and the next request that does
    /// flushes for itself (hundreds of frame reports go out each second, so the extra driver call is worth skipping).
    /// </summary>
    private static bool TryWrite(IHidTransport transport, byte[] report, bool flush)
    {
        try
        {
            if (flush) transport.Flush(); // drop any late reply still in the input buffer
            return transport.Write(report);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Reads until a matching reply or the real-time budget runs out (ruled: the I/O wait is real time;
    /// IClock is only for LastGoodRoundTrip). Returns Data with the reply, or the kind that ended the attempt.
    /// </summary>
    private ReadResultKind AwaitReply(IHidTransport transport, byte[] request, int timeoutMs, out byte[]? reply, out int ignored)
    {
        reply = null;
        ignored = 0;
        var buffer = new byte[_inputReportLength];
        long start = Stopwatch.GetTimestamp();
        while (true)
        {
            double elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (elapsedMs >= timeoutMs) return ReadResultKind.Timeout;
            int remainingMs = (int)Math.Ceiling(timeoutMs - elapsedMs);

            ReadResult result;
            try { result = transport.Read(buffer, remainingMs); }
            catch (Exception) { result = new ReadResult(ReadResultKind.Failed, 0); }

            if (result.Kind != ReadResultKind.Data) return result.Kind;
            var received = buffer.AsSpan(0, Math.Clamp(result.Length, 0, buffer.Length));
            if (TtProtocol.Matches(request, received))
            {
                reply = received.ToArray();
                return ReadResultKind.Data;
            }
            // Not ours (a late reply for another port, a foreign ack): discard and keep reading.
            ignored++;
        }
    }
}
