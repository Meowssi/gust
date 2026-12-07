using Gust.Core.Devices;
using Gust.Core.Logging;
using Gust.Core.Safety;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Safety;

public sealed class TrayRescueTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gust-rescue-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FakeDiscovery _discovery;
    private readonly FileLog _log;
    private readonly TrayRescue _rescue;

    private static readonly TrayVerdict AllFans = new(true, [], false);
    private static readonly TrayVerdict Clear = new(false, [], false);
    private static TrayVerdict Keys(params string[] keys) => new(false, keys, false);

    public TrayRescueTests()
    {
        _discovery = FakeDiscovery.TwoQuadsOneTrio(_clock);
        _log = new FileLog(_dir, "tray", "[Gust tray]", _clock);
        _rescue = new TrayRescue(_discovery, _log, _clock);
    }

    public void Dispose()
    {
        _rescue.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string[] LogLines() => File.Exists(_log.TodayPath) ? File.ReadAllLines(_log.TodayPath) : [];

    /// <summary>Every speed request any controller ever saw was 100%, Urgent.</summary>
    private void AssertOnly100Urgent()
    {
        foreach (var c in _discovery.Opened)
            foreach (var w in c.Attempts)
            {
                Assert.Equal(100, w.Percent);
                Assert.Equal(RequestPriority.Urgent, w.Priority);
            }
    }

    private Task<RescueStatus> Round(TrayVerdict v) => _rescue.RoundAsync(v, CancellationToken.None);

    [Fact]
    public async Task Rescue_AllFans_OpensEveryControllerWithoutInit_Writes100ToFivePorts()
    {
        var status = await Round(AllFans);

        Assert.True(status.Active);
        Assert.True(status.AllFans);
        Assert.Equal([("quad-1", false), ("quad-2", false), ("trio-1", false)], _discovery.OpenCalls);
        foreach (var c in _discovery.Opened)
        {
            Assert.Equal([1, 2, 3, 4, 5], c.Writes.Select(w => w.Port).Order());
            Assert.True(c.Sealed); // nothing but Urgent can go out on the watchdog's handles
            Assert.Equal(0, c.ReadCount);
            Assert.Equal(0, c.LightingCount);
        }
        AssertOnly100Urgent();
        Assert.Contains(LogLines(), l => l.Contains("[Gust tray] ERROR") && l.Contains("every fan"));
    }

    [Fact]
    public async Task Rescue_ListedControllersOnly_GoneOnesSkipped()
    {
        var status = await Round(Keys("quad-2", "not-present"));

        Assert.True(status.Active);
        Assert.False(status.AllFans);
        Assert.Equal(["quad-2", "not-present"], status.Keys);
        Assert.Equal([("quad-2", false)], _discovery.OpenCalls);
        Assert.Equal(5, _discovery.Get("quad-2").Writes.Count);
        AssertOnly100Urgent();
    }

    [Fact]
    public async Task Rescue_RewritesEvery2s_NotEverySecond()
    {
        await Round(AllFans);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await Round(AllFans);
        Assert.All(_discovery.Opened, c => Assert.Equal(5, c.Writes.Count));

        _clock.Advance(TimeSpan.FromSeconds(1));
        await Round(AllFans);
        Assert.All(_discovery.Opened, c => Assert.Equal(10, c.Writes.Count));
        Assert.Equal(3, _discovery.OpenCalls.Count); // opened once, kept open
        AssertOnly100Urgent();
    }

    [Fact]
    public async Task Rescue_OpenFails_LoggedOnce_RetriedEachWriteRound()
    {
        _discovery.FailOpen("quad-1", true);
        await Round(AllFans);
        _clock.Advance(TimeSpan.FromSeconds(2));
        await Round(AllFans);
        _clock.Advance(TimeSpan.FromSeconds(2));
        await Round(AllFans);

        Assert.Equal(3, _discovery.OpenCalls.Count(c => c.Key == "quad-1"));
        Assert.Single(LogLines(), l => l.Contains("quad-1") && l.Contains("Could not open"));
        Assert.Equal(15, _discovery.Get("quad-2").Writes.Count); // the others were written all along

        _discovery.FailOpen("quad-1", false);
        _clock.Advance(TimeSpan.FromSeconds(2));
        await Round(AllFans);
        Assert.Equal(5, _discovery.Get("quad-1").Writes.Count);
        AssertOnly100Urgent();
    }

    [Fact]
    public async Task Rescue_WriteThrows_ControllerDisposed_ReopenedNextRound()
    {
        await Round(Keys("quad-1"));
        var first = _discovery.Get("quad-1");
        first.SetThrowOnWrite(true);

        _clock.Advance(TimeSpan.FromSeconds(2));
        await Round(Keys("quad-1"));
        Assert.True(first.Disposed);

        _clock.Advance(TimeSpan.FromSeconds(2));
        await Round(Keys("quad-1"));
        var second = _discovery.Get("quad-1");
        Assert.NotSame(first, second);
        Assert.Equal(5, second.Writes.Count);
        AssertOnly100Urgent();
    }

    [Fact]
    public async Task Rescue_VerdictClears_DisposesAndStopsWriting()
    {
        await Round(AllFans);
        var status = await Round(Clear);

        Assert.False(status.Active);
        Assert.All(_discovery.Opened, c => Assert.True(c.Disposed));
        Assert.Contains(LogLines(), l => l.Contains("protecting again"));

        _clock.Advance(TimeSpan.FromSeconds(10));
        await Round(Clear);
        Assert.Equal(3, _discovery.OpenCalls.Count);
        Assert.All(_discovery.Opened, c => Assert.Equal(5, c.Attempts.Count));

        // A clear verdict with nothing active opens nothing and logs nothing more.
        var lines = LogLines().Length;
        await Round(Clear);
        Assert.Equal(lines, LogLines().Length);
    }

    [Fact]
    public async Task Rescue_NarrowedVerdict_ClosesControllersNoLongerListed()
    {
        await Round(AllFans);
        _clock.Advance(TimeSpan.FromSeconds(2));
        await Round(Keys("trio-1"));

        Assert.True(_discovery.Get("quad-1").Disposed);
        Assert.True(_discovery.Get("quad-2").Disposed);
        Assert.False(_discovery.Get("trio-1").Disposed);
        Assert.Equal(10, _discovery.Get("trio-1").Writes.Count);
        Assert.Equal(5, _discovery.Get("quad-1").Writes.Count);
        AssertOnly100Urgent();
    }

    [Fact]
    public async Task Rescue_Dispose_ClosesEverything()
    {
        await Round(AllFans);
        _rescue.Dispose();
        Assert.All(_discovery.Opened, c => Assert.True(c.Disposed));
    }
}
