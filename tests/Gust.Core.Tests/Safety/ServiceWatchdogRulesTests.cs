using System.Diagnostics;
using System.Reflection;
using Gust.Core.Devices;
using Gust.Core.Engine;
using Gust.Core.Logging;
using Gust.Core.Safety;
using Gust.Core.Sensors;
using Gust.Core.Settings;
using Gust.Core.Tests.Fakes;
using Gust.Core.Time;

namespace Gust.Core.Tests.Safety;

public sealed class ServiceWatchdogRulesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gust-wd-test-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FileLog _log;

    public ServiceWatchdogRulesTests()
    {
        Directory.CreateDirectory(_dir);
        _log = new FileLog(Path.Combine(_dir, "logs"), "gust", "[Gust]", _clock);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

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

    private static int Count(string text, string part) =>
        text.Split(Environment.NewLine).Count(l => l.Contains(part, StringComparison.Ordinal));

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

    /// <summary>A clock whose second read ever comes back 500 ms late (scheduling jitter between two reads).</summary>
    private sealed class JitterClock : IClock
    {
        private int _reads;
        public TimeSpan Base { get; set; } = TimeSpan.FromHours(1);
        public TimeSpan Now => Base + (Interlocked.Increment(ref _reads) == 2 ? TimeSpan.FromMilliseconds(500) : TimeSpan.Zero);
        public DateTimeOffset UtcNow => new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }

    private static void AssertAction(WatchdogAction a, bool latch, bool exit, params string[] reopen)
    {
        Assert.Equal(latch, a.LatchAll);
        Assert.Equal(exit, a.ExitProcess);
        Assert.Equal(reopen, a.ReopenKeys);
    }

    /// <summary>A watchdog target whose device actions can be made to block or never finish.</summary>
    private sealed class FakeTarget : IWatchdogTarget
    {
        private readonly object _lock = new();
        private readonly List<string> _reopens = [];
        private int _latchStarts, _finalStarts;

        public TimeSpan ControlAge { get; set; }
        public TimeSpan TemperatureAge { get; set; }
        public IReadOnlyList<(string Key, bool Stuck, bool Gone)> ControllerHealth { get; set; } = [];

        public bool LatchNeverFinishes { get; init; }
        public bool ReopenNeverFinishes { get; init; }
        public bool FinalNeverFinishes { get; init; }

        /// <summary>When set, LatchAllAsync and ReopenAsync also block their calling thread until <see cref="Release"/>.</summary>
        public bool BlockCaller { get; init; }
        public ManualResetEventSlim Release { get; } = new(false);

        public int LatchStarts => Volatile.Read(ref _latchStarts);
        public int FinalStarts => Volatile.Read(ref _finalStarts);
        public IReadOnlyList<string> Reopens { get { lock (_lock) return _reopens.ToArray(); } }

        public Task LatchAllAsync(string reason)
        {
            Interlocked.Increment(ref _latchStarts);
            if (BlockCaller) Release.Wait(TimeSpan.FromSeconds(30));
            return LatchNeverFinishes ? new TaskCompletionSource().Task : Task.CompletedTask;
        }

        public Task ReopenAsync(string key)
        {
            lock (_lock) _reopens.Add(key);
            if (BlockCaller) Release.Wait(TimeSpan.FromSeconds(30));
            return ReopenNeverFinishes ? new TaskCompletionSource().Task : Task.CompletedTask;
        }

        public Task EnterFinalFailSafeAsync(string reason)
        {
            Interlocked.Increment(ref _finalStarts);
            return FinalNeverFinishes ? new TaskCompletionSource().Task : Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Watchdog_TickStale5s_Latches100()
    {
        var rules = new ServiceWatchdogRules(_clock);
        AssertAction(rules.Check(S(5), S(0), []), latch: false, exit: false);
        AssertAction(rules.Check(S(5) + TimeSpan.FromTicks(1), S(0), []), latch: true, exit: false);

        // End to end: a real engine whose control tick stops while temperatures stay fresh.
        var discovery = FakeDiscovery.TwoQuadsOneTrio(_clock);
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"), _log);
        store.Save(GustSettings.Default with { Groups = [.. GustSettings.Default.Groups.Select(g => g.Id == "case" ? g with { ManualSpeed = 40 } : g)] });
        var engine = new GustEngine(discovery, store, _log, _clock);
        await engine.StartAsync().WaitAsync(Wait);
        engine.OnTemperatures(new TemperatureSnapshot(50, 45, true, [], false, true));
        await engine.TickAsync().WaitAsync(Wait);
        foreach (var c in discovery.Opened)
            for (var port = 1; port <= 5; port++) Assert.Equal(40, c.LastWrite(port)!.Value.Percent);

        int exits = 0;
        var watchdog = new ServiceWatchdog(new ServiceWatchdogRules(_clock), engine, _log, () => exits++);
        _clock.Advance(S(5));
        engine.OnTemperatures(new TemperatureSnapshot(50, 45, true, [], false, true));
        watchdog.RunOnce();
        Assert.Equal(S(5), engine.ControlAge);
        Assert.Equal(0, Count(LogText(), "Latched all fans at 100%"));

        _clock.Advance(S(1));
        engine.OnTemperatures(new TemperatureSnapshot(50, 45, true, [], false, true));
        watchdog.RunOnce();
        WaitFor(() => discovery.Opened.All(c => Enumerable.Range(1, 5).All(p => c.LastWrite(p) is { Percent: 100, Priority: RequestPriority.Urgent })),
            "every port at 100% Urgent");
        Assert.True(engine.Latched);
        Assert.Equal(0, exits);
        WaitFor(() => Count(LogText(), "[Gust] ERROR Latched all fans at 100% (control tick 6.0 s old)") == 1, "latch log line");
    }

    [Fact]
    public void Watchdog_TickStale30s_Exits()
    {
        var rules = new ServiceWatchdogRules(_clock);
        AssertAction(rules.Check(S(30), S(0), []), latch: true, exit: false);
        AssertAction(rules.Check(S(30) + TimeSpan.FromTicks(1), S(0), []), latch: true, exit: true);

        var target = new FakeTarget { ControlAge = S(31) };
        int exits = 0;
        var watchdog = new ServiceWatchdog(new ServiceWatchdogRules(_clock), target, _log, () => exits++);
        watchdog.RunOnce();
        Assert.Equal(1, exits);
        Assert.Equal(1, target.FinalStarts);
        Assert.Equal(1, Count(LogText(), "[Gust] ERROR Exiting so Windows restarts the service (control tick 31.0 s old); final fail-safe finished"));

        watchdog.RunOnce(); // the process is ending: nothing more
        Assert.Equal(1, exits);
        Assert.Equal(1, target.FinalStarts);
    }

    [Fact]
    public void Watchdog_TempStale10s_Latches()
    {
        var rules = new ServiceWatchdogRules(_clock);
        AssertAction(rules.Check(S(1), S(10), []), latch: false, exit: false);
        AssertAction(rules.Check(S(1), S(10) + TimeSpan.FromTicks(1), []), latch: true, exit: false);
        AssertAction(rules.Check(S(1), S(3600), []), latch: true, exit: false); // stale temperatures never exit

        var target = new FakeTarget { ControlAge = S(1), TemperatureAge = S(11) };
        var watchdog = new ServiceWatchdog(new ServiceWatchdogRules(_clock), target, _log, () => throw new InvalidOperationException("no exit"));
        watchdog.RunOnce();
        WaitFor(() => target.LatchStarts == 1, "latch started");
    }

    [Fact]
    public void Watchdog_StuckController_ReopenOncePer5s()
    {
        var rules = new ServiceWatchdogRules(_clock);
        IReadOnlyCollection<(string, bool, bool)> health = [("a", true, false), ("b", false, false)];
        AssertAction(rules.Check(S(0), S(0), health), false, false, "a");
        for (var t = 1; t <= 4; t++)
        {
            _clock.Advance(S(1));
            var withC = t == 2 ? [("a", true, false), ("b", false, false), ("c", true, false)] : health;
            if (t == 2) AssertAction(rules.Check(S(0), S(0), withC), false, false, "c"); // each key has its own 5 s
            else AssertAction(rules.Check(S(0), S(0), withC), false, false);
        }
        _clock.Advance(S(1)); // t = 5
        AssertAction(rules.Check(S(0), S(0), health), false, false, "a");
        _clock.Advance(S(2)); // t = 7: c's 5 s have passed
        AssertAction(rules.Check(S(0), S(0), [("a", true, false), ("c", true, false)]), false, false, "c");
    }

    [Fact]
    public void Watchdog_GoneController_NotReopened()
    {
        var rules = new ServiceWatchdogRules(_clock);
        for (var t = 0; t < 12; t++)
        {
            AssertAction(rules.Check(S(0), S(0), [("gone", true, true), ("ok", false, false)]), false, false);
            _clock.Advance(S(1));
        }
    }

    [Fact]
    public void Watchdog_SlowDeviceActions_DoNotDelayChecks()
    {
        var target = new FakeTarget { LatchNeverFinishes = true, ReopenNeverFinishes = true, BlockCaller = true };
        try
        {
            int exits = 0, exitAt = 0;
            var watchdog = new ServiceWatchdog(new ServiceWatchdogRules(_clock), target, _log, () => exits++);
            for (var i = 1; i <= 40; i++)
            {
                _clock.Advance(S(1));
                target.ControlAge = S(i);
                target.ControllerHealth = i <= 6 ? [("k", true, false)] : [("k", false, false)];
                var sw = Stopwatch.StartNew();
                watchdog.RunOnce();
                if (exits == 1 && exitAt == 0)
                {
                    // The exit call may wait for the final fail-safe (2 s) and its log line (0.5 s).
                    exitAt = i;
                    Assert.True(sw.ElapsedMilliseconds < 3000, $"exit RunOnce took {sw.ElapsedMilliseconds} ms");
                }
                else Assert.True(sw.ElapsedMilliseconds < 100, $"RunOnce at control age {i} s took {sw.ElapsedMilliseconds} ms");
            }
            WaitFor(() => target.LatchStarts == 1 && target.Reopens.Count == 2, "latch and two reopens started");
            Assert.Equal(1, target.LatchStarts);       // started once, not 40 times
            Assert.Equal(["k", "k"], target.Reopens);  // t=1, then t=6 after the first was abandoned
            Assert.Equal(31, exitAt);                  // control age passed 30 s
            Assert.Equal(1, exits);
            Assert.Equal(1, target.FinalStarts);
        }
        finally
        {
            target.Release.Set();
        }
    }

    [Fact]
    public void Watchdog_Exit_WaitsAtMost2sForFinal()
    {
        var target = new FakeTarget { ControlAge = S(31), FinalNeverFinishes = true };
        int exits = 0;
        var watchdog = new ServiceWatchdog(new ServiceWatchdogRules(_clock), target, _log, () => exits++);
        var sw = Stopwatch.StartNew();
        watchdog.RunOnce();
        sw.Stop();
        Assert.Equal(1, exits);
        Assert.Equal(1, target.FinalStarts);
        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(1900), $"exited after {sw.ElapsedMilliseconds} ms, before the 2 s wait");
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(3000), $"exited after {sw.ElapsedMilliseconds} ms, later than 2 s");
        Assert.Equal(1, Count(LogText(), "[Gust] ERROR Exiting so Windows restarts the service (control tick 31.0 s old); final fail-safe did not finish in 2 s"));
    }

    [Fact]
    public void Watchdog_ReopenNeverFinishes_RetriesThenExits()
    {
        var target = new FakeTarget { ReopenNeverFinishes = true, ControllerHealth = [("k", true, false)] };
        int exits = 0;
        var watchdog = new ServiceWatchdog(new ServiceWatchdogRules(_clock), target, _log, () => exits++);
        const string abandoned = "[Gust] ERROR Reopen of controller k did not finish in 5 s; abandoned";

        watchdog.RunOnce(); // t = 0
        WaitFor(() => target.Reopens.Count == 1, "first reopen");
        for (var t = 1; t <= 15; t++)
        {
            _clock.Advance(S(1));
            watchdog.RunOnce();
            int expected = t < 5 ? 1 : t < 10 ? 2 : 3;
            if (t == 5 || t == 10) WaitFor(() => target.Reopens.Count == expected, $"reopen {expected}");
            Assert.Equal(expected, target.Reopens.Count);
            int logged = t < 5 ? 0 : t < 10 ? 1 : t < 15 ? 2 : 3;
            WaitFor(() => Count(LogText(), abandoned) == logged, $"{logged} abandon lines");
            Assert.Equal(t < 15 ? 0 : 1, exits);
        }
        Assert.Equal(1, target.FinalStarts);
        Assert.Equal(1, Count(LogText(), "[Gust] ERROR Exiting so Windows restarts the service (3 controller reopens abandoned); final fail-safe finished"));
        Assert.Equal(["k", "k", "k"], target.Reopens);
    }

    [Fact]
    public void Watchdog_ReopenRetry_5sApartWithClockJitter()
    {
        var clock = new JitterClock();
        var target = new FakeTarget { ReopenNeverFinishes = true, ControllerHealth = [("k", true, false)] };
        var watchdog = new ServiceWatchdog(new ServiceWatchdogRules(clock), target, _log, () => throw new InvalidOperationException("no exit"));
        watchdog.RunOnce(); // t = 0 (a second clock read here would come back 500 ms late)
        WaitFor(() => target.Reopens.Count == 1, "first reopen");
        for (var t = 1; t <= 10; t++)
        {
            clock.Base += S(1);
            watchdog.RunOnce();
            int expected = t < 5 ? 1 : t < 10 ? 2 : 3;
            WaitFor(() => target.Reopens.Count == expected, $"reopen {expected} at t = {t}");
            Assert.Equal(expected, target.Reopens.Count); // retried at 5 s and 10 s, never slipping to 10 s and 20 s
        }
    }

    [Fact]
    public void Watchdog_StalledLog_DoesNotDelayChecksOrExit()
    {
        var target = new FakeTarget { ReopenNeverFinishes = true };
        int exits = 0;
        var watchdog = new ServiceWatchdog(new ServiceWatchdogRules(_clock), target, _log, () => exits++);
        using (StallLog(_log))
        {
            for (var i = 1; i <= 31; i++)
            {
                _clock.Advance(S(1));
                target.ControlAge = S(i);
                target.ControllerHealth = i <= 6 ? [("k", true, false)] : [("k", false, false)];
                var sw = Stopwatch.StartNew();
                watchdog.RunOnce(); // i = 6 and 11 abandon a reopen and log it
                sw.Stop();
                if (i < 31)
                {
                    Assert.True(sw.ElapsedMilliseconds < 100, $"RunOnce at control age {i} s took {sw.ElapsedMilliseconds} ms");
                    Assert.Equal(0, exits);
                }
                else
                {
                    Assert.Equal(1, exits); // the exit line could not be written: exit after 0.5 s anyway
                    Assert.True(sw.ElapsedMilliseconds >= 450, $"exit after {sw.ElapsedMilliseconds} ms, before the 0.5 s log wait");
                    Assert.True(sw.ElapsedMilliseconds < 1500, $"exit after {sw.ElapsedMilliseconds} ms, later than the 0.5 s log wait");
                }
            }
        }
        var exitLine = "[Gust] ERROR Exiting so Windows restarts the service (control tick 31.0 s old); final fail-safe finished";
        Assert.True(SpinWait.SpinUntil(() => Count(LogText(), exitLine) == 1, Wait), "exit line missing; log was: " + LogText());
        WaitFor(() => Count(LogText(), "[Gust] ERROR Reopen of controller k did not finish in 5 s; abandoned") == 2, "abandon lines");
    }
}
