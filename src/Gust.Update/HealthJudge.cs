using Gust.Core.Ipc;

namespace Gust.Update;

/// <param name="Done">The watch is over.</param>
/// <param name="Failure">Why the new version failed; null while watching and when it passed.</param>
public sealed record HealthVerdict(bool Done, string? Failure);

/// <summary>
/// Whether a freshly installed service is working: it answers, as the same process, with the new version and a recent control
/// tick, for 60 s (longer than the 30 s after which a hung service ends itself). "Running" alone proves nothing. Temperatures
/// are not judged: a PC can lack them for reasons no release caused. Times come from <c>IClock.Now</c>, which does not count
/// sleep.
/// </summary>
public sealed class HealthJudge
{
    public static readonly TimeSpan Watch = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(5);
    private const long MaxControlAgeMs = 5000;
    // The first heartbeats' control age still counts the start itself, which a controller slow to answer can stretch.
    private static readonly TimeSpan Settling = TimeSpan.FromSeconds(10);

    private readonly string _expected;
    private readonly TimeSpan _started;
    private readonly TimeSpan _firstWithin;
    private TimeSpan? _first;
    private TimeSpan _last;
    private int _pid;

    public HealthJudge(AppVersion expected, TimeSpan started, TimeSpan firstWithin)
    {
        ArgumentNullException.ThrowIfNull(expected);
        _expected = expected.ToString();
        _started = started;
        _firstWithin = firstWithin;
    }

    /// <param name="servicePid">The service's process now; null when it has none.</param>
    /// <param name="fresh">A heartbeat received since the last call; null when none was.</param>
    public HealthVerdict Observe(TimeSpan now, int? servicePid, Heartbeat? fresh)
    {
        if (_first is null)
        {
            if (fresh is null || servicePid is null)
                return now - _started > _firstWithin
                    ? Fail($"the new service did not answer within {_firstWithin.TotalSeconds:0} s")
                    : new HealthVerdict(false, null);
            _first = now;
            _pid = servicePid.Value;
        }
        else if (servicePid != _pid)
        {
            return Fail("the new service stopped or restarted");
        }

        if (fresh is null)
        {
            if (now - _last > MaxGap) return Fail($"the new service was silent for over {MaxGap.TotalSeconds:0} s");
        }
        else
        {
            if (fresh.Version != _expected) return Fail($"the running service reports version {fresh.Version ?? "none"}, not {_expected}");
            if (fresh.ControlAgeMs > MaxControlAgeMs && now - _first > Settling) return Fail($"fan control stood still for {fresh.ControlAgeMs / 1000.0:0.#} s");
            _last = now;
        }
        return new HealthVerdict(now - _first >= Watch, null);
    }

    /// <summary>A tray that never appeared or crashed fails the update; one the user quit (exit code 0) does not.</summary>
    /// <param name="exitCode">Null while it is still running.</param>
    public static bool TrayOk(bool seen, int? exitCode) => seen && exitCode is null or 0;

    private static HealthVerdict Fail(string why) => new(true, why);
}
