using Gust.Core.Ipc;

namespace Gust.Core.Telemetry;

/// <summary>
/// The history's columns of one kind (readings, or groups): append-only for the service's run, at most <see cref="Capacity"/>, so every
/// sample lines up with the list's start (spec §6: at most 64 readings in the 24-hour history). A known key keeps its column; its name
/// follows the latest. Not thread-safe: the engine uses it under its lock.
/// </summary>
public sealed class SeriesRegistry(int capacity = SeriesRegistry.MaxReadings)
{
    public const int MaxReadings = 64;

    private readonly List<SeriesInfo> _items = [];
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);

    public int Capacity { get; } = capacity >= 1 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity));

    public IReadOnlyList<SeriesInfo> Items => _items;

    /// <summary>The key's column, added when new and there is room; null when it is new and the list is full.</summary>
    public int? Column(string key, string name)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(name);
        if (_index.TryGetValue(key, out var i))
        {
            if (_items[i].Name != name) _items[i] = new SeriesInfo(key, name);
            return i;
        }
        if (_items.Count >= Capacity) return null;
        _index[key] = _items.Count;
        _items.Add(new SeriesInfo(key, name));
        return _items.Count - 1;
    }

    /// <summary>The key's column when known, else null. Adds nothing.</summary>
    public int? Find(string key) => _index.TryGetValue(key, out var i) ? i : null;

    /// <summary>A copy of the columns.</summary>
    public IReadOnlyList<SeriesInfo> Snapshot() => [.. _items];
}
