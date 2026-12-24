using System.Diagnostics;
using System.ServiceProcess;
using Gust.Core;
using Gust.Core.Devices.Board;
using Gust.Core.Devices.Thermaltake;
using Gust.Core.Engine;
using Gust.Core.Lighting;
using Gust.Core.Logging;
using Gust.Core.Safety;
using Gust.Core.Settings;
using Gust.Core.Telemetry;
using Gust.Core.Time;
using Gust.Hid;
using Gust.Install;
using Gust.Sensors;

namespace Gust.Service;

/// <summary>
/// The Gust Windows service (spec Â§7, Â§8): owns the controllers from boot. <see cref="Start"/> and
/// <see cref="Stop"/> are the whole body; <c>--console</c> runs the same two in the foreground.
/// <para>
/// Threads: control (AboveNormal; StartAsync first, so fans are at 100% before anything else, then a tick
/// every 1 s), sensor (temperatures every 2 s), watchdog (every 1 s), lighting (frames, and the governor's
/// CPU figure every 1 s), guard (Thermaltake's app, every 2 s), pipe, and the temperature log (a row every 10 s). Every cadence is a deadline loop on
/// the monotonic clock, so it does not drift. Lighting and pipe wait until StartAsync has finished.
/// </para>
/// <para>
/// Fan safety comes first: stopping and every unhandled error start the engine's final fail-safe before any
/// slow work (joining threads, closing the temperature library, logging) and wait for it at most 2 s. An
/// unhandled error then logs and ends the process with exit code 1, so Windows restarts the service.
/// </para>
/// <para>
/// Nothing is written into an unsecured data folder: when <see cref="DataFolder.EnsureSecured"/> fails (the
/// folder may be someone else's, with a link that a SYSTEM write would follow), fan control carries on, but
/// the log writes nowhere, settings are the defaults and are never saved, and Thermaltake's task is not
/// touched (it could not be recorded). The failure, and any later fatal error, go to the Application event log.
/// </para>
/// </summary>
public sealed class GustService : ServiceBase
{
    private static readonly TimeSpan ControlEvery = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan TempLogEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SensorEvery = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan WatchdogEvery = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan GuardEvery = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan StaticLightingWake = TimeSpan.FromSeconds(1);
    private const int StaticResendWakes = 2; // static looks are re-sent every 2 s (inside the controllers' 3 s timeout)
    private static readonly TimeSpan FinalWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan FatalLogWait = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan JoinWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LogKeep = TimeSpan.FromDays(7);

    private readonly IClock _clock = new SystemClock();
    private readonly CancellationTokenSource _stop = new();
    private readonly ManualResetEventSlim _started = new(false);
    private readonly List<Thread> _threads = [];
    /// <summary>The LHM hub's gate: created before the engine, so MotherboardSource and the hub share it.</summary>
    private readonly object _hubGate = new();
    /// <summary>The LHM hub's GPU gate: GraphicsCardSource and the hub's graphics card chips share it.</summary>
    private readonly object _hubGpuGate = new();
    /// <summary>Null until the sensor thread has opened it; read and written with Volatile.</summary>
    private LhmHub? _hub;
    private FileLog? _log;
    private GustEngine? _engine;
    private PipeServer? _pipe;
    private bool _secured;
    private int _starting;
    private int _stopping;
    private int _failing;

    public GustService()
    {
        ServiceName = "Gust";
        CanHandlePowerEvent = true;
        CanShutdown = true;
        CanStop = true;
        AutoLog = false; // Gust logs to its own file
    }

    protected override void OnStart(string[] args) => Start();

    protected override void OnStop() => Stop("service stopping");

    protected override void OnShutdown() => Stop("Windows shutting down");

    /// <summary>
    /// 128 (<c>sc control Gust 128</c>, sent by the installer's update path): tells every connected tray to exit,
    /// because the trays hold Gust.exe open. Returns at once; other codes are ignored.
    /// </summary>
    protected override void OnCustomCommand(int command)
    {
        if (command != ServiceRegistration.CloseTraysCommand) return;
        _log?.Info("Update starting: telling every tray to exit");
        _pipe?.BroadcastCloseForUpdate();
    }

