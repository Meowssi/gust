using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using Gust.Core.Time;
using Gust.Update;

namespace Gust.Install;

/// <summary>
/// <see cref="UpdateRun"/>'s steps on this PC. Each failure is logged here and thrown on; the order of steps and what a
/// failure means belong to <see cref="UpdateRun"/>.
/// </summary>
/// <param name="newExe">The verified new exe; null for the finisher, which installs nothing.</param>
internal sealed class UpdateHost(InstallLog log, UpdateMarker marker, string? newExe) : IUpdateHost
{
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(5); // every installer step is bounded; never cut a controller save short
    private static readonly TimeSpan LateStopWait = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan TrayExitWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan KillWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan HealthPoll = TimeSpan.FromSeconds(1);

    private readonly IClock _clock = new SystemClock();
    private readonly ServiceRegistration _service = new(log);
    private static UpdatePaths Paths => UpdateTrust.Paths;
    private readonly UpdateFiles _files = new(UpdateTrust.Paths);

    public void KeepPrevious(UpdateMarker m) => Step("keep a copy of the current version", () => _files.KeepPrevious(m));

    public void WriteMarker(UpdateMarker m) => Step("record the unfinished update", () => m.Save(Paths.Marker));

    public void RegisterFinisher() => Step("register the finisher task", () => UpdateTask.Register(log));

    public int RunInstall()
    {
        ArgumentException.ThrowIfNullOrEmpty(newExe);
        log.Info($"Running {newExe} --install");
        using var child = Process.Start(new ProcessStartInfo(newExe, "--install") { UseShellExecute = false, CreateNoWindow = true })
            ?? throw new InvalidOperationException("The new version's install did not start.");
        if (child.WaitForExit(InstallTimeout))
        {
            log.Info($"The new version's install ended with exit code {child.ExitCode}");
            return child.ExitCode;
        }
        log.Error($"The new version's install did not finish within {InstallTimeout.TotalMinutes:0} minutes; ending it");
        child.Kill(entireProcessTree: false); // not the tree: it may have started the tray
        child.WaitForExit(KillWait);
        return -1;
    }

    public string? CheckHealth(AppVersion expected, bool tray, TimeSpan firstWithin)
    {
        log.Info($"Checking that Gust {expected} works ({HealthJudge.Watch.TotalSeconds:0} s)");
        var judge = new HealthJudge(expected, _clock.Now, firstWithin);
        using var probe = new HeartbeatProbe(ServicePid);
        using var watch = new TrayWatch();
        while (true)
        {
            if (tray) watch.Look();
            var verdict = judge.Observe(_clock.Now, ServicePid(), probe.Take());
            if (verdict.Done)
            {
                var failure = verdict.Failure
                    ?? (tray && !HealthJudge.TrayOk(watch.Seen, watch.ExitCode) ? "the new tray did not start, or crashed" : null);
                log.Info(failure is null ? $"Gust {expected} passed the check" : $"Gust {expected} failed the check: {failure}");
                return failure;
            }
            Thread.Sleep(HealthPoll);
        }
    }

    // The finisher runs as SYSTEM in session 0: a tray started there would be seen by nobody.
    public bool CanStartTray
    {
        get
        {
            using var self = Process.GetCurrentProcess();
            return self.SessionId != 0;
        }
    }

    public void CloseTrays() => Step("close the trays", () =>
    {
        _service.CloseTrays();
        Installer.EndTrays(log, TrayExitWait);
    });

    public void RestorePreviousExe() => Step("put the previous version back", _files.RestorePreviousExe);

    public bool StopService(TimeSpan wait) => _service.StopAndWait(wait);

    public void KillService() => Step("end the service", () =>
    {
        if (ServicePid() is not { } id) return;
        using var process = Process.GetProcessById(id);
        log.Error($"The service did not stop; ending its process {id}");
        process.Kill();
        process.WaitForExit(KillWait);
    });

    public void RestoreSettings(UpdateMarker m) => Step("put the settings back", () => _files.RestoreSettings(m));

    public bool StartService() => _service.StartAgain(LateStopWait);

    public void StartTray()
    {
        if (marker.WantTray && CanStartTray) Step("start the tray", () => Installer.StartTray(log));
    }

    public AppVersion? InstalledVersion() => AppVersion.Parse(FileVersionInfo.GetVersionInfo(Paths.InstalledExe).ProductVersion);

    public void Report(UpdateResult result) => Step("record the result", () =>
    {
        result.Save(Paths.Result);
        log.Info($"Update {result.From} to {result.To}: {result.State}" + (result.Reason is null ? "" : $" ({result.Reason})"));
    });

    public void Cleanup() => Step("clear the unfinished update", () =>
    {
        File.Delete(Paths.Marker); // before the task: a task with no marker removes itself
        UpdateTask.Delete(log);
    });

    /// <summary>The service's process id from Windows; null when it has none.</summary>
    private static int? ServicePid()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher($"SELECT ProcessId FROM Win32_Service WHERE Name = '{ServiceRegistration.Name}'");
            using var results = searcher.Get();
            foreach (var o in results)
            {
                using (o)
                {
                    var id = Convert.ToInt32(o["ProcessId"], CultureInfo.InvariantCulture);
                    return id == 0 ? null : id;
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or InvalidCastException or OverflowException)
        {
            // unknown is treated as none: the health check then fails rather than guesses
        }
        return null;
    }

    private void Step(string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            log.Error($"Could not {what}: {ex.Message}");
            throw;
        }
    }

    /// <summary>The tray in this session, followed by handle so its exit code can still be read after it ends.</summary>
    private sealed class TrayWatch : IDisposable
    {
        private Process? _tray;

        public bool Seen { get; private set; }

        /// <summary>Null while a tray runs; otherwise the last one's exit code.</summary>
        public int? ExitCode { get; private set; }

        public void Look()
        {
            try
            {
                if (_tray is { HasExited: false }) return;
                if (_tray is { } ended)
                {
                    ExitCode = ended.ExitCode;
                    ended.Dispose();
                    _tray = null;
                }
                using var self = Process.GetCurrentProcess();
                foreach (var p in Process.GetProcessesByName("Gust"))
                {
                    if (_tray is null && p.SessionId == self.SessionId && p.Id != self.Id)
                    {
                        _ = p.Handle; // keep it, for the exit code
                        _tray = p;
                        Seen = true;
                        ExitCode = null;
                    }
                    else p.Dispose();
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                // it went away while being looked at; the next look settles it
            }
        }

        public void Dispose() => _tray?.Dispose();
    }
}
