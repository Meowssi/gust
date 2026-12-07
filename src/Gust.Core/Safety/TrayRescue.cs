using Gust.Core.Devices;
using Gust.Core.Devices.Thermaltake;
using Gust.Core.Logging;
using Gust.Core.Time;

namespace Gust.Core.Safety;

/// <param name="Active">The tray is writing 100% (red icon, notification).</param>
/// <param name="AllFans">Every controller, rather than <paramref name="Keys"/> only.</param>
/// <param name="Keys">The controllers the service is not protecting (when not <paramref name="AllFans"/>), as the verdict named them.</param>
public sealed record RescueStatus(bool Active, bool AllFans, IReadOnlyList<string> Keys)
{
    public static RescueStatus Idle { get; } = new(false, false, []);

    public bool SameAs(RescueStatus other) =>
        other is not null && Active == other.Active && AllFans == other.AllFans && Keys.SequenceEqual(other.Keys, StringComparer.Ordinal);
}

/// <summary>
/// What the tray watchdog does about a <see cref="TrayVerdict"/> (spec §8 Fail safe): while the service is
/// not protecting, it opens the affected controllers itself (shared, without Init) and writes 100% to all 5
/// ports every 2 s; when the verdict clears it closes them. For <see cref="TrayVerdict.AllFans"/> that is
/// every controller discovery finds; otherwise the verdict's keys that are present.
/// <para>
/// It writes nothing but 100%, at Urgent priority, and seals each controller it opens so no other request
/// can go out on its handle: no other speed, no lighting, no save. A controller that cannot be opened is
/// logged once and tried again at the next write round; one whose write throws is closed and reopened at
/// the next round.
/// </para>
/// <para>
/// Not thread-safe: call <see cref="RoundAsync"/> once a second from one loop and await it before the
/// next, so two rounds never overlap on a controller's queue.
/// </para>
/// </summary>
public sealed class TrayRescue : IDisposable
{
    public const int RescuePercent = 100;
    public static readonly TimeSpan WriteEvery = TimeSpan.FromSeconds(2);

    private readonly IControllerDiscovery _discovery;
    private readonly FileLog _log;
    private readonly IClock _clock;
    private readonly Dictionary<string, IFanController> _open = new(StringComparer.Ordinal);
    private RescueStatus _status = RescueStatus.Idle;
    private TimeSpan? _lastWrite;

    public TrayRescue(IControllerDiscovery discovery, FileLog log, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(discovery);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(clock);
        _discovery = discovery;
        _log = log;
        _clock = clock;
    }

    public async Task<RescueStatus> RoundAsync(TrayVerdict verdict, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        if (!verdict.AllFans && verdict.ControllerKeys.Count == 0)
        {
            if (_status.Active) _log.Info("The service is protecting again: the tray watchdog stopped writing and closed its controllers");
            CloseAll();
            _status = RescueStatus.Idle;
            _lastWrite = null;
            return _status;
        }

        var status = new RescueStatus(true, verdict.AllFans, verdict.AllFans ? [] : verdict.ControllerKeys.ToArray());
        if (!status.SameAs(_status))
        {
            _log.Error(status.AllFans
                ? "The service is not protecting: writing 100% to every fan every 2 s"
                : $"The service is not protecting controller(s) {string.Join(", ", status.Keys)}: writing 100% to their fans every 2 s");
        }
        _status = status;

        var now = _clock.Now;
        if (_lastWrite is { } last && now - last < WriteEvery) return _status;
        _lastWrite = now;

        var present = _discovery.Enumerate();
        var wanted = verdict.AllFans
            ? present
            : present.Where(p => verdict.ControllerKeys.Contains(p.Key, StringComparer.Ordinal)).ToList();

        foreach (var key in _open.Keys.Where(k => !wanted.Any(w => w.Key == k)).ToList())
            Close(key);

        foreach (var info in wanted)
        {
            if (_open.ContainsKey(info.Key)) continue;
            try
            {
                var controller = _discovery.Open(info, sendInit: false);
                controller.Seal(); // from here only Urgent requests reach the device: this class sends only 100%
                _open[info.Key] = controller;
                _log.ClearOnce("open:" + info.Key);
            }
            catch (IOException ex)
            {
                _log.Once("open:" + info.Key, $"Could not open controller {info.Key} for the 100% write: {ex.Message}; trying again every 2 s");
            }
        }

        var controllers = _open.ToList();
        var results = await Task.WhenAll(controllers.Select(p => WriteAllPortsAsync(p.Value, ct))).ConfigureAwait(false);
        if (ct.IsCancellationRequested) return _status; // stopping: an unsent write is not a device fault
        for (var i = 0; i < controllers.Count; i++)
        {
            var key = controllers[i].Key;
            switch (results[i])
            {
                case WriteResult.Acked:
                    _log.ClearOnce("write:" + key);
                    break;
                case WriteResult.NotAcked:
                    _log.Once("write:" + key, $"A 100% write to controller {key} was not acknowledged; writing again every 2 s");
                    break;
                case WriteResult.Threw:
                    _log.Once("write:" + key, $"Writing 100% to controller {key} failed; reopening it at the next round");
                    Close(key);
                    break;
            }
        }
        return _status;
    }

    public void Dispose()
    {
        CloseAll();
        _status = RescueStatus.Idle;
    }

    private enum WriteResult { Acked, NotAcked, Threw }

    private static async Task<WriteResult> WriteAllPortsAsync(IFanController controller, CancellationToken ct)
    {
        try
        {
            var writes = new Task<bool>[TtFamilies.PortCount];
            for (var port = 1; port <= TtFamilies.PortCount; port++)
                writes[port - 1] = controller.SetSpeedAsync(port, RescuePercent, RequestPriority.Urgent, ct);
            var acks = await Task.WhenAll(writes).ConfigureAwait(false);
            return acks.All(a => a) ? WriteResult.Acked : WriteResult.NotAcked;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            return WriteResult.Threw;
        }
    }

    private void Close(string key)
    {
        if (!_open.Remove(key, out var controller)) return;
        controller.Dispose();
    }

    private void CloseAll()
    {
        foreach (var key in _open.Keys.ToList()) Close(key);
    }
}
