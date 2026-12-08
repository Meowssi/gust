using System.ServiceProcess;

namespace Gust.Install;

/// <summary>
/// The Gust Windows service's registration, through <c>sc.exe</c> from System32 (every run logged with its
/// exit code and output; sc's exit code is the Windows error code). Stopping uses the service controller so
/// it can wait for the stop. Needs an elevated administrator.
/// </summary>
internal sealed class ServiceRegistration
{
    public const string Name = "Gust";

    /// <summary>The service's custom command for the update path: tell every tray to exit (<see cref="Service.GustService"/>).</summary>
    public const int CloseTraysCommand = 128;

    private const int ErrorServiceNotActive = 1062;
    private static readonly TimeSpan ScTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StartWait = TimeSpan.FromSeconds(15);

    private readonly InstallLog _log;

    public ServiceRegistration(InstallLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        _log = log;
    }

    /// <summary>True when a service named Gust is registered (in any state).</summary>
    public static bool Exists()
    {
        try
        {
            using var sc = new ServiceController(Name);
            _ = sc.Status; // throws when there is no such service
            return true;
        }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>Registers the service (auto start, LocalSystem). False when sc fails. Recovery is <see cref="ConfigureRecovery"/>.</summary>
    public bool Create(string exePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(exePath);
        return Sc("create", Name, "binPath=", $"\"{exePath}\" --service", "start=", "auto", "obj=", "LocalSystem", "DisplayName=", "Gust fan control");
    }

    /// <summary>
    /// The service's recovery: restart after 2 s on each of the first three failures (the count resets after a
    /// day), also when it exits with an error code. Applied at first install and again at every update (which
    /// repairs a first install that stopped before this). False as soon as one sc command fails.
    /// </summary>
    public bool ConfigureRecovery() =>
        Sc("failure", Name, "reset=", "86400", "actions=", "restart/2000/restart/2000/restart/2000")
        && Sc("failureflag", Name, "1");

    public bool Delete() => Sc("delete", Name);

    /// <summary><c>sc start Gust</c>, then waits up to 15 s for it to run (a slow start is logged, not a failure). False when sc fails.</summary>
    public bool Start()
    {
        if (!Sc("start", Name)) return false;
        try
        {
            using var sc = new ServiceController(Name);
            sc.WaitForStatus(ServiceControllerStatus.Running, StartWait);
            _log.Info("The Gust service is running");
        }
        catch (System.ServiceProcess.TimeoutException)
        {
            _log.Error($"The Gust service was started but is not running after {StartWait.TotalSeconds:0} s; see its log in {DataFolder.LogsPath}");
        }
        catch (InvalidOperationException ex)
        {
            _log.Error($"Could not read the Gust service's state after starting it: {ex.Message}");
        }
        return true;
    }

    /// <summary>
    /// After a failed update: makes the service run, whatever state it was left in. A stop still pending (it timed out
    /// earlier) is waited for first, so the service does not finish stopping after we looked. True when it is running.
    /// </summary>
    public bool StartAgain(TimeSpan stopWait)
    {
        try
        {
            using var sc = new ServiceController(Name);
            if (sc.Status == ServiceControllerStatus.StopPending) sc.WaitForStatus(ServiceControllerStatus.Stopped, stopWait);
        }
        catch (System.ServiceProcess.TimeoutException)
        {
            _log.Error($"The Gust service has still not stopped after {stopWait.TotalSeconds:0} s more");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _log.Error($"Could not read the Gust service's state: {ex.Message}");
        }
        if (CurrentStatus() is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending) return true;
        return Start() && CurrentStatus() is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending;
    }

    /// <summary>
    /// <c>sc control Gust 128</c>: the service tells every tray to exit. A service that is not running has no
    /// trays connected, so "not active" (1062) counts as done. False on any other failure.
    /// </summary>
    public bool CloseTrays()
    {
        var code = Run("control", Name, CloseTraysCommand.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (code == ErrorServiceNotActive)
        {
            _log.Info("The Gust service is not running, so no tray needs telling");
            return true;
        }
        return Check(code, "control");
    }

    /// <summary>
    /// Stops the service and waits for it (its stop path sets every fan to 100% first). True when it is
    /// stopped; false when it did not stop in time or could not be told to.
    /// </summary>
    public bool StopAndWait(TimeSpan timeout)
    {
        try
        {
            using var sc = new ServiceController(Name);
            if (sc.Status == ServiceControllerStatus.Stopped)
            {
                _log.Info("The Gust service is already stopped");
                return true;
            }
            if (sc.Status != ServiceControllerStatus.StopPending) sc.Stop();
            sc.WaitForStatus(ServiceControllerStatus.Stopped, timeout);
            _log.Info("Stopped the Gust service (its stop path set every fan to 100%)");
            return true;
        }
        catch (System.ServiceProcess.TimeoutException)
        {
            _log.Error($"The Gust service did not stop within {timeout.TotalSeconds:0} s");
            return false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _log.Error($"Could not stop the Gust service: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// True when no Gust service is registered or it is stopped. A service found running (or starting) is stopped
    /// again with <see cref="StopAndWait"/>; false when it still is not stopped afterwards.
    /// </summary>
    public bool EnsureStopped(TimeSpan timeout)
    {
        if (!Exists()) return true;
        var status = CurrentStatus();
        if (status == ServiceControllerStatus.Stopped) return true;
        _log.Error($"The Gust service is {status?.ToString() ?? "in an unknown state"} again; stopping it before any controller is opened");
        return StopAndWait(timeout) && CurrentStatus() == ServiceControllerStatus.Stopped;
    }

    private static ServiceControllerStatus? CurrentStatus()
    {
        try
        {
            using var sc = new ServiceController(Name);
            return sc.Status;
        }
        catch (InvalidOperationException) { return null; } // gone, or cannot be read
    }

    private bool Sc(params string[] args) => Check(Run(args), args[0]);

    private int Run(params string[] args) =>
        Installer.RunCommand(_log, Path.Combine(Environment.SystemDirectory, "sc.exe"), args, ScTimeout).ExitCode;

    private bool Check(int code, string verb)
    {
        if (code == 0) return true;
        _log.Error($"sc {verb} failed (exit code {code}); see the lines above");
        return false;
    }
}
