using Gust.Core.Devices;

namespace Gust.Core.Tests.Fakes;

/// <summary>
/// Thread-safe fake discovery. <see cref="Present"/> is what Enumerate reports; Open makes a new
/// <see cref="FakeController"/> (kept in <see cref="Opened"/>) or throws IOException for keys in FailOpen.
/// Every Open call is recorded with its sendInit flag, including the ones that throw.
/// </summary>
public sealed class FakeDiscovery : IControllerDiscovery
{
    private readonly object _lock = new();
    private readonly FakeClock _clock;
    private readonly List<ControllerInfo> _present;
    private readonly List<FakeController> _opened = [];
    private readonly List<(string Key, bool SendInit)> _openCalls = [];
    private readonly HashSet<string> _failOpen = [];
    private readonly HashSet<string> _failWrites = [];
    private readonly Dictionary<string, (ManualResetEventSlim Entered, ManualResetEventSlim Release)> _openGates = [];

    public FakeDiscovery(FakeClock clock, params ControllerInfo[] present)
    {
        _clock = clock;
        _present = [.. present];
    }

    /// <summary>Two Riing Quads and one Riing Trio: quad-1, quad-2, trio-1.</summary>
    public static FakeDiscovery TwoQuadsOneTrio(FakeClock clock) =>
        new(clock, Quad("quad-1", 0x2260), Quad("quad-2", 0x2261), Trio("trio-1", 0x2137));

    public static ControllerInfo Quad(string key, ushort pid) =>
        new(key, @"\\?\hid#" + key, pid, ControllerFamily.RiingQuad, true, 193, 193);

    public static ControllerInfo Trio(string key, ushort pid) =>
        new(key, @"\\?\hid#" + key, pid, ControllerFamily.RiingTrio, true, 193, 193);

    public IReadOnlyList<FakeController> Opened { get { lock (_lock) return _opened.ToArray(); } }

    public IReadOnlyList<(string Key, bool SendInit)> OpenCalls { get { lock (_lock) return _openCalls.ToArray(); } }

    /// <summary>The most recently opened controller for <paramref name="key"/>.</summary>
    public FakeController Get(string key) { lock (_lock) return _opened.Last(c => c.Info.Key == key); }

    public void Remove(string key) { lock (_lock) _present.RemoveAll(i => i.Key == key); }
    public void Add(ControllerInfo info) { lock (_lock) _present.Add(info); }
    public void FailOpen(string key, bool fail) { lock (_lock) { if (fail) _failOpen.Add(key); else _failOpen.Remove(key); } }

    /// <summary>Controllers opened for <paramref name="key"/> from now on start with their writes not acknowledged.</summary>
    public void FailWrites(string key, bool fail) { lock (_lock) { if (fail) _failWrites.Add(key); else _failWrites.Remove(key); } }

    /// <summary>The next Open of <paramref name="key"/> sets Entered, then waits for Release (up to 30 s) before it returns the controller.</summary>
    public (ManualResetEventSlim Entered, ManualResetEventSlim Release) BlockNextOpen(string key)
    {
        var gate = (new ManualResetEventSlim(false), new ManualResetEventSlim(false));
        lock (_lock) _openGates[key] = gate;
        return gate;
    }

    public IReadOnlyList<ControllerInfo> Enumerate() { lock (_lock) return _present.ToArray(); }

    public IFanController Open(ControllerInfo info, bool sendInit)
    {
        (ManualResetEventSlim Entered, ManualResetEventSlim Release)? gate;
        lock (_lock)
        {
            _openCalls.Add((info.Key, sendInit));
            if (_failOpen.Contains(info.Key)) throw new IOException($"Access denied opening {info.Key}");
            gate = _openGates.Remove(info.Key, out var g) ? g : null;
        }
        if (gate is { } held)
        {
            held.Entered.Set();
            held.Release.Wait(TimeSpan.FromSeconds(30));
        }
        lock (_lock)
        {
            var c = new FakeController(info, _clock);
            if (_failWrites.Contains(info.Key)) c.SetFailWrites(true);
            _opened.Add(c);
            return c;
        }
    }
}
