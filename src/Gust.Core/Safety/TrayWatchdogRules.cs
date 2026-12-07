using Gust.Core.Ipc;
using Gust.Core.Time;

namespace Gust.Core.Safety;

/// <param name="AllFans">The service is not protecting any fan: the tray writes 100% to every controller.</param>
/// <param name="ControllerKeys">Controllers the service is not protecting (when <paramref name="AllFans"/> is false).</param>
/// <param name="ShouldReconnect">Connected, but no heartbeat for 5 s.</param>
public sealed record TrayVerdict(bool AllFans, IReadOnlyList<string> ControllerKeys, bool ShouldReconnect);

/// <summary>
/// The tray watchdog's decisions (spec §8). Not protecting, for every fan: no heartbeat for 5 s (connected
/// or not; counted from construction before the first), a heartbeat temperature age over 10 s, or a
/// control age over 5 s. For one controller: round-trip age over 10 s, or not obeying. Gone controllers are
/// ignored. Not thread-safe: the tray's watchdog calls it from one thread.
/// </summary>
public sealed class TrayWatchdogRules
{
    private static readonly TimeSpan NoHeartbeatAfter = TimeSpan.FromSeconds(5);
    private const long MaxTempAgeMs = 10000;
    private const long MaxControlAgeMs = 5000;
    private const long MaxRoundTripAgeMs = 10000;

    private readonly IClock _clock;
    private Heartbeat? _last;
    private TimeSpan _lastAt;
    private bool _connected;

    public TrayWatchdogRules(IClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        _lastAt = clock.Now;
    }

    public void OnHeartbeat(Heartbeat h)
    {
        ArgumentNullException.ThrowIfNull(h);
        _last = h;
        _lastAt = _clock.Now;
        _connected = true;
    }

    public void OnDisconnected() => _connected = false;

    public TrayVerdict Evaluate()
    {
        var silent = _clock.Now - _lastAt >= NoHeartbeatAfter;
        if (silent || _last is null) return new TrayVerdict(silent, [], silent && _connected);

        var allFans = _last.TempAgeMs > MaxTempAgeMs || _last.ControlAgeMs > MaxControlAgeMs;
        var keys = _last.Controllers
            .Where(c => !c.Gone && (c.RtAgeMs > MaxRoundTripAgeMs || c.NotObeying))
            .Select(c => c.Key)
            .ToList();
        return new TrayVerdict(allFans, keys, false);
    }
}
