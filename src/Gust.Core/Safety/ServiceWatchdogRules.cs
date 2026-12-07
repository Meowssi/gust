using Gust.Core.Time;

namespace Gust.Core.Safety;

/// <param name="ReopenKeys">Present, not gone, stuck controllers to reopen now (each at most once per 5 s).</param>
public sealed record WatchdogAction(bool LatchAll, bool ExitProcess, IReadOnlyList<string> ReopenKeys);

/// <summary>
/// The service watchdog's decisions (spec §8 Fail safe). Control age over 5 s or temperature age over
/// 10 s latches every fan at 100%; control age over 30 s exits the process so Windows restarts it.
/// No action is ever suppressed: <see cref="IClock.Now"/> does not count sleep, so sleep cannot look like
/// a hang. Not thread-safe: only the watchdog thread calls it.
/// </summary>
public sealed class ServiceWatchdogRules
{
    private static readonly TimeSpan LatchControlAge = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LatchTemperatureAge = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ExitControlAge = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ReopenEvery = TimeSpan.FromSeconds(5);

    private readonly Dictionary<string, TimeSpan> _lastReopen = new(StringComparer.Ordinal);

    public ServiceWatchdogRules(IClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        Clock = clock;
    }

    /// <summary>The clock the watchdog times its own actions with.</summary>
    internal IClock Clock { get; }

    public WatchdogAction Check(TimeSpan controlAge, TimeSpan temperatureAge, IReadOnlyCollection<(string Key, bool Stuck, bool Gone)> controllers) =>
        Check(Clock.Now, controlAge, temperatureAge, controllers);

    /// <summary>As <see cref="Check(TimeSpan, TimeSpan, IReadOnlyCollection{ValueTuple{string, bool, bool}})"/>, at a time the caller read once, so its own timing uses the same instant.</summary>
    internal WatchdogAction Check(TimeSpan now, TimeSpan controlAge, TimeSpan temperatureAge, IReadOnlyCollection<(string Key, bool Stuck, bool Gone)> controllers)
    {
        ArgumentNullException.ThrowIfNull(controllers);
        var reopen = new List<string>();
        foreach (var (key, stuck, gone) in controllers)
        {
            if (!stuck || gone) continue;
            if (_lastReopen.TryGetValue(key, out var last) && now - last < ReopenEvery) continue;
            _lastReopen[key] = now;
            reopen.Add(key);
        }
        return new WatchdogAction(
            LatchAll: controlAge > LatchControlAge || temperatureAge > LatchTemperatureAge,
            ExitProcess: controlAge > ExitControlAge,
            ReopenKeys: reopen);
    }
}
