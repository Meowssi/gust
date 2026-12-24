using System.Reflection;
using Gust.Core;
using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Engine;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Lighting;
using Gust.Core.Logging;
using Gust.Core.Safety;
using Gust.Core.Sensors;
using Gust.Core.Settings;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Engine;

public sealed partial class GustEngineTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private static readonly string[] Keys = ["quad-1", "quad-2", "trio-1"];

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gust-engine-test-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FakeDiscovery _discovery;
    private readonly FileLog _log;
    private readonly SettingsStore _store;
    private readonly TimeSpan _t0;

    public GustEngineTests()
    {
        Directory.CreateDirectory(_dir);
        _discovery = FakeDiscovery.TwoQuadsOneTrio(_clock);
        _log = new FileLog(Path.Combine(_dir, "logs"), "gust", "[Gust]", _clock);
        _store = new SettingsStore(Path.Combine(_dir, "settings.json"), _log);
        _t0 = _clock.Now;
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    // ---- Helpers ----

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    /// <summary>What v1 settings with these values move to: the case group, plus one custom group per controller speed that differs.</summary>
    private static GustSettings Manual(int percent, Dictionary<string, int>? perController = null) =>
        SettingsMigration.FromV1(new GustSettingsV1(1, FanMode.Manual, percent, perController ?? [], [.. FanCurve.Default], LightingSettings.Default));

    private static GustSettings Auto() =>
        SettingsMigration.FromV1(new GustSettingsV1(1, FanMode.Auto, 100, [], [.. FanCurve.Default], LightingSettings.Default));

    private readonly FakeRestarter _restarter = new();

    private GustEngine NewEngine(GustSettings settings)
    {
        _store.Save(settings);
        return new GustEngine(_discovery, _store, _log, _clock, _restarter);
    }

    private GustEngine NewEngine(IReadOnlyList<IFanSource> sources, GustSettings s)
    {
        _store.Save(s);
        return new GustEngine(sources, _store, _log, _clock);
    }

    private sealed class FakeRestarter : IDeviceRestarter
    {
        private readonly List<string> _calls = [];
        public bool Result { get; set; } = true;
        public IReadOnlyList<string> Calls { get { lock (_calls) return _calls.ToArray(); } }
        public ManualResetEventSlim? Block { get; set; }
        public bool Restart(string key) { Block?.Wait(TimeSpan.FromSeconds(10)); lock (_calls) _calls.Add(key); return Result; }
    }

    private async Task<GustEngine> Started(GustSettings settings)
    {
        var e = NewEngine(settings);
        await e.StartAsync().WaitAsync(Wait);
        return e;
    }

    private static void Temps(GustEngine e, double? cpu = 50, double? gpu = 45) =>
        e.OnTemperatures(new TemperatureSnapshot(cpu, gpu, true, [], false, true));

    private static Task Tick(GustEngine e) => e.TickAsync().WaitAsync(Wait);

    /// <summary>One simulated second: the clock moves 1 s, the sensor reports (unless null), the control tick runs.</summary>
    private async Task Second(GustEngine e, double? cpu = 50, double? gpu = 45, bool temps = true)
    {
        _clock.Advance(S(1));
        if (temps) Temps(e, cpu, gpu);
        await Tick(e);
    }

    private FakeController C(string key) => _discovery.Get(key);

    private int Elapsed(FakeWrite w) => (int)(w.At - _t0).TotalSeconds;

    /// <summary>Every port of the given controllers (latest open of each key): the last write that reached the device.</summary>
    private void AssertPorts(int percent, RequestPriority priority, params string[] keys)
    {
        foreach (var key in keys.Length == 0 ? Keys : keys)
            for (var port = 1; port <= 5; port++)
            {
                var w = C(key).LastWrite(port);
                Assert.True(w is not null, $"{key} port {port}: no write");
                Assert.Equal((key, port, percent, priority), (key, port, w!.Value.Percent, w.Value.Priority));
            }
    }

    private int TotalWrites() => _discovery.Opened.Sum(c => c.Writes.Count);
    private int TotalAttempts() => _discovery.Opened.Sum(c => c.Attempts.Count);

    /// <summary>Reads while FileLog may be appending (File.ReadAllText would make its append fail, and FileLog drops the line).</summary>
    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private string LogText()
    {
        var dir = Path.Combine(_dir, "logs");
        return Directory.Exists(dir) ? string.Concat(Directory.GetFiles(dir, "*.log").Order().Select(ReadShared)) : "";
    }

    private const string TrioMissed = "; not acknowledged: trio-1 ports 1, 2, 3, 4, 5 (no reason given)";

    /// <summary>Lines that end with exactly this level and message.</summary>
    private int LogCount(string levelAndMessage) =>
        LogText().Split(Environment.NewLine).Count(l => l.EndsWith(" [Gust] " + levelAndMessage, StringComparison.Ordinal));

    private static void WaitFor(Func<bool> condition, string what) =>
        Assert.True(SpinWait.SpinUntil(condition, Wait), "timed out waiting for " + what);

    /// <summary>Holds the FileLog's own lock on another thread, so every log call blocks: a stalled disk.</summary>
    private static IDisposable StallLog(FileLog log)
    {
        var gate = typeof(FileLog).GetField("_lock", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(log)!;
        var held = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var thread = new Thread(() => { lock (gate) { held.Set(); release.Wait(TimeSpan.FromSeconds(60)); } }) { IsBackground = true };
        thread.Start();
        Assert.True(held.Wait(Wait), "log stall started");
        return new Stall(release, thread);
    }

    private sealed class Stall(ManualResetEventSlim release, Thread thread) : IDisposable
    {
        public void Dispose()
        {
            release.Set();
            Assert.True(thread.Join(Wait));
        }
    }

    /// <summary>The service's version, last on every heartbeat.</summary>
    private static readonly string HeartbeatTail = $",\"version\":\"{BuildInfo.Number}\"}}";

    private HeartbeatController Hb(GustEngine e, string key) => e.BuildHeartbeat().Controllers.Single(c => c.Key == key);

    [Fact]
    public async Task Heartbeat_CarriesTheServiceVersion()
    {
        var e = await Started(GustSettings.Default);
        Assert.Equal(BuildInfo.Number, e.BuildHeartbeat().Version);
    }

    // ---- Tests ----

    [Fact]
    public async Task Engine_Start_Writes100AndHoldsUntilTemps()
    {
        var e = await Started(Manual(40));

        Assert.Equal(3, _discovery.Opened.Count);
        foreach (var key in Keys)
            Assert.Equal(Enumerable.Range(1, 5).Select(p => (p, 100, RequestPriority.Urgent)),
                C(key).Writes.Select(w => (w.Port, w.Percent, w.Priority)));
        Assert.Equal(1, LogCount("INFO Started: 3 controllers (quad-1, quad-2, trio-1); all fans 100% until temperatures are read"));
        Assert.Equal(1, LogCount("INFO Controller quad-1 connected (RiingQuad, 0x2260, tested)"));
        Assert.Equal(1, LogCount("INFO Controller trio-1 connected (RiingTrio, 0x2137, tested)"));
        Assert.Equal(1, LogCount("INFO Start: 15 of 15 writes at 100% acknowledged"));
        Assert.Equal([("quad-1", true), ("quad-2", true), ("trio-1", true)], _discovery.OpenCalls);

        await Tick(e);
        for (var t = 1; t <= 4; t++) await Second(e, temps: false);
        Assert.Equal(1, LogCount("INFO Waiting for temperature readings")); // the normal wait is not an alarm
        Assert.Equal(0, LogCount("ERROR Alarm: Temperatures not fresh: all fans 100%"));
        Assert.Equal(15, TotalWrites());   // nothing lower, nothing at all, while there is no reading
        Assert.Equal(15, TotalAttempts());
        Assert.Equal(S(4), e.TemperatureAge);
        Assert.Contains("Waiting for temperature readings", e.BuildState().Alarms);

        Temps(e);
        await Tick(e);
        AssertPorts(40, RequestPriority.Fan);
        Assert.Equal(30, TotalWrites());
        Assert.Equal(1, LogCount("INFO Temperature readings arrived"));
        Assert.Equal(0, LogCount("ERROR Alarm: Temperatures not fresh: all fans 100%"));
    }

    [Fact]
    public async Task Engine_Auto_FollowsCurveOfHotterSource()
    {
        var e = await Started(Auto());
        Temps(e, 60, 70);
        await Tick(e);
        AssertPorts(84, RequestPriority.Fan); // 70 C on (50,50)-(80,100) is 83.3, rounded up

        // The curve reads the 10 s averages: CPU hotter once its average passes the GPU's.
        for (var t = 1; t <= 11; t++) await Second(e, 75, 60); // t = 11: CPU average 75 → 91.7 -> 92
        AssertPorts(92, RequestPriority.Fan);

        for (var t = 12; t <= 21; t++) await Second(e, 60, 70); // a drop waits out the 10 s window
        AssertPorts(92, RequestPriority.Fan);
        Assert.DoesNotContain(_discovery.Opened.SelectMany(c => c.Writes),
            w => w.Priority == RequestPriority.Fan && Elapsed(w) is > 11 and <= 21 && w.Percent < 92);

        for (var t = 22; t <= 32; t++) await Second(e, 60, 70); // both averages back: GPU 70 → 84
        AssertPorts(84, RequestPriority.Fan);
    }

    [Fact]
    public async Task Engine_Auto_NoUsableTemperature_AllFans100WithFailSafeReason()
    {
        // With no usable temperature the safety monitor's all-fans fail-safe decides (before any group's
        // own missing-input rule could). This pins the line that is logged in that situation.
        var e = await Started(Auto());
        Temps(e, 61, 70);
        await Tick(e);
        AssertPorts(84, RequestPriority.Fan);

        await Second(e, null, null);
        AssertPorts(100, RequestPriority.Fan);
        // A value whose latest read failed is shown as n/a, not as its 10 s average.
        Assert.Equal(1, LogCount("INFO Fail-safe: temperatures not fresh 100% (CPU n/a, GPU n/a)"));
    }

    [Fact]
    public async Task Engine_Manual_PerController()
    {
        // v1's per-controller speed for quad-2 moved to its own group, ctrl-1.
        var e = await Started(Manual(40, new() { ["quad-2"] = 70 }));
        Temps(e);
        await Tick(e);
        AssertPorts(40, RequestPriority.Fan, "quad-1", "trio-1");
        AssertPorts(70, RequestPriority.Fan, "quad-2");

        e.Apply(new SetGroupManual(MessageCodec.ProtocolVersion, "case", 55));
        await Second(e);
        AssertPorts(55, RequestPriority.Fan, "quad-1", "trio-1");
        AssertPorts(70, RequestPriority.Fan, "quad-2");
        Assert.Equal(10, C("quad-2").Writes.Count); // start + one round; the case group's change did not touch ctrl-1
        Assert.Equal(15, C("trio-1").Writes.Count);
        var groups = e.BuildState().Groups;
        Assert.Equal((55, 70), (groups.Single(g => g.Id == "case").ManualSpeed, groups.Single(g => g.Id == "ctrl-1").ManualSpeed));
        Assert.Equal(55, _store.Load().Group("case").ManualSpeed);
        Assert.Equal(1, LogCount("INFO Group Case fans manual 55%"));
    }

    [Fact]
    public async Task Engine_SetAllManual_SetsEveryNonPumpGroup()
    {
        var e = await Started(Manual(40, new() { ["quad-2"] = 70 }));
        Temps(e);
        await Tick(e);
        AssertPorts(70, RequestPriority.Fan, "quad-2");

        e.Apply(new SetAllManual(MessageCodec.ProtocolVersion, 60));
        await Second(e);
        AssertPorts(60, RequestPriority.Fan);
        var saved = _store.Load();
        Assert.Equal((60, 60, 100), (saved.Group("case").ManualSpeed, saved.Group("ctrl-1").ManualSpeed, saved.Group("pump").ManualSpeed));
        var state = e.BuildState();
        Assert.All(state.Groups.Where(g => g.Id is "case" or "ctrl-1"), g => Assert.Equal(60, g.ManualSpeed));
        Assert.Equal(100, state.Groups.Single(g => g.Id == "pump").ManualSpeed);
        Assert.Equal(100, state.Groups.Single(g => g.Id == "gpu").ManualSpeed); // no fans: left as it is
        Assert.Equal(1, LogCount("INFO All fans manual 60% (pump groups left as they are)"));
    }

    [Fact]
    public async Task Engine_OptionalGpuNaN_CaseAuto_AllFans100Emergency()
    {
        // No discrete GPU (its reading is optional), the case group Auto: a NaN GPU reading counts as hot for the emergency rule.
        var e = await Started(Auto());
        OptionalGpu(e, 60, 45);
        await Tick(e);
        AssertPorts(67, RequestPriority.Fan);

        await SecondOptionalGpu(e, 60, double.NaN);
        AssertPorts(100, RequestPriority.Fan);
        // The NaN read trips at once; a value whose latest read failed is shown as n/a, not as its average.
        Assert.Equal(1, LogCount("INFO Emergency: temperature too high 100% (CPU 60.0 °C, GPU n/a)"));
        Assert.Equal(1, LogCount("ERROR Alarm: Emergency temperature: all fans 100%"));
        Assert.Contains("Emergency temperature: all fans 100%", e.BuildState().Alarms);
    }

    [Fact]
    public async Task Engine_HungSensor_GoesTo100()
    {
        var e = await Started(Manual(40));
        Temps(e); // the last reading, at t = 0
        await Tick(e);
        AssertPorts(40, RequestPriority.Fan);

        for (var t = 1; t <= 10; t++) await Second(e, temps: false);
        AssertPorts(40, RequestPriority.Fan);
        Assert.Equal(30, TotalWrites());
        Assert.Equal(S(10), e.TemperatureAge);

        await Second(e, temps: false); // t = 11: the reading is older than 10 s
        AssertPorts(100, RequestPriority.Fan);
        Assert.Equal(45, TotalWrites());
        Assert.All(_discovery.Opened.SelectMany(c => c.Writes).Where(w => w.Percent == 100 && w.Priority == RequestPriority.Fan),
            w => Assert.Equal(11, Elapsed(w)));
        Assert.Equal(1, LogCount("ERROR Alarm: Temperatures not fresh: all fans 100%"));
    }

    [Fact]
    public async Task Engine_Resume_ReopensAllControllers()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e);
        AssertPorts(40, RequestPriority.Fan);

        _clock.Advance(S(5)); // asleep-and-woken: the t = 0 reading is 5 s old, still "fresh" without a re-arm
        Assert.Equal(S(5), e.TemperatureAge);
        await e.OnResumeAsync().WaitAsync(Wait);
        foreach (var key in Keys) Assert.Equal(1, C(key).ReopenCount);
        AssertPorts(100, RequestPriority.Urgent);
        Assert.All(_discovery.Opened.SelectMany(c => c.Writes).Where(w => w.Priority == RequestPriority.Urgent && Elapsed(w) == 5),
            w => Assert.Equal(100, w.Percent));
        Assert.Equal(15, _discovery.Opened.Sum(c => c.Writes.Count(w => w.Priority == RequestPriority.Urgent && Elapsed(w) == 5)));
        Assert.Equal(TimeSpan.Zero, e.ControlAge);
        Assert.Equal(TimeSpan.Zero, e.TemperatureAge); // the reading from before sleep no longer counts
        Assert.Equal(1, LogCount("INFO Resumed: controllers reopened; all fans 100% until temperatures are read"));
        Assert.Equal(1, LogCount("INFO Resume: 15 of 15 writes at 100% acknowledged"));

        // The start gate is re-armed: no reading yet, so the ticks hold 100%.
        for (var t = 0; t < 3; t++) await Second(e, temps: false);
        AssertPorts(100, RequestPriority.Urgent);
        Assert.Contains("Waiting for temperature readings", e.BuildState().Alarms);
        Assert.Equal(1, LogCount("INFO Waiting for temperature readings"));
        Assert.Equal(0, LogCount("ERROR Alarm: Temperatures not fresh: all fans 100%"));

        await Second(e);
        AssertPorts(40, RequestPriority.Fan);
        Assert.Equal(1, LogCount("INFO Temperature readings arrived"));
    }

    [Fact]
    public async Task Engine_Emergency_100InManual40()
    {
        var e = await Started(Manual(40));
        Temps(e, 85, 60);
        await Tick(e);
        AssertPorts(40, RequestPriority.Fan);

        // The rule reads the 10 s averages (one read a second here), so each phase is held for 11 s.
        for (var t = 1; t <= 11; t++) await Second(e, 90, 60); // trip once the average is 90
        AssertPorts(100, RequestPriority.Fan);
        Assert.Equal(1, LogCount("ERROR Alarm: Emergency temperature: all fans 100%"));

        for (var t = 1; t <= 11; t++) await Second(e, 85, 75); // CPU not below 80 yet: holds (GPU average climbs to 75)
        for (var t = 1; t <= 11; t++) await Second(e, 79, 75); // CPU below 80, GPU not below 75: holds
        AssertPorts(100, RequestPriority.Fan);
        Assert.Equal(45, TotalWrites());

        await Second(e, 79, 74); // GPU average 74.9: clear
        AssertPorts(40, RequestPriority.Fan);
        Assert.Equal(1, LogCount("INFO Alarm cleared: Emergency temperature: all fans 100%"));

        await Second(e, 60, 90); // GPU trips on its own (one read at the backstop)
        AssertPorts(100, RequestPriority.Fan);
    }

    [Fact]
    public async Task Engine_RewritesWhenControllerReportsDifferent()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e); // t = 0: reads, then writes 40
        C("quad-1").SetReportedOverride(3, 70);
        C("quad-2").SetReportedOverride(1, 42); // within 2 points: left alone

        await Second(e); // t = 1: no read
        await Second(e); // t = 2: read, quad-1 port 3 rewritten
        await Second(e); // t = 3
        await Second(e); // t = 4: still wrong, rewritten again, logged once per run
        Assert.Equal(1, LogCount("INFO Controller quad-1 port 3 reports 70%, target 40%; rewriting"));

        C("quad-1").SetReportedOverride(3, null);
        await Second(e); // t = 5
        await Second(e); // t = 6: reports 40, the run ends
        C("quad-1").SetReportedOverride(3, 75);
        await Second(e); // t = 7
        await Second(e); // t = 8: a new run
        Assert.Equal(1, LogCount("INFO Controller quad-1 port 3 reports 75%, target 40%; rewriting"));

        Assert.Equal([0, 2, 4, 8], C("quad-1").Writes.Where(w => w.Port == 3 && w.Priority == RequestPriority.Fan).Select(Elapsed));
        Assert.All(C("quad-1").Writes.Where(w => w.Priority == RequestPriority.Fan), w => Assert.Equal(40, w.Percent));
        Assert.Equal([0], C("quad-2").Writes.Where(w => w.Port == 1 && w.Priority == RequestPriority.Fan).Select(Elapsed));
        Assert.Equal(33, TotalWrites()); // 15 at start, 15 at t = 0, three rewrites of one port
    }

    [Fact]
    public async Task Engine_GoneControllerWithFans_OthersTo100_AndAlarm()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e); // t = 0: fans read with RPM, 40 written
        var oldTrio = C("trio-1");
        _discovery.Remove("trio-1");
        for (var t = 1; t <= 4; t++) await Second(e);
        AssertPorts(40, RequestPriority.Fan);

        await Second(e); // t = 5: re-enumeration finds trio-1 gone
        AssertPorts(100, RequestPriority.Fan, "quad-1", "quad-2");
        Assert.Equal(10, oldTrio.Writes.Count);
        Assert.True(oldTrio.Disposed);
        Assert.Equal(1, LogCount("INFO Controller trio-1 disconnected"));
        Assert.Equal(1, LogCount("ERROR Alarm: Controller trio-1 disconnected with fans running"));
        var state = e.BuildState();
        Assert.Contains("Controller trio-1 disconnected with fans running", state.Alarms);
        Assert.True(state.Controllers.Single(c => c.Key == "trio-1").Gone);
        Assert.Equal(new HeartbeatController("trio-1", 1000, false, true), e.BuildHeartbeat().Controllers.Single(c => c.Key == "trio-1"));
        Assert.Equal(("trio-1", false, true), e.ControllerHealth.Single(h => h.Key == "trio-1"));

        // It comes back and opens at the next 5 s re-enumeration.
        _discovery.Add(FakeDiscovery.Trio("trio-1", 0x2137));
        for (var t = 6; t <= 9; t++) await Second(e);
        AssertPorts(100, RequestPriority.Fan, "quad-1", "quad-2");
        await Second(e); // t = 10
        Assert.Equal(4, _discovery.Opened.Count);
        Assert.Equal(("trio-1", true), _discovery.OpenCalls[^1]);
        AssertPorts(40, RequestPriority.Fan); // others back down, the new trio-1 handle at 40
        Assert.Equal(2, LogCount("INFO Controller trio-1 connected (RiingTrio, 0x2137, tested)"));
        Assert.Equal(1, LogCount("INFO Alarm cleared: Controller trio-1 disconnected with fans running"));
        Assert.False(e.BuildState().Controllers.Single(c => c.Key == "trio-1").Gone);
    }

    [Fact]
    public async Task Engine_UncleanTrayDisconnect_Holds100UntilHello()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e);
        e.OnTrayGoodbye(); // a clean quit changes nothing
        await Second(e);
        AssertPorts(40, RequestPriority.Fan);
        Assert.Equal(30, TotalWrites());

        e.OnTrayLostWithoutGoodbye();
        await Second(e);
        AssertPorts(100, RequestPriority.Fan);
        for (var t = 0; t < 20; t++) await Second(e); // no time limit
        AssertPorts(100, RequestPriority.Fan);
        Assert.Equal(45, TotalWrites());
        Assert.Equal(1, LogCount("ERROR Tray disconnected without goodbye; holding all fans at 100% until a tray connects"));

        e.OnTrayHello();
        await Second(e);
        AssertPorts(40, RequestPriority.Fan);
        Assert.Equal(1, LogCount("INFO Tray connected; 100% hold released"));
        Assert.Equal(1, LogCount("INFO Tray said goodbye"));
    }

    [Fact]
    public async Task Engine_PipeUnhealthy_Holds100()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e);
        e.SetPipeHealthy(true); // healthy already: nothing changes, nothing logged
        e.SetPipeHealthy(false);
        await Second(e);
        AssertPorts(100, RequestPriority.Fan);
        e.SetPipeHealthy(false);
        await Second(e);
        Assert.Equal(1, LogCount("ERROR Pipe unavailable; holding all fans at 100%"));

        e.SetPipeHealthy(true);
        await Second(e);
        AssertPorts(40, RequestPriority.Fan);
        Assert.Equal(1, LogCount("INFO Pipe healthy; hold released"));
    }

    [Fact]
    public async Task Engine_Apply_InvalidCommandIgnoredAndLogged()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e);

        e.Apply(new SetAllManual(MessageCodec.ProtocolVersion, 29));
        e.Apply(new SetGroupManual(MessageCodec.ProtocolVersion, "case", 101));
        e.Apply(new SetGroupCurve(MessageCodec.ProtocolVersion, "case", [new CurvePoint(50, 50)]));
        e.Apply(new SetGroupInput(MessageCodec.ProtocolVersion, "case", (GroupInput)7));
        e.Apply(new SetGroupMode(MessageCodec.ProtocolVersion, "Bad Id", FanMode.Auto));
        e.Apply(new SetMode(1, FanMode.Auto));
        e.Apply(new SetLighting(MessageCodec.ProtocolVersion, GustSettings.Default.Lighting with { Speed = 9 }));
        e.Apply("reboot");
        await Second(e);

        AssertPorts(40, RequestPriority.Fan);
        Assert.Equal(30, TotalWrites());
        var saved = _store.Load();
        Assert.Equal(40, saved.Group("case").ManualSpeed);
        Assert.Equal(FanMode.Manual, saved.Group("case").Mode);
        Assert.Equal(GroupInput.CpuGpuHotter, saved.Group("case").Input);
        Assert.Equal(GustSettings.Default.Group("case").Curve, saved.Group("case").Curve);
        Assert.Equal(GustSettings.Default.Lighting, saved.Lighting);
        Assert.Equal(1, LogCount("ERROR Ignored setAllManual: speed 29 is outside 30-100"));
        Assert.Equal(1, LogCount("ERROR Ignored setGroupManual: speed 101 is outside 30-100"));
        Assert.Equal(1, LogCount("ERROR Ignored setGroupCurve: curve has 1 points, needs 2-8"));
        Assert.Equal(1, LogCount("ERROR Ignored setGroupInput: unknown input"));
        Assert.Equal(1, LogCount("ERROR Ignored setGroupMode: group id 'Bad Id' may only use a-z, 0-9 and -"));
        Assert.Equal(1, LogCount("ERROR Ignored setMode: version 1 is not 8"));
        Assert.Equal(1, LogCount("ERROR Ignored setLighting: lighting speed 9 is outside 1-4"));
        Assert.Equal(1, LogCount("ERROR Ignored unknown command String"));
    }

    [Fact]
    public async Task Engine_FinalFailSafe_LaterTickCannotLower()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e);
        AssertPorts(40, RequestPriority.Fan);
        e.SubmitLightingFrame(TimeSpan.Zero);
        Assert.All(_discovery.Opened, c => Assert.Equal(5, c.LightingCount));

        await e.EnterFinalFailSafeAsync("test").WaitAsync(Wait);
        AssertPorts(100, RequestPriority.Urgent);
        Assert.All(_discovery.Opened, c => Assert.True(c.Sealed));
        Assert.Equal(1, LogCount("ERROR Final fail-safe (test): controllers sealed, all fans set to 100%"));
        Assert.Equal(1, LogCount("ERROR Final fail-safe: 15 of 15 writes acknowledged"));

        int attempts = TotalAttempts(), reads = _discovery.Opened.Sum(c => c.ReadCount);
        e.Apply(new SetAllManual(MessageCodec.ProtocolVersion, 40));
        for (var t = 0; t < 6; t++) await Second(e); // Manual 40, fresh temperatures, a re-enumeration
        e.SubmitLightingFrame(S(1));
        Assert.Equal(attempts, TotalAttempts()); // not even refused writes: the tick returned at once
        Assert.Equal(reads, _discovery.Opened.Sum(c => c.ReadCount));
        Assert.All(_discovery.Opened, c => Assert.Equal(5, c.LightingCount));
        AssertPorts(100, RequestPriority.Urgent);
    }

    [Fact]
    public async Task Engine_FinalFailSafe_InFlightTickCannotLower()
    {
        var e = await Started(Manual(55));
        Temps(e);
        await Tick(e); // t = 0
        AssertPorts(55, RequestPriority.Fan);

        _clock.Advance(S(2));
        Temps(e);
        var (entered, release) = C("quad-2").BlockNextRead(3);
        var tick = e.TickAsync(); // t = 2: a read tick, held inside the read of quad-2 port 3
        await entered.Task.WaitAsync(Wait);
        Assert.False(tick.IsCompleted);

        await e.EnterFinalFailSafeAsync("stop").WaitAsync(Wait);
        int attemptsAfterFinal = TotalAttempts();
        // The held read now finishes and reports 100 (the final write) against a 55 target: a tick that
        // went on would "correct" that port back down to 55.
        release.SetResult(true);
        await tick.WaitAsync(Wait);

        AssertPorts(100, RequestPriority.Urgent);
        Assert.All(_discovery.Opened, c => Assert.True(c.Sealed));
        Assert.Equal(attemptsAfterFinal, TotalAttempts()); // the resumed tick tried no write at all
        Assert.DoesNotContain(_discovery.Opened.SelectMany(c => c.Writes), w => Elapsed(w) == 2 && w.Percent != 100);
    }

    [Fact]
    public async Task Engine_Latch_HoldsUntil30sOfNormalTicks()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e); // t = 0
        await e.LatchAllAsync("test").WaitAsync(Wait);
        Assert.True(e.Latched);
        AssertPorts(100, RequestPriority.Urgent);

        for (var t = 1; t <= 10; t++) await Second(e);
        for (var t = 11; t <= 15; t++) { _clock.Advance(S(1)); Temps(e); } // the tick stalls 6 s: the run restarts
        await Second(e); // t = 16: control age 6 s
        for (var t = 17; t <= 46; t++) await Second(e); // 30 s of normal ticks from t = 17 ends at t = 47
        Assert.True(e.Latched);
        Assert.DoesNotContain(_discovery.Opened.SelectMany(c => c.Writes), w => Elapsed(w) > 0 && w.Percent != 100);

        await Second(e); // t = 47
        Assert.False(e.Latched);
        AssertPorts(40, RequestPriority.Fan);
        Assert.All(_discovery.Opened.SelectMany(c => c.Writes).Where(w => w.Percent == 40 && Elapsed(w) > 0), w => Assert.Equal(47, Elapsed(w)));
        Assert.Equal(1, LogCount("ERROR Latched all fans at 100% (test)"));
        Assert.Equal(1, LogCount("INFO Latch cleared: control tick and temperatures normal for 30 s"));
    }

    [Fact]
    public async Task Engine_LatchAll_RepeatedCallsWriteOncePer10s()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e); // t = 0: 40 written
        _clock.Advance(S(1));
        for (var t = 1; t <= 25; t++) // called every second for 25 s, t = 1 .. 25
        {
            await e.LatchAllAsync("hung").WaitAsync(Wait);
            _clock.Advance(S(1));
        }
        var latchWrites = _discovery.Opened.SelectMany(c => c.Writes).Where(w => w.Priority == RequestPriority.Urgent && Elapsed(w) > 0).ToList();
        Assert.Equal([1, 11, 21], latchWrites.Select(Elapsed).Distinct().Order());
        Assert.Equal(45, latchWrites.Count);
        Assert.All(latchWrites, w => Assert.Equal(100, w.Percent));
        Assert.Equal(1, LogCount("ERROR Latched all fans at 100% (hung)"));
    }

    [Fact]
    public async Task Engine_LockHeld_WatchdogPathsStillWork()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e); // t = 0
        _clock.Advance(S(2));

        using var held = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var holder = new Thread(() =>
        {
            using (e.HoldLockForTest())
            {
                held.Set();
                release.Wait(TimeSpan.FromSeconds(30));
            }
        }) { IsBackground = true };
        holder.Start();
        Assert.True(held.Wait(Wait));
        try
        {
            var limit = S(3);
            Assert.Equal(S(2), await Task.Run(() => e.ControlAge).WaitAsync(limit));
            Assert.Equal(S(2), await Task.Run(() => e.TemperatureAge).WaitAsync(limit));
            Assert.Equal([("quad-1", false, false), ("quad-2", false, false), ("trio-1", false, false)],
                await Task.Run(() => e.ControllerHealth).WaitAsync(limit));
            var hb = await Task.Run(() => e.BuildHeartbeat()).WaitAsync(limit);
            Assert.Equal(
                """{"type":"heartbeat","v":8,"tempAgeMs":2000,"controlAgeMs":2000,"controllers":[{"key":"quad-1","rtAgeMs":2000,"notObeying":false,"gone":false},{"key":"quad-2","rtAgeMs":2000,"notObeying":false,"gone":false},{"key":"trio-1","rtAgeMs":2000,"notObeying":false,"gone":false}],"sources":[{"id":"tt","devices":3,"protecting":true}]""" + HeartbeatTail,
                MessageCodec.Encode(hb));

            await Task.Run(() => e.LatchAllAsync("lock test")).WaitAsync(limit);
            AssertPorts(100, RequestPriority.Urgent);
            Assert.All(_discovery.Opened, c => Assert.Equal(5, c.Writes.Count(w => w.Priority == RequestPriority.Urgent && Elapsed(w) == 2)));

            _clock.Advance(S(1));
            await Task.Run(() => e.EnterFinalFailSafeAsync("lock test")).WaitAsync(limit);
            Assert.All(_discovery.Opened, c => Assert.True(c.Sealed));
            Assert.All(_discovery.Opened, c => Assert.Equal(Enumerable.Range(1, 5).Select(p => (p, 100)),
                c.Writes.Where(w => w.Priority == RequestPriority.Urgent && Elapsed(w) == 3).Select(w => (w.Port, w.Percent))));
        }
        finally
        {
            release.Set();
            Assert.True(holder.Join(Wait));
        }
    }

    [Fact]
    public async Task Engine_ControlAge_CountsFromStart()
    {
        var e = NewEngine(Manual(40));
        Assert.Equal(TimeSpan.Zero, e.ControlAge);
        Assert.Equal(TimeSpan.Zero, e.TemperatureAge);

        _clock.Advance(S(3));
        Assert.Equal(S(3), e.ControlAge);
        Assert.Equal(S(3), e.TemperatureAge);
        Assert.Equal("""{"type":"heartbeat","v":8,"tempAgeMs":3000,"controlAgeMs":3000,"controllers":[],"sources":[{"id":"tt","devices":0,"protecting":true}]""" + HeartbeatTail, MessageCodec.Encode(e.BuildHeartbeat()));

        await e.StartAsync().WaitAsync(Wait);
        Assert.Equal(TimeSpan.Zero, e.ControlAge);
        Assert.Equal(TimeSpan.Zero, e.TemperatureAge);

        _clock.Advance(S(2));
        Assert.Equal(S(2), e.ControlAge);
        await Tick(e);
        Assert.Equal(TimeSpan.Zero, e.ControlAge);
        _clock.Advance(S(1));
        Assert.Equal(S(1), e.ControlAge);
        Assert.Equal(S(3), e.TemperatureAge); // no reading yet: counts from StartAsync
    }

    [Fact]
    public async Task Engine_TargetChange_IsLoggedWithTemps()
    {
        // v1 Auto with quad-2 at its own manual 70%: the case group and ctrl-1, both Auto on the same curve.
        var e = await Started(SettingsMigration.FromV1(new GustSettingsV1(1, FanMode.Auto, 40, new() { ["quad-2"] = 70 }, [.. FanCurve.Default], LightingSettings.Default)));
        Temps(e, 61, 70);
        await Tick(e); // t = 0
        Assert.Equal(1, LogCount("INFO Auto 84% (CPU 61.0 °C, GPU 70.0 °C)")); // every fan the same: one speed

        await Second(e, 61, 70); // t = 1: no change, no line
        Assert.Equal(1, LogCount("INFO Auto 84% (CPU 61.0 °C, GPU 70.0 °C)"));

        // The line carries the 10 s averages (what control used), not the latest read.
        await Second(e, 61, 80); // t = 2: GPU (70 + 70 + 80) / 3 = 73.3 → 89%
        Assert.Equal(1, LogCount("INFO Auto 89% (CPU 61.0 °C, GPU 73.3 °C)"));

        e.Apply(new SetMode(MessageCodec.ProtocolVersion, FanMode.Manual));
        await Second(e, 49, 46); // t = 3: one entry per group that has fans
        Assert.Equal(1, LogCount("INFO Manual: Case fans 40%, Controller 1 70% (CPU 58.0 °C, GPU 66.5 °C)"));

        e.Apply(new SetGroupMode(MessageCodec.ProtocolVersion, "ctrl-1", FanMode.Auto));
        await Second(e, 50, 45); // t = 4: the groups disagree; ctrl-1's smoother still holds the 89 from t = 2
        Assert.Equal(1, LogCount("INFO Mixed: Case fans 40%, Controller 1 89% (CPU 56.4 °C, GPU 62.2 °C)"));

        await Second(e, 50, null); // a required GPU reading missing: the fail-safe, and the GPU shown as n/a
        Assert.Equal(1, LogCount("INFO Fail-safe: temperatures not fresh 100% (CPU 55.3 °C, GPU n/a)"));
    }

    [Fact]
    public async Task Engine_OpenFailsAtStart_ReportedStuckAfter10s()
    {
        _discovery.FailOpen("trio-1", true);
        var e = await Started(Manual(40));
        Assert.Equal([("quad-1", true), ("quad-2", true), ("trio-1", true)], _discovery.OpenCalls);
        Assert.Equal(2, _discovery.Opened.Count);
        Assert.Equal(1, LogCount("ERROR Could not open controller trio-1: Access denied opening trio-1; retrying every 5 s"));
        Assert.Equal(1, LogCount("INFO Start: 10 of 10 writes at 100% acknowledged"));
        Assert.Equal(new HeartbeatController("trio-1", 0, false, false), Hb(e, "trio-1")); // listed: present, not gone, never "never"

        Temps(e);
        await Tick(e); // t = 0
        for (var t = 1; t <= 9; t++) await Second(e);
        Assert.Equal(("trio-1", false, false), e.ControllerHealth.Single(h => h.Key == "trio-1"));
        Assert.Equal(0, LogCount("ERROR Alarm: Controller trio-1 stopped answering"));

        await Second(e); // t = 10
        Assert.Equal(new HeartbeatController("trio-1", 10000, false, false), Hb(e, "trio-1"));
        Assert.Equal(("trio-1", true, false), e.ControllerHealth.Single(h => h.Key == "trio-1"));
        Assert.Equal(1, LogCount("ERROR Alarm: Controller trio-1 stopped answering"));
        var trio = e.BuildState().Controllers.Single(c => c.Key == "trio-1");
        Assert.Equal((false, true), (trio.Gone, trio.Stuck));
        Assert.All(trio.Ports, p => Assert.Equal(((int?)null, 100), (p.Rpm, p.TargetPercent)));

        await Second(e); // t = 11: the tray covers it
        Assert.Equal(new HeartbeatController("trio-1", 11000, false, false), Hb(e, "trio-1"));
        var tray = new TrayWatchdogRules(_clock);
        tray.OnHeartbeat(e.BuildHeartbeat());
        var verdict = tray.Evaluate();
        Assert.False(verdict.AllFans);
        Assert.Equal(["trio-1"], verdict.ControllerKeys);
        AssertPorts(40, RequestPriority.Fan, "quad-1", "quad-2"); // the others carry on
        Assert.Equal(3, _discovery.OpenCalls.Count(c => c.Key == "trio-1")); // start, t = 5, t = 10
        Assert.Equal(1, LogCount("ERROR Could not open controller trio-1: Access denied opening trio-1; retrying every 5 s"));

        _discovery.FailOpen("trio-1", false);
        for (var t = 12; t <= 15; t++) await Second(e); // t = 15: opens
        Assert.Equal(3, _discovery.Opened.Count);
        Assert.Equal(("trio-1", true), _discovery.OpenCalls[^1]);
        await Second(e); // t = 16
        AssertPorts(40, RequestPriority.Fan);
        Assert.Equal(1, LogCount("INFO Alarm cleared: Controller trio-1 stopped answering"));
    }

    [Fact]
    public async Task Engine_ReturningControllerOpenFails_NotGone()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e); // t = 0: fans read with RPM
        _discovery.Remove("trio-1");
        for (var t = 1; t <= 5; t++) await Second(e); // t = 5: gone with fans running
        AssertPorts(100, RequestPriority.Fan, "quad-1", "quad-2");
        for (var t = 6; t <= 15; t++) await Second(e);

        _discovery.Add(FakeDiscovery.Trio("trio-1", 0x2137));
        _discovery.FailOpen("trio-1", true);
        for (var t = 16; t <= 20; t++) await Second(e); // t = 20: listed again, the open fails
        Assert.Equal(1, LogCount("ERROR Could not open controller trio-1: Access denied opening trio-1; retrying every 5 s"));
        Assert.Equal(new HeartbeatController("trio-1", 15000, false, false), Hb(e, "trio-1")); // aged from t = 5, when it went
        Assert.Equal(("trio-1", true, false), e.ControllerHealth.Single(h => h.Key == "trio-1"));
        Assert.False(e.BuildState().Controllers.Single(c => c.Key == "trio-1").Gone);
        Assert.Equal(0, LogCount("INFO Alarm cleared: Controller trio-1 disconnected with fans running"));
        var tray = new TrayWatchdogRules(_clock);
        tray.OnHeartbeat(e.BuildHeartbeat());
        Assert.Equal(["trio-1"], tray.Evaluate().ControllerKeys); // the tray covers it at once

        for (var t = 21; t <= 24; t++) await Second(e);
        AssertPorts(100, RequestPriority.Fan, "quad-1", "quad-2"); // its fans are out of reach: still all 100
        Assert.DoesNotContain(_discovery.Opened.SelectMany(c => c.Writes), w => Elapsed(w) > 5 && w.Percent != 100);

        _discovery.FailOpen("trio-1", false);
        await Second(e); // t = 25: opens
        Assert.Equal(4, _discovery.Opened.Count);
        Assert.Equal(("trio-1", true), _discovery.OpenCalls[^1]);
        Assert.Equal(3, _discovery.OpenCalls.Count(c => c.Key == "trio-1")); // start, t = 20, t = 25
        Assert.Equal(1, LogCount("INFO Alarm cleared: Controller trio-1 disconnected with fans running"));
        AssertPorts(40, RequestPriority.Fan); // the others back to mode speed, and trio-1 written on the tick it opened
        Assert.Equal(new HeartbeatController("trio-1", 0, false, false), Hb(e, "trio-1"));
    }

    [Fact]
    public async Task Engine_GoneWithFans_KeepsTheTimeItWentAcrossRelistAndResume()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e); // t = 0: fans read with RPM
        _discovery.Remove("trio-1");
        for (var t = 1; t <= 5; t++) await Second(e); // t = 5: gone with fans running
        _discovery.Add(FakeDiscovery.Trio("trio-1", 0x2137));
        _discovery.FailOpen("trio-1", true);
        for (var t = 6; t <= 10; t++) await Second(e); // t = 10: listed, no handle
        Assert.Equal(new HeartbeatController("trio-1", 5000, false, false), Hb(e, "trio-1"));
        _discovery.Remove("trio-1");
        for (var t = 11; t <= 17; t++) await Second(e); // t = 15: unlisted again, still out of reach since t = 5
        await e.OnResumeAsync().WaitAsync(Wait); // t = 17
        _discovery.Add(FakeDiscovery.Trio("trio-1", 0x2137));
        await Second(e); // t = 18: listed again (resume re-enumerates at once), the open fails
        Assert.Equal(new HeartbeatController("trio-1", 13000, false, false), Hb(e, "trio-1"));
        Assert.Equal(0, LogCount("INFO Alarm cleared: Controller trio-1 disconnected with fans running"));
        AssertPorts(100, RequestPriority.Urgent, "quad-1", "quad-2"); // the resume's 100%, still the target
    }

    [Fact]
    public async Task Engine_OpenFailsThenSucceeds_ModeSpeedWrittenOnOpen()
    {
        _discovery.FailOpen("trio-1", true);
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e); // t = 0: the others go to 40; trio-1 has no handle
        for (var t = 1; t <= 4; t++) await Second(e);
        _discovery.FailOpen("trio-1", false);
        await Second(e); // t = 5: opens, inside the 10 s stuck window, target unchanged at 40
        Assert.Equal(("trio-1", true), _discovery.OpenCalls[^1]);
        // On this tick: the read-back at t = 6 would also catch it, so the test looks at t = 5.
        AssertPorts(40, RequestPriority.Fan);
        Assert.All(Enumerable.Range(1, 5), p => Assert.Equal(5, Elapsed(C("trio-1").LastWrite(p)!.Value)));
    }

    [Fact]
    public async Task Engine_TickThrows_LogLinesStillWritten()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e); // t = 0
        C("trio-1").SetThrowOnWrite(true);
        _clock.Advance(S(1)); // t = 1: emergency (one read at the backstop), and a write that throws
        Temps(e, 100, 60);
        var ex = await Assert.ThrowsAsync<IOException>(() => e.TickAsync().WaitAsync(Wait));
        Assert.Equal("device write threw", ex.Message);
        Assert.Equal(1, LogCount("ERROR Alarm: Emergency temperature: all fans 100%"));
        AssertPorts(100, RequestPriority.Fan, "quad-1", "quad-2");
    }

    [Fact]
    public async Task Engine_OpenAfterFinal_SealsAndWrites100()
    {
        _discovery.Remove("trio-1");
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e); // t = 0
        for (var t = 1; t <= 4; t++) await Second(e);

        _discovery.Add(FakeDiscovery.Trio("trio-1", 0x2137));
        var (entered, release) = _discovery.BlockNextOpen("trio-1");
        _clock.Advance(S(1)); // t = 5: a re-enumeration tick
        Temps(e);
        var tick = Task.Run(() => e.TickAsync());
        Assert.True(entered.Wait(Wait), "the tick is opening trio-1");
        await e.EnterFinalFailSafeAsync("stop").WaitAsync(Wait);
        release.Set();
        await tick.WaitAsync(Wait);

        var trio = C("trio-1");
        Assert.True(trio.Sealed);
        Assert.Equal(Enumerable.Range(1, 5).Select(p => (p, 100, RequestPriority.Urgent)), trio.Writes.Select(w => (w.Port, w.Percent, w.Priority)));
        Assert.Equal(5, trio.Attempts.Count); // nothing lower was even tried
        AssertPorts(100, RequestPriority.Urgent);
        Assert.Equal(("trio-1", true), _discovery.OpenCalls[^1]);
    }

    [Fact]
    public async Task Engine_WriteNotAcknowledged_RetriedAndLoggedOncePerRun()
    {
        _discovery.FailWrites("trio-1", true);
        var e = await Started(Manual(40));
        Assert.Equal(1, LogCount("INFO Start: 10 of 15 writes at 100% acknowledged" + TrioMissed));
        var trio = C("trio-1");
        Assert.Empty(trio.Writes);

        trio.SetFailWrites(false);
        await Tick(e); // t = 0, no reading: the target stays 100, so only trio-1's unacknowledged ports are written
        Assert.Equal(Enumerable.Range(1, 5).Select(p => (p, 100, RequestPriority.Fan)), trio.Writes.Select(w => (w.Port, w.Percent, w.Priority)));
        Assert.Equal(15, TotalWrites());

        await Second(e); // t = 1
        AssertPorts(40, RequestPriority.Fan);

        var quad = C("quad-1");
        quad.SetFailWrites(true);
        e.Apply(new SetAllManual(MessageCodec.ProtocolVersion, 60));
        await Second(e); // t = 2: not acknowledged
        await Second(e); // t = 3: retried
        const string line = "INFO Controller quad-1 did not acknowledge a speed write; retrying every second";
        Assert.Equal(1, LogCount(line));

        quad.SetFailWrites(false);
        await Second(e); // t = 4: acknowledged, the run ends
        await Second(e); // t = 5: nothing left to retry
        Assert.Equal([2, 3, 4], quad.Attempts.Where(w => w.Port == 1 && w.Percent == 60).Select(Elapsed));
        AssertPorts(60, RequestPriority.Fan, "quad-1");
        Assert.Equal(1, LogCount(line));

        quad.SetFailWrites(true);
        e.Apply(new SetAllManual(MessageCodec.ProtocolVersion, 70));
        await Second(e); // t = 6: a new run
        Assert.Equal(2, LogCount(line));
    }

    [Fact]
    public async Task Engine_StalledLog_SafetyWritesStillLand()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e); // t = 0
        Task tick, latch, final;
        using (StallLog(_log))
        {
            _clock.Advance(S(1)); // t = 1: emergency (one read at the backstop)
            Temps(e, 100, 60);
            tick = Task.Run(() => e.TickAsync());
            WaitFor(() => Keys.All(k => Enumerable.Range(1, 5).All(p => C(k).LastWrite(p) is { Percent: 100, Priority: RequestPriority.Fan })),
                "the emergency writes, before the tick's log lines");
            await Task.Run(() => e.BuildState()).WaitAsync(S(3)); // the tick waits on the log without holding the lock
            await Task.Run(() => Temps(e, 100, 60)).WaitAsync(S(3));
            Assert.False(tick.IsCompleted);

            _clock.Advance(S(1)); // t = 2
            latch = Task.Run(() => e.LatchAllAsync("stall"));
            WaitFor(() => _discovery.Opened.All(c => c.Writes.Count(w => w.Priority == RequestPriority.Urgent && Elapsed(w) == 2) == 5), "latch writes");

            _clock.Advance(S(1)); // t = 3
            final = Task.Run(() => e.EnterFinalFailSafeAsync("stall"));
            WaitFor(() => _discovery.Opened.All(c => c.Sealed && c.Writes.Count(w => w.Priority == RequestPriority.Urgent && Elapsed(w) == 3) == 5),
                "final fail-safe sealed and wrote 100% before logging");
            Assert.False(latch.IsCompleted);
            Assert.False(final.IsCompleted);
        }
        await Task.WhenAll(tick, latch, final).WaitAsync(Wait);
        Assert.Equal(1, LogCount("ERROR Alarm: Emergency temperature: all fans 100%"));
        Assert.Equal(1, LogCount("ERROR Latched all fans at 100% (stall)"));
        Assert.Equal(1, LogCount("ERROR Final fail-safe (stall): controllers sealed, all fans set to 100%"));
        Assert.Equal(1, LogCount("ERROR Final fail-safe: 15 of 15 writes acknowledged"));
    }

    [Fact]
    public async Task Engine_FinalFailSafe_ShortWrite_NamesControllerPortAndReason()
    {
        var e = await Started(Manual(40));
        C("trio-1").FailPort(3);
        C("trio-1").SetWhyNot("no reply within 250 ms");

        await e.EnterFinalFailSafeAsync("test").WaitAsync(Wait);

        Assert.Equal(1, LogCount("ERROR Final fail-safe: 14 of 15 writes acknowledged; not acknowledged: trio-1 port 3 (no reply within 250 ms, twice)"));
    }

    [Fact]
    public async Task Engine_FinalFailSafe_MissedWrite_IsSentOnceMore_AfterEveryFirstWrite()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e);
        C("trio-1").FailPortOnce(1);
        C("trio-1").SetWhyNot("no reply within 250 ms");
        var before = C("trio-1").Attempts.Count;

        await e.EnterFinalFailSafeAsync("test").WaitAsync(Wait);

        AssertPorts(100, RequestPriority.Urgent);
        var sent = C("trio-1").Attempts.Skip(before).ToList();
        Assert.Equal([1, 2, 3, 4, 5, 1], sent.Select(w => w.Port));
        Assert.All(sent, w => Assert.Equal((100, RequestPriority.Urgent), (w.Percent, w.Priority)));
        Assert.Equal(1, LogCount("ERROR Final fail-safe: 15 of 15 writes acknowledged; on the second try: trio-1 port 1 (no reply within 250 ms)"));
    }

    [Fact]
    public async Task Engine_FinalFailSafe_MissesAreGroupedByControllerAndReason()
    {
        var e = await Started(Manual(40));
        C("quad-1").FailPort(1);
        C("quad-1").FailPort(4);
        C("trio-1").SetThrowOnWrite(true);

        await e.EnterFinalFailSafeAsync("test").WaitAsync(Wait);

        Assert.Equal(1, LogCount("ERROR Final fail-safe: 8 of 15 writes acknowledged; not acknowledged: "
            + "quad-1 ports 1, 4 (no reason given, twice); trio-1 ports 1, 2, 3, 4, 5 (error: device write threw, twice)"));
    }

    [Fact]
    public async Task Engine_FinalFailSafe_WriteStillRunningAtTheLimit_SaysSo()
    {
        var e = await Started(Manual(40));
        C("trio-1").HangPort(2);

        await e.EnterFinalFailSafeAsync("test").WaitAsync(Wait);

        Assert.Equal(1, LogCount("ERROR Final fail-safe: 14 of 15 writes acknowledged; not acknowledged: trio-1 port 2 (not finished within 2 s)"));
    }

    [Fact]
    public async Task Engine_Latch_ShortWrite_NamesIt()
    {
        var e = await Started(Manual(40));
        C("trio-1").FailPort(5);
        C("trio-1").SetWhyNot("the write failed after 250 ms");

        await e.LatchAllAsync("test").WaitAsync(Wait);

        Assert.Equal(1, LogCount("ERROR Latch: 14 of 15 writes acknowledged; not acknowledged: trio-1 port 5 (the write failed after 250 ms)"));
    }

    [Fact]
    public async Task Engine_ShortWrite_ReasonWithLineBreaks_StaysOnOneLine()
    {
        var e = await Started(Manual(40));
        C("trio-1").FailPort(3);
        C("trio-1").SetWhyNot("first line.\r\nsecond line\nthird");

        await e.EnterFinalFailSafeAsync("test").WaitAsync(Wait);

        Assert.Equal(1, LogCount("ERROR Final fail-safe: 14 of 15 writes acknowledged; not acknowledged: trio-1 port 3 (first line. second line third, twice)"));
    }

    [Fact]
    public async Task Engine_Reopen_ShortWrite_NamesIt()
    {
        var e = await Started(Manual(40));
        C("trio-1").FailPort(2);

        await e.ReopenAsync("trio-1").WaitAsync(Wait);

        Assert.Equal(1, LogCount("INFO Controller trio-1 stuck; reopened on a fresh handle, 4 of 5 writes at 100% acknowledged; not acknowledged: trio-1 port 2 (no reason given)"));
    }

    [Fact]
    public async Task Engine_FullSpeedWriteNotAcknowledged_WrittenAgainNextTick()
    {
        _discovery.FailWrites("trio-1", true);
        var e = await Started(Manual(40));
        for (var p = 1; p <= 5; p++) C("trio-1").SetReportedOverride(p, 100); // the read-back alone would not ask for a rewrite
        Assert.Equal(1, LogCount("INFO Start: 10 of 15 writes at 100% acknowledged" + TrioMissed));
        await Tick(e); // t = 0: no temperatures, target still 100
        Assert.Equal(5, C("trio-1").Attempts.Count(w => w.Priority == RequestPriority.Fan && w.Percent == 100));
        Assert.DoesNotContain(C("quad-1").Attempts, w => w.Priority == RequestPriority.Fan); // acknowledged at start: not written again

        await e.OnResumeAsync().WaitAsync(Wait); // still not acknowledged
        Assert.Equal(1, LogCount("INFO Resume: 10 of 15 writes at 100% acknowledged" + TrioMissed));
        await Tick(e);
        Assert.Equal(10, C("trio-1").Attempts.Count(w => w.Priority == RequestPriority.Fan && w.Percent == 100));
        Assert.DoesNotContain(C("quad-1").Attempts, w => w.Priority == RequestPriority.Fan);
    }

    [Fact]
    public async Task Engine_ReopenUnacknowledged_RestartsUsbDevice_AtMostOncePerMinute()
    {
        // Live (2026-12-05): a frozen Riing Quad refused every write on fresh handles and answered again only
        // after its USB device was restarted. A reopen with no write acknowledged restarts the device.
        _discovery.FailWrites("trio-1", true);
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e);
        C("trio-1").SetStuck(true);

        await e.ReopenAsync("trio-1").WaitAsync(Wait);
        WaitFor(() => LogCount("ERROR Controller trio-1 still not answering after a reopen; restarted its USB device") == 1, "the restart line");
        Assert.Equal(["trio-1"], _restarter.Calls);

        await e.ReopenAsync("trio-1").WaitAsync(Wait); // within a minute: no second restart
        Thread.Sleep(100);
        Assert.Single(_restarter.Calls);

        _clock.Advance(S(61));
        await e.ReopenAsync("trio-1").WaitAsync(Wait);
        WaitFor(() => _restarter.Calls.Count == 2, "a second restart after a minute");
    }

    [Fact]
    public async Task Engine_SlowUsbRestart_DoesNotHoldTheReopen()
    {
        // The watchdog abandons a reopen still running after 5 s (three abandons exit the service):
        // a slow pnputil must not keep ReopenAsync running.
        _discovery.FailWrites("trio-1", true);
        using var gate = new ManualResetEventSlim(false);
        _restarter.Block = gate;
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e);
        C("trio-1").SetStuck(true);
        await e.ReopenAsync("trio-1").WaitAsync(TimeSpan.FromSeconds(2));
        gate.Set();
        WaitFor(() => _restarter.Calls.Count == 1, "the restart ran in the background");
    }

    [Fact]
    public async Task Engine_ReopenAcknowledged_NoUsbRestart()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e);
        C("trio-1").SetStuck(true);
        await e.ReopenAsync("trio-1").WaitAsync(Wait);
        Assert.Empty(_restarter.Calls);
    }

    [Fact]
    public async Task Engine_AfterFinalFailSafe_NoUsbRestart()
    {
        _discovery.FailWrites("trio-1", true);
        var e = await Started(Manual(40));
        await e.EnterFinalFailSafeAsync("stop").WaitAsync(Wait);
        C("trio-1").SetStuck(true);
        await e.ReopenAsync("trio-1").WaitAsync(Wait);
        Assert.Empty(_restarter.Calls);
    }

    [Fact]
    public async Task Engine_UsbRestartFails_Logged()
    {
        _discovery.FailWrites("trio-1", true);
        _restarter.Result = false;
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e);
        C("trio-1").SetStuck(true);
        await e.ReopenAsync("trio-1").WaitAsync(Wait);
        WaitFor(() => LogCount("ERROR Controller trio-1 still not answering after a reopen; its USB device could not be restarted") == 1, "the failure line");
    }

    [Fact]
    public async Task Engine_Reopen_LoggedOncePerStuckRun()
    {
        const string line = "INFO Controller trio-1 stuck; reopened on a fresh handle, 5 of 5 writes at 100% acknowledged";
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e); // t = 0
        C("trio-1").SetStuck(true);
        await e.ReopenAsync("trio-1").WaitAsync(Wait);
        await Second(e); // t = 1: still stuck, the run goes on
        await e.ReopenAsync("trio-1").WaitAsync(Wait);
        Assert.Equal(1, LogCount(line));

        C("trio-1").SetStuck(false);
        await Second(e); // t = 2: answering again, the run is over
        C("trio-1").SetStuck(true);
        await e.ReopenAsync("trio-1").WaitAsync(Wait);
        Assert.Equal(2, LogCount(line));
        Assert.Equal(3, C("trio-1").ReopenCount);
    }

    [Fact]
    public async Task Engine_StalledLog_ReEnumerateTickStillWrites()
    {
        var e = await Started(Manual(40));
        Temps(e);
        await Tick(e); // t = 0
        for (var t = 1; t <= 4; t++) await Second(e);
        _discovery.Remove("trio-1"); // the t = 5 re-enumeration has a line to log
        Task tick;
        using (StallLog(_log))
        {
            _clock.Advance(S(1)); // t = 5: re-enumeration, and emergency (one read at the backstop)
            Temps(e, 100, 60);
            tick = Task.Run(() => e.TickAsync());
            WaitFor(() => new[] { "quad-1", "quad-2" }.All(k => Enumerable.Range(1, 5).All(p => C(k).LastWrite(p) is { Percent: 100, Priority: RequestPriority.Fan })),
                "the emergency writes at a re-enumeration tick, before its log lines");
            Assert.False(tick.IsCompleted);
        }
        await tick.WaitAsync(Wait);
        Assert.Equal(1, LogCount("INFO Controller trio-1 disconnected"));
        Assert.Equal(1, LogCount("ERROR Alarm: Emergency temperature: all fans 100%"));
    }
}
