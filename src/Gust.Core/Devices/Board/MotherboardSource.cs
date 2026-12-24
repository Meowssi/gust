using Gust.Core.Time;
using Gust.Core.Fans;

namespace Gust.Core.Devices.Board;

/// <summary>The motherboard's fan chips as a fan source. Each chip is one device; each fan header is one fan.</summary>
public sealed class MotherboardSource(Func<IReadOnlyList<IBoardChip>> chips, object gate, IClock clock)
    : ChipFanSource(FanSourceIds.Motherboard, FanSourceKind.Motherboard, ControllerFamily.Motherboard, chips, gate, clock, pumpByName: true);

/// <summary>
/// The graphics cards' fans as a fan source (spec §5). Each card is one device; each of its fans is one fan. A card fan is never taken
/// for a pump, whatever its name.
/// </summary>
public sealed class GraphicsCardSource(Func<IReadOnlyList<IBoardChip>> chips, object gate, IClock clock)
    : ChipFanSource(FanSourceIds.GraphicsCard, FanSourceKind.GraphicsCard, ControllerFamily.GraphicsCard, chips, gate, clock, pumpByName: false);

/// <summary>
/// A fan source made of fan chips (<see cref="IBoardChip"/>): the motherboard's fan chips, or the graphics cards. Each chip is one device
/// and each of its fans one fan. A chip is read when first listed, and again only when it showed no fans,
/// then or to its <see cref="BoardController"/> since: a chip that lost its fans is no longer listed, so the engine sees it as gone. Listing takes <paramref name="gate"/> (the chips' own lock) for at most <see cref="GateWait"/>.
/// </summary>
public abstract class ChipFanSource(string id, FanSourceKind kind, ControllerFamily family, Func<IReadOnlyList<IBoardChip>> chips,
    object gate, IClock clock, bool pumpByName) : IFanSource
{
    private sealed record Entry(IBoardChip Chip, IReadOnlyList<BoardHeader> Headers);

    private readonly Func<IReadOnlyList<IBoardChip>> _chips = chips ?? throw new ArgumentNullException(nameof(chips));
    private readonly object _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    private readonly IClock _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    /// <summary>How long a listing waits for the hub's gate before it counts as failed (devices kept as they are).</summary>
    public static readonly TimeSpan GateWait = TimeSpan.FromSeconds(1);

    private readonly object _cacheLock = new();
    private IReadOnlyDictionary<string, Entry> _cache = new Dictionary<string, Entry>();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _lostFans = new(); // chips whose last read showed no fans: read again at the next listing

    private readonly ControllerFamily _family = family;
    private readonly bool _pumpByName = pumpByName;

    public string Id { get; } = id ?? throw new ArgumentNullException(nameof(id));

    public FanSourceKind Kind { get; } = kind;

    public IReadOnlyList<ControllerInfo> Enumerate()
    {
        var found = new Dictionary<string, Entry>();
        var result = new List<ControllerInfo>();
        Exception? first = null;
        IReadOnlyDictionary<string, Entry> previous;
        lock (_cacheLock) previous = _cache;
        var attempted = 0;
        // A hung chip call (driver stall) holds the gate: give up after 1 s, so the engine's tick never waits on
        // it. The engine treats the throw as a failed listing and keeps this source's devices as they are.
        if (!Monitor.TryEnter(_gate, GateWait)) throw new IOException("board chip busy");
        try
        {
            foreach (var chip in _chips())
            {
                attempted++;
                if (previous.TryGetValue(chip.Id, out var known) && known.Headers.Count > 0 && !_lostFans.ContainsKey(chip.Id))
                {
                    // Already listed: its fans do not change, and its BoardController reads it every 2 s. A chip read is slow
                    // (hundreds of port reads, or a card driver call), so it is not repeated just to list the chip again.
                    found[chip.Id] = known with { Chip = chip };
                    continue;
                }
                try
                {
                    var headers = chip.Refresh();
                    found[chip.Id] = new Entry(chip, [.. headers.Where(h => h is not null)]);
                    _lostFans.TryRemove(chip.Id, out _);
                }
                catch (Exception ex)
                {
                    first ??= ex;
                    // A chip listed before stays known, so one bad read never fails the whole listing.
                    if (known is not null) found[chip.Id] = known with { Chip = chip };
                }
            }
        }
        finally
        {
            Monitor.Exit(_gate);
        }

        if (attempted > 0 && found.Count == 0 && first is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();

        lock (_cacheLock) _cache = found;

        foreach (var (id, entry) in found)
            if (entry.Headers.Count > 0)
                result.Add(InfoFor(id));
        return result;
    }

    public IReadOnlyList<FanDescriptor> DescribeFans(ControllerInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (!TryGet(info.Key, out var entry)) return [];
        return [.. entry.Headers.Select(h =>
        {
            var caps = FanCapabilities.Read;
            if (h.HasControl) caps |= FanCapabilities.SetSpeed | FanCapabilities.ReleaseToHardware;
            return new FanDescriptor(new FanKey(Id, info.Key, h.Index), h.Name, caps, Math.Max(30, h.MinPercent), 0,
                LikelyPump: _pumpByName && h.Name.Contains("Pump", StringComparison.OrdinalIgnoreCase));
        })];
    }

    public IFanController Open(ControllerInfo info, bool sendInit)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (!TryGet(info.Key, out var entry))
            throw new IOException($"Fan chip {info.Key} not found.");
        return new BoardController(InfoFor(info.Key), entry.Chip, _gate, _clock, () => _lostFans[info.Key] = 0);
    }

    private bool TryGet(string key, out Entry entry)
    {
        IReadOnlyDictionary<string, Entry> snapshot;
        lock (_cacheLock) snapshot = _cache;
        return snapshot.TryGetValue(key, out entry!);
    }

    private ControllerInfo InfoFor(string chipId) =>
        new(Key: chipId, DevicePath: chipId, ProductId: 0, Family: _family, Tested: true,
            OutputReportLength: 0, InputReportLength: 0);
}
