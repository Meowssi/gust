using System.Text.Json.Nodes;
using Gust.Core.Devices;
using Gust.Core.Engine;
using Gust.Core.Ipc;
using Gust.Core.Logging;
using Gust.Core.Safety;
using Gust.Core.Sensors;
using Gust.Core.Settings;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Engine;

/// <summary>
/// A real v1 PC: a v1 settings.json, three USB controllers (15 ports). The whole path is file, move, engine, and the
/// fans must behave exactly as v1 did.
/// </summary>
public sealed class V1IdentityTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private static readonly string[] Keys = ["quad-1", "quad-2", "trio-1"];

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gust-v1identity-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FakeDiscovery _discovery;
    private readonly FileLog _log;
    private readonly SettingsStore _store;
    private readonly TimeSpan _t0;

    public V1IdentityTests()
    {
        Directory.CreateDirectory(_dir);
        _discovery = FakeDiscovery.TwoQuadsOneTrio(_clock);
        _log = new FileLog(Path.Combine(_dir, "logs"), "gust", "[Gust]", _clock);
        _store = new SettingsStore(Path.Combine(_dir, "settings.json"), _log);
        _t0 = _clock.Now;
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private string SettingsPath => Path.Combine(_dir, "settings.json");

    private static string V1Text(string mode, int allManualSpeed) => $$"""
        {
          "version": 1,
          "mode": "{{mode}}",
          "allManualSpeed": {{allManualSpeed}},
          "controllerManualSpeeds": {},
          "curve": [ { "tempC": 50, "speedPercent": 50 }, { "tempC": 80, "speedPercent": 100 } ],
          "lighting": { "effect": "Rainbow", "color": { "r": 255, "g": 255, "b": 255 }, "brightnessPercent": 100, "speed": 2 }
        }
        """;

    /// <summary>The v1 file is written first; the engine's store moves it.</summary>
    private async Task<GustEngine> StartedFromV1(string mode, int allManualSpeed)
    {
        File.WriteAllText(SettingsPath, V1Text(mode, allManualSpeed));
        var e = new GustEngine(_discovery, _store, _log, _clock);
        await e.StartAsync().WaitAsync(Wait);
        return e;
    }

    private static void Temps(GustEngine e, double? cpu, double? gpu) =>
        e.OnTemperatures(new TemperatureSnapshot(cpu, gpu, true, [], false, true));

    private async Task Second(GustEngine e, double? cpu = 50, double? gpu = 45)
    {
        _clock.Advance(TimeSpan.FromSeconds(1));
        Temps(e, cpu, gpu);
        await e.TickAsync().WaitAsync(Wait);
    }

    private int TotalWrites() => _discovery.Opened.Sum(c => c.Writes.Count);

    private void AssertPorts(int percent, RequestPriority priority)
    {
        foreach (var key in Keys)
            for (var port = 1; port <= 5; port++)
            {
                var w = _discovery.Get(key).LastWrite(port);
                Assert.True(w is not null, $"{key} port {port}: no write");
                Assert.Equal((key, port, percent, priority), (key, port, w!.Value.Percent, w.Value.Priority));
            }
    }

    private static void AssertV1MovedAndV2Written(string dir)
    {
        Assert.True(File.Exists(Path.Combine(dir, "settings.v1.json")));
        var v2 = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "settings.json")))!;
        Assert.Equal(2, (int)v2["version"]!);
    }

    [Fact]
    public async Task V1Identity_DefaultManual100File_WritesOnlyTheStartWrites()
    {
        var e = await StartedFromV1("Manual", 100);
        for (var t = 0; t < 60; t++) await Second(e, 50, 45);

        Assert.Equal(15, TotalWrites());
        Assert.All(_discovery.Opened, c => Assert.All(c.Writes, w =>
        {
            Assert.Equal(100, w.Percent);
            Assert.Equal(RequestPriority.Urgent, w.Priority);
        }));
        AssertV1MovedAndV2Written(_dir);
    }

    [Fact]
    public async Task V1Identity_AutoFile_FollowsTheV1CurveAndSmoothing()
    {
        var e = await StartedFromV1("Auto", 100);
        AssertV1MovedAndV2Written(_dir);

        Temps(e, 65, 45);
        await e.TickAsync().WaitAsync(Wait);
        AssertPorts(75, RequestPriority.Fan); // 65 C on (50,50)-(80,100) is 75
        Assert.Equal(30, TotalWrites());

        // A drop waits out the 10 s window, exactly as v1's Engine_Auto_FollowsCurveOfHotterSource: the 75 sample
        // (taken at t = 0) is older than 10 s at t = 11.
        for (var t = 1; t <= 10; t++) await Second(e, 40, 45);
        AssertPorts(75, RequestPriority.Fan);
        Assert.Equal(30, TotalWrites());

        // The curve reads the 10 s average (steady-temps): at t = 1 it was (65 + 40) / 2 = 52.5 → 55, from t = 2 at or below 50 → 50.
        await Second(e, 40, 45); // t = 11: the 75 from t = 0 is older than 10 s; the 55 from t = 1 is held
        AssertPorts(55, RequestPriority.Fan);
        Assert.Equal(45, TotalWrites());

        await Second(e, 40, 45); // t = 12
        AssertPorts(50, RequestPriority.Fan);
        Assert.Equal(60, TotalWrites());
        foreach (var c in _discovery.Opened)
            Assert.All(c.Writes.Where(w => w.Percent == 50), w => Assert.Equal(12, (int)(w.At - _t0).TotalSeconds));
    }

    [Fact]
    public async Task V1Identity_StopAndTrayRescuePathsUnchanged()
    {
        var e = await StartedFromV1("Manual", 40);
        Temps(e, 50, 45);
        await e.TickAsync().WaitAsync(Wait);
        AssertPorts(40, RequestPriority.Fan);

        await e.EnterFinalFailSafeAsync("test").WaitAsync(Wait);
        AssertPorts(100, RequestPriority.Urgent);
        Assert.All(_discovery.Opened, c => Assert.True(c.Sealed));

        var before = TotalWrites();
        await Second(e);
        Assert.Equal(before, TotalWrites());

        // A v2 heartbeat (with Sources) whose quad-1 round trip is 11 s old: the tray rescues that controller only.
        var rules = new TrayWatchdogRules(_clock);
        rules.OnHeartbeat(new Heartbeat(2, 2000, 1000,
            [new HeartbeatController("quad-1", 11000, false, false), new HeartbeatController("quad-2", 500, false, false), new HeartbeatController("trio-1", 500, false, false)],
            [new HeartbeatSource("thermaltake", 3, false)]));
        var verdict = rules.Evaluate();
        Assert.False(verdict.AllFans);
        Assert.Equal(["quad-1"], verdict.ControllerKeys);

        var rescueDiscovery = FakeDiscovery.TwoQuadsOneTrio(_clock);
        using var rescue = new TrayRescue(rescueDiscovery, new FileLog(Path.Combine(_dir, "tray"), "tray", "[Gust tray]", _clock), _clock);
        await rescue.RoundAsync(verdict, CancellationToken.None);
        var opened = Assert.Single(rescueDiscovery.Opened);
        Assert.Equal("quad-1", opened.Info.Key);
        Assert.NotEmpty(opened.Attempts);
        Assert.All(opened.Attempts, w =>
        {
            Assert.Equal(100, w.Percent);
            Assert.Equal(RequestPriority.Urgent, w.Priority);
        });
    }
}