    protected override bool OnPowerEvent(PowerBroadcastStatus powerStatus)
    {
        if ((powerStatus is PowerBroadcastStatus.ResumeAutomatic or PowerBroadcastStatus.ResumeSuspend) && _engine is { } engine && _started.IsSet)
        {
            // Off the service-control thread; a failure is a bug and takes the unhandled path.
            Task.Run(() => engine.OnResumeAsync()).ContinueWith(t => Fail("resume", t.Exception!.GetBaseException()),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }
        return true;
    }

    /// <summary>
    /// Returns at once: secures the data folder (a failure goes to the event log and never stops the start; the
    /// service then writes nothing there), creates the log and the engine, and starts the threads. Slow work
    /// (opening controllers and the temperature library, the Thermaltake task check) happens off this thread.
    /// </summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref _starting, 1) != 0) return;
#if GUST_FAULT_START
        TestFault.Throw("the service fails to start");
#endif
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Fail("unhandled exception", e.ExceptionObject as Exception ?? new InvalidOperationException(e.ExceptionObject?.ToString()));
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            e.SetObserved();
            Fail("unobserved task exception", e.Exception);
        };

        try
        {
            DataFolder.EnsureSecured();
            _secured = true;
        }
        catch (Exception ex)
        {
            WriteEventLog($"Gust could not secure its data folder {DataFolder.Root}: {ex.Message}. "
                + "Fan control carries on, but nothing is written there: no log file, default settings (Manual 100%) that are never saved, "
                + "Thermaltake's startup task left as it is. Fix or remove the folder, then restart the service.");
        }

        FileLog log;
        SettingsStore store;
        if (_secured)
        {
            log = new FileLog(DataFolder.LogsPath, "gust", "[Gust]", _clock);
            log.PruneOlderThan(LogKeep);
            store = new SettingsStore(DataFolder.SettingsPath, log);
        }
        else
        {
            log = FileLog.Discard(_clock);
            store = SettingsStore.InMemory();
        }
        _log = log;
        log.Info($"Service starting (process {Environment.ProcessId}, version {BuildInfo.Version})");

        // The motherboard lists nothing until the sensor thread has opened the hub; the engine's 5 s
        // re-enumeration picks it up then. MotherboardSource calls the lambda inside the gate.
        var engine = new GustEngine(
            [
                new ThermaltakeSource(new HidDiscovery(), new UsbDeviceRestarter(log.Info)),
                new MotherboardSource(() => Volatile.Read(ref _hub)?.BoardChips() ?? [], _hubGate, _clock),
                new GraphicsCardSource(() => Volatile.Read(ref _hub)?.GpuChips() ?? [], _hubGpuGate, _clock),
            ],
            store, log, _clock);
        _engine = engine;
        _pipe = new PipeServer(engine, log, _clock, Fail);

