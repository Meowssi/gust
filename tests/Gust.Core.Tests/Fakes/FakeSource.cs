using Gust.Core.Devices;
using Gust.Core.Fans;

namespace Gust.Core.Tests.Fakes;

/// <summary>
/// A fan source over a <see cref="FakeDiscovery"/>: each device has fans 1..fanCount (Read and SetSpeed, no lights).
/// Enumerate throws <see cref="EnumerateThrows"/> when set.
/// </summary>
public sealed class FakeSource(FakeDiscovery inner, string id, FanSourceKind kind, int fanCount = 3, int minPercent = 30) : IFanSource
{
    public string Id => id;
    public FanSourceKind Kind => kind;
    public Exception? EnumerateThrows { get; set; }

    /// <summary>When set, DescribeFans throws it.</summary>
    public Exception? DescribeThrows { get; set; }

    /// <summary>When true, DescribeFans puts a null entry first in its list (a misbehaving source).</summary>
    public bool DescribeAddsNull { get; set; }

    /// <summary>When set, the fan with this index is described as LikelyPump.</summary>
    public int? LikelyPumpFan { get; set; }

    /// <summary>When true, every fan also has Lighting with 12 LEDs.</summary>
    public bool Lit { get; set; }

    private int _restarts;

    /// <summary>Every TryRestartDevice call (each returns false, like the interface default).</summary>
    public int RestartCount => Volatile.Read(ref _restarts);

    public bool TryRestartDevice(string deviceKey)
    {
        Interlocked.Increment(ref _restarts);
        return false;
    }

    public IReadOnlyList<ControllerInfo> Enumerate()
    {
        if (EnumerateThrows is { } ex) throw ex;
        return inner.Enumerate();
    }

    public IReadOnlyList<FanDescriptor> DescribeFans(ControllerInfo info)
    {
        if (DescribeThrows is { } ex) throw ex;
        var fans = Enumerable.Range(1, fanCount)
            .Select(i => new FanDescriptor(new FanKey(id, info.Key, i), $"Fan {i}",
                FanCapabilities.Read | FanCapabilities.SetSpeed | (Lit ? FanCapabilities.Lighting : 0), minPercent, Lit ? 12 : 0, LikelyPump: i == LikelyPumpFan))
            .ToList();
        if (DescribeAddsNull) fans.Insert(0, null!);
        return fans;
    }

    public IFanController Open(ControllerInfo info, bool sendInit) => inner.Open(info, sendInit);
}
