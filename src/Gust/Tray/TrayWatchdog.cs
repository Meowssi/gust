using Gust.Core.Devices;
using Gust.Core.Ipc;
using Gust.Core.Logging;
using Gust.Core.Safety;
using Gust.Core.Time;

namespace Gust.Tray;

/// <summary>
/// The tray's watchdog, the second safety layer (spec §8 Fail safe). Every second, on its own task, it asks
/// <see cref="TrayWatchdogRules"/> whether the service is protecting and hands the verdict to
/// <see cref="TrayRescue"/>, which opens the unprotected controllers (shared, no Init) and writes 100% to
/// their 5 ports every 2 s, and nothing else, until the verdict clears. Rounds run one after another, never
/// overlapping, so a controller's queue never sees two rounds at once.
/// <para>
/// Heartbeats arrive from the pipe client's thread and go straight in (not through the UI thread), under a
/// lock that keeps the rules single-threaded. A busy or hung window therefore cannot make a healthy service
/// look silent, and a dead pipe still trips the watchdog.
/// </para>
/// </summary>
internal sealed class TrayWatchdog : IDisposable
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(3);

    private readonly object _rulesLock = new();
    private readonly TrayWatchdogRules _rules;
    private readonly TrayRescue _rescue;
    private readonly IClock _clock;
    private readonly Action<string, Exception> _fatal;
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;
    private RescueStatus _last = RescueStatus.Idle;

    public TrayWatchdog(IControllerDiscovery discovery, FileLog log, IClock clock, Action<string, Exception> fatal)
    {
        ArgumentNullException.ThrowIfNull(discovery);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(fatal);
        _clock = clock;
        _fatal = fatal;
        _rules = new TrayWatchdogRules(clock); // "no heartbeat for 5 s" counts from here until the first one
        _rescue = new TrayRescue(discovery, log, clock);
    }

    /// <summary>Raised on the watchdog's task when the rescue starts, stops, or changes which controllers it covers.</summary>
    public event Action<RescueStatus>? StatusChanged;

    /// <summary>Raised on the watchdog's task each second the pipe is connected but silent for 5 s.</summary>
    public event Action? ReconnectNeeded;

    public void OnHeartbeat(Heartbeat heartbeat)
    {
        lock (_rulesLock) _rules.OnHeartbeat(heartbeat);
    }

    public void OnDisconnected()
    {
        lock (_rulesLock) _rules.OnDisconnected();
    }

    public void Start()
    {
        if (_loop is not null) throw new InvalidOperationException("Already started.");
        _loop = Task.Run(() => RunAsync(_stop.Token));
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            var next = _clock.Now;
            while (!ct.IsCancellationRequested)
            {
                TrayVerdict verdict;
                lock (_rulesLock) verdict = _rules.Evaluate();
                if (verdict.ShouldReconnect) ReconnectNeeded?.Invoke();

                var status = await _rescue.RoundAsync(verdict, ct).ConfigureAwait(false);
                if (!status.SameAs(_last))
                {
                    _last = status;
                    StatusChanged?.Invoke(status);
                }

                next += Every;
                var now = _clock.Now;
                if (next < now) next = now; // a slow round: carry on from now, no burst
                await Task.Delay(next - now, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // the tray is closing
        }
        catch (Exception ex)
        {
            _fatal("tray watchdog", ex);
        }
    }

    /// <summary>Stops the loop, then closes any controller it holds (they stay at 100% until the service writes them).</summary>
    public void Dispose()
    {
        try { _stop.Cancel(); }
        catch (ObjectDisposedException) { return; }
        var stopped = true;
        try { stopped = _loop?.Wait(StopWait) ?? true; }
        catch (AggregateException) { /* the loop reports its own errors */ }
        if (stopped) _rescue.Dispose(); // never while a round may still be using the controllers
    }
}