        StartThread("control", ControlLoop, ThreadPriority.AboveNormal);
        StartThread("watchdog", WatchdogLoop);
        StartThread("sensor", SensorLoop);
        StartThread("guard", GuardLoop);
        StartThread("lighting", LightingLoop);
        StartThread("pipe", PipeLoop);
        if (_secured) StartThread("temperature log", TempLogLoop); // nothing goes into an unsecured folder
    }

    /// <summary>
    /// The final fail-safe first (waited for at most 2 s), then the threads are stopped and the stop is
    /// logged. After it nothing writes a fan below 100%.
    /// </summary>
    public void Stop(string reason)
    {
        if (Interlocked.Exchange(ref _stopping, 1) != 0) return;
        var finished = RunFinalFailSafe(reason);
        _stop.Cancel();
        var deadline = _clock.Now + JoinWait;
        var stuck = new List<string>();
        foreach (var t in _threads)
        {
            var left = deadline - _clock.Now;
            if (!t.Join(left > TimeSpan.Zero ? left : TimeSpan.Zero)) stuck.Add(t.Name ?? "?");
        }
        _log?.Info($"Service stopped ({reason}); final fail-safe "
            + (finished ? "finished" : "did not finish in 2 s")
            + (stuck.Count > 0 ? $"; threads still running: {string.Join(", ", stuck)}" : ""));
    }

    // ---- Threads ----

    private void ControlLoop()
    {
        var engine = _engine!;
        engine.StartAsync().GetAwaiter().GetResult(); // fans at 100% before anything else
        _started.Set();
#if GUST_FAULT_HANG
        var ticks = 0;
        RunEvery(() => ControlEvery, runNow: false, () =>
        {
            if (++ticks > 5) Thread.Sleep(Timeout.Infinite); // test fault: the control loop hangs
            engine.TickAsync().GetAwaiter().GetResult();
        });
#else
        RunEvery(() => ControlEvery, runNow: false, () => engine.TickAsync().GetAwaiter().GetResult());
#endif
    }

    private void WatchdogLoop()
    {
        var watchdog = new ServiceWatchdog(new ServiceWatchdogRules(_clock), _engine!, _log!, () => Environment.Exit(1));
        RunEvery(() => WatchdogEvery, runNow: false, watchdog.RunOnce);
    }

    /// <summary>
    /// Opens the shared LHM hub here, off the control thread, so opening never delays the start writes. The hub
    /// is disposed only on a normal stop, after the final fail-safe, and then closes the library only if no board
    /// control was ever written (closing would set written controls to 40%). On an error the fail-safe runs first
    /// and the process exits without disposing, so a hanging close can never hold back the 100% writes (a
    /// <c>using</c> here would close it as the exception left, before the catch-all ran).
    /// </summary>
    private void SensorLoop()
    {
        var engine = _engine!;
        LhmHub? hub = null;
        LhmTemperatureSource? source = null;
        try
        {
            hub = LhmHub.Open(_log, _hubGate, _hubGpuGate);
            Volatile.Write(ref _hub, hub);
            source = new LhmTemperatureSource(_clock, _log, hub);
            var s = source;
            RunEvery(() => SensorEvery, runNow: true, () => engine.OnTemperatures(s.Read()));
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && _stop.IsCancellationRequested))
        {
            Fail("sensor thread", ex); // never returns
        }
        try { source?.Dispose(); } // NVML only
        finally { hub?.Dispose(); } // closes only if nothing was written to a board control
    }

    /// <summary>
    /// The temperature log (spec §8): one row every 10 s into <c>logs	emps-YYYY-MM-DD.csv</c>, from StartAsync on. A failure never
    /// stops the service: it is logged once and the next row tries again.
    /// </summary>
    private void TempLogLoop()
    {
        if (!WaitForStart()) return;
        var engine = _engine!;
        var temps = new TempLog(DataFolder.LogsPath);
        RunEvery(() => TempLogEvery, runNow: true, () =>
        {
            try
            {
                if (temps.Write(engine.LogRow())) _log!.ClearOnce("templog");
                else _log!.Once("templog", $"Could not write the temperature log in {DataFolder.LogsPath}; retrying every 10 s");
            }
            catch (Exception ex) { _log!.Once("templog", $"Temperature log failed: {ex.Message}; retrying every 10 s"); }
        });
    }

    /// <summary>
    /// Kills start at once and run every 2 s; the task check (up to two 15 s schtasks runs) goes on the thread
    /// pool so it never delays them, and only when the data folder is secured (the disable must be recorded there).
    /// </summary>
    private void GuardLoop()
    {
        var guard = new ThermaltakeGuard(_log!);
        if (_secured)
        {
            Task.Run(guard.DisableStartupTask).ContinueWith(t => Fail("Thermaltake task check", t.Exception!.GetBaseException()),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }
        var fanApps = new FanAppGuard(_log!);
        RunEvery(() => GuardEvery, runNow: true, () =>
        {
            var processes = Process.GetProcesses(); // listed once for both checks: on a busy PC it is the guard's whole cost
            try
            {
                guard.KillRunning(processes); // an unexpected failure reaches the thread handler (final fail-safe, exit, restart), as in v1
                // A fan-app failure never stops the service.
                try { fanApps.Check(_engine!, processes); }
                catch (Exception ex) { _log!.Once("guard:fanapps", $"Fan app check failed: {ex.Message}; retrying every 2 s"); }
            }
            finally
            {
                foreach (var p in processes) p.Dispose();
            }
        });
    }

    /// <summary>
    /// Animated looks: one frame per 1/fps s, fps from the governor. Static looks (solid, off): a wake every 1 s,
    /// a frame every second wake (2 s) or at once when the look changed. Once a second (every fps frames, or every
    /// static wake) the governor gets this process's machine-CPU % and the look is re-read.
    /// </summary>
    private void LightingLoop()
    {
        if (!WaitForStart()) return;
        var engine = _engine!;
        var governor = new FrameGovernor(_clock);
        var cpu = new CpuMeter(_clock, () => Environment.CpuUsage.TotalTime, Environment.ProcessorCount);
        string? look = null;
        var animated = false;
        var fps = governor.FramesPerSecond;
        var wakesSinceCheck = 0; // the first wake checks (threshold 1 until the look is known)
        var wakesSinceSubmit = 0;

        RunEvery(() => animated ? TimeSpan.FromTicks(TimeSpan.TicksPerSecond / fps) : StaticLightingWake, runNow: true, () =>
        {
            var changed = false;
            if (++wakesSinceCheck >= (animated ? fps : 1))
            {
                wakesSinceCheck = 0;
                governor.ReportCpu(cpu.Sample());
                fps = governor.FramesPerSecond;
                var (now, anyAnimated) = engine.LightingSignature();
                changed = now != look;
                look = now;
                animated = anyAnimated;
            }
            if (animated || changed || ++wakesSinceSubmit >= StaticResendWakes)
            {
                engine.SubmitLightingFrame(_clock.Now);
                wakesSinceSubmit = 0;
            }
        });
    }

    private void PipeLoop()
    {
        if (!WaitForStart()) return;
        _pipe!.RunAsync(_stop.Token).GetAwaiter().GetResult();
    }

    // ---- Helpers ----

    private void StartThread(string name, Action body, ThreadPriority priority = ThreadPriority.Normal)
    {
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { /* stopping */ }
            catch (Exception ex) { Fail(name + " thread", ex); }
        })
        {
            Name = "Gust " + name,
            IsBackground = true,
            Priority = priority,
        };
        _threads.Add(thread);
        thread.Start();
    }

    /// <summary>
    /// Runs <paramref name="body"/> every period on a deadline (the next one is the last one plus the period,
    /// so it does not drift), until the service stops. A late body is followed by the next run at once, then
    /// the deadlines restart from there (no burst of catch-up runs).
    /// </summary>
    private void RunEvery(Func<TimeSpan> period, bool runNow, Action body)
    {
        var stop = _stop.Token.WaitHandle;
        var next = _clock.Now + (runNow ? TimeSpan.Zero : period());
        while (true)
        {
            var wait = next - _clock.Now;
            if (stop.WaitOne(wait > TimeSpan.Zero ? wait : TimeSpan.Zero)) return;
            body();
            next += period();
            var now = _clock.Now;
            if (next < now) next = now;
        }
    }

    /// <summary>True once StartAsync has finished; false when the service stops first.</summary>
    private bool WaitForStart()
    {
        try
        {
            _started.Wait(_stop.Token);
            return true;
        }
        catch (OperationCanceledException) { return false; }
    }

    /// <summary>Starts the final fail-safe on the thread pool (so a blocked log cannot hold the caller) and waits at most 2 s. True when it finished.</summary>
    private bool RunFinalFailSafe(string reason)
    {
        if (_engine is not { } engine) return true;
        var final = Task.Run(() => engine.EnterFinalFailSafeAsync(reason));
        try { return final.Wait(FinalWait); }
        catch (AggregateException) { return true; } // it ended, with an error
    }

    /// <summary>
    /// The unhandled-error path: final fail-safe (at most 2 s), one log line (at most 0.5 s), exit code 1 so
    /// Windows restarts the service. A second error while this runs waits for the exit.
    /// </summary>
    private void Fail(string where, Exception error)
    {
        if (Interlocked.Exchange(ref _failing, 1) != 0)
        {
            Thread.Sleep(Timeout.Infinite); // the first error is already ending the process
            return;
        }
        var finished = RunFinalFailSafe($"unhandled error in {where}");
        var line = $"Unhandled error in {where}; exiting so Windows restarts the service (final fail-safe "
            + (finished ? "finished" : "did not finish in 2 s") + $"): {error}";
        var log = _log;
        var secured = _secured; // an unsecured folder has a log that writes nowhere: the event log gets it
        var write = Task.Run(() =>
        {
            if (log is not null && secured) log.Error(line);
            else WriteEventLog(line);
        });
        try { write.Wait(FatalLogWait); }
        catch (AggregateException) { /* the line could not be written; exit anyway */ }
        Environment.Exit(1);
    }

    /// <summary>The Application event log, source Gust (the installer registers it). Never throws.</summary>
    private static void WriteEventLog(string line)
    {
        try { EventLog.WriteEntry("Gust", line, EventLogEntryType.Error); }
        catch (Exception) { /* nowhere left to report it */ }
    }
}
