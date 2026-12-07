using System.Globalization;
using Gust.Core.Logging;

namespace Gust.Core.Safety;

/// <summary>What the service watchdog checks and acts on. GustEngine implements it; every member works while the engine's lock is held.</summary>
public interface IWatchdogTarget
{
    TimeSpan ControlAge { get; }
    TimeSpan TemperatureAge { get; }
    IReadOnlyList<(string Key, bool Stuck, bool Gone)> ControllerHealth { get; }
    Task LatchAllAsync(string reason);
    Task ReopenAsync(string key);
    Task EnterFinalFailSafeAsync(string reason);
}

/// <summary>
/// The service watchdog (spec §8): <see cref="RunOnce"/> is called every 1 s by its own thread.
/// It never awaits device work: LatchAllAsync and each key's ReopenAsync are started on the thread pool
/// and left running, and a new one is not started while the previous one of the same kind (or key) still
/// runs. A reopen still running after 5 s is abandoned (logged, no longer tracked, so the key can be
/// retried); after 3 abandoned reopens since start it takes the exit path, so Windows restarts the
/// service with fresh handles. Only the exit path waits: it starts EnterFinalFailSafeAsync, waits at most
/// 2 s (real time), starts its log line and waits for it at most 0.5 s, and calls exit whether or not
/// either finished. Its other log lines are written off this thread. So neither a wedged device nor a
/// stalled disk slows the checks.
/// </summary>
public sealed class ServiceWatchdog
{
    private static readonly TimeSpan AbandonReopenAfter = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FinalWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ExitLogWait = TimeSpan.FromMilliseconds(500);
    private const int AbandonedReopensBeforeExit = 3;

    private readonly ServiceWatchdogRules _rules;
    private readonly IWatchdogTarget _target;
    private readonly FileLog _log;
    private readonly Action _exit;
    private readonly Dictionary<string, (Task Task, TimeSpan StartedAt)> _reopens = new(StringComparer.Ordinal);
    private Task? _latch;
    private int _abandonedReopens;
    private bool _exited;

    public ServiceWatchdog(ServiceWatchdogRules rules, IWatchdogTarget target, FileLog log, Action exit)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(exit);
        _rules = rules;
        _target = target;
        _log = log;
        _exit = exit;
    }

    /// <summary>Only the watchdog thread calls it.</summary>
    public void RunOnce()
    {
        if (_exited) return;
        var now = _rules.Clock.Now; // one reading for the rules and the abandon check, so a retry stays 5 s apart
        var controlAge = _target.ControlAge;
        var temperatureAge = _target.TemperatureAge;
        var action = _rules.Check(now, controlAge, temperatureAge, _target.ControllerHealth);

        // Forget finished reopens; abandon any still running after 5 s.
        foreach (var (key, (task, startedAt)) in _reopens.ToList())
        {
            if (task.IsCompleted) _reopens.Remove(key);
            else if (now - startedAt >= AbandonReopenAfter)
            {
                _reopens.Remove(key);
                _abandonedReopens++;
                LogInBackground($"Reopen of controller {key} did not finish in 5 s; abandoned");
            }
        }

        if (action.ExitProcess) { Exit(ControlReason(controlAge)); return; }
        if (_abandonedReopens >= AbandonedReopensBeforeExit) { Exit($"{_abandonedReopens} controller reopens abandoned"); return; }

        if (action.LatchAll && (_latch is null || _latch.IsCompleted))
        {
            var reason = controlAge > TimeSpan.FromSeconds(5)
                ? ControlReason(controlAge)
                : $"temperatures {Seconds(temperatureAge)} s old";
            _latch = Start(() => _target.LatchAllAsync(reason));
        }

        foreach (var key in action.ReopenKeys)
        {
            if (_reopens.ContainsKey(key)) continue; // the previous reopen of this key is still running
            _reopens[key] = (Start(() => _target.ReopenAsync(key)), now);
        }
    }

    private void Exit(string reason)
    {
        _exited = true;
        var final = Start(() => _target.EnterFinalFailSafeAsync(reason));
        bool finished;
        try { finished = final.Wait(FinalWait); }
        catch (AggregateException) { finished = true; } // it ended, with an error (logged by Start's continuation)
        var line = LogInBackground($"Exiting so Windows restarts the service ({reason}); "
            + (finished ? "final fail-safe finished" : "final fail-safe did not finish in 2 s"));
        try { line.Wait(ExitLogWait); }
        catch (AggregateException) { /* the log could not be written; exit anyway */ }
        _exit();
    }

    /// <summary>Runs the action on the thread pool, so even a target that blocks before its first await cannot hold this thread.</summary>
    private Task Start(Func<Task> action)
    {
        var task = Task.Run(action);
        task.ContinueWith(t => _log.Error("Watchdog action failed: " + t.Exception!.GetBaseException().Message),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    /// <summary>Writes an error line on the thread pool: FileLog can block on a stalled disk, and this thread must not.</summary>
    private Task LogInBackground(string line) => Task.Run(() => _log.Error(line));

    private static string ControlReason(TimeSpan controlAge) => $"control tick {Seconds(controlAge)} s old";

    private static string Seconds(TimeSpan t) => t.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);
}
