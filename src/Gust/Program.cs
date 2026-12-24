using System.ServiceProcess;
using Gust.Core.Devices;
using Gust.Hid;
using Gust.Install;
using Gust.Service;
using Gust.Tray;

namespace Gust;

internal static class Program
{
    /// <summary>Set by <c>--console-stop</c>; a <c>--console</c> run waits on it (the installer refuses while it exists).</summary>
    internal const string ConsoleStopEvent = @"Global\GustConsoleStop";

    [STAThread]
    static int Main(string[] args)
    {
#if GUST_AI
        Gust.Ai.PackedFiles.RegisterLibraries();
#endif
        if (args.Length == 0) return RunTray(new HidDiscovery(), TrayApp.DefaultLogDirectory);
#if DEBUG
        // Debug builds only, never shipped: the tray with no controllers (its watchdog can write to nothing) and its
        // log in the given folder, for a smoke run on a PC where the service is not installed.
        if (args is ["--tray-smoke", var smokeLogs]) return RunTray(new NoControllersDiscovery(), smokeLogs);
        if (args is ["--tray-snapshot", var snapshotDir]) return Gust.Tray.Ui.DashboardWindow.SaveSnapshots(snapshotDir);
#endif
        // The one argument that takes a value; the tray starts the installed exe with it (update design).
        if (args is ["--apply-update", var folder]) return UpdateApply.Run(folder);
        if (args.Length > 1) return Usage();
        switch (args[0])
        {
            case "--service":
                ServiceBase.Run(new GustService());
                return 0;
            case "--console":
                return RunConsole();
            case "--console-stop":
                return StopConsole();
            case "--install":
                return Installer.Install();
            case "--uninstall":
                return Installer.Uninstall();
            case "--supervise-update":
                return UpdateSupervisor.Supervise();
            case "--finish-update":
                return UpdateSupervisor.Finish();
            default:
                return Usage();
        }
    }

    /// <summary>
    /// The tray (spec §7 Errors): an unhandled error on any thread is logged to the tray log, goodbye is sent if
    /// connected, and the tray exits with code 1; the service is unaffected. Then the single-instance tray runs.
    /// </summary>
    private static int RunTray(IControllerDiscovery discovery, string logDirectory)
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.ThreadException += (_, e) => TrayApp.Fatal("UI thread", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            TrayApp.Fatal("unhandled", e.ExceptionObject as Exception ?? new InvalidOperationException(e.ExceptionObject?.ToString()));
        TaskScheduler.UnobservedTaskException += (_, e) => TrayApp.Fatal("unobserved task", e.Exception);
        return TrayApp.RunSingleInstance(discovery, logDirectory);
    }

    /// <summary>
    /// Live testing (elevated): the service body in the foreground. There is no console window (Gust is a
    /// WinExe), so it runs until <c>--console-stop</c> sets the named event, then takes the service's stop
    /// path (final fail-safe, log) and exits 0. Refused while the Gust service is running: two owners of the
    /// controllers would fight.
    /// </summary>
    private static int RunConsole()
    {
        if (ServiceRunning())
        {
            Console.WriteLine("the Gust service is running; stop it first");
            return 1;
        }
        EventWaitHandle stop;
        try
        {
            stop = new EventWaitHandle(false, EventResetMode.ManualReset, ConsoleStopEvent, out var createdNew);
            if (!createdNew)
            {
                stop.Dispose();
                Console.WriteLine("a console run is already waiting");
                return 1;
            }
        }
        catch (UnauthorizedAccessException)
        {
            Console.WriteLine("run elevated");
            return 3;
        }
        using (stop)
        {
            var service = new GustService();
            service.Start();
            stop.WaitOne();
            service.Stop("console stop");
        }
        return 0;
    }

    private static int StopConsole()
    {
        try
        {
            using var stop = EventWaitHandle.OpenExisting(ConsoleStopEvent);
            stop.Set();
            return 0;
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            Console.WriteLine("no console run waiting");
            return 1;
        }
        catch (UnauthorizedAccessException)
        {
            Console.WriteLine("run elevated");
            return 3;
        }
    }

    private static bool ServiceRunning()
    {
        try
        {
            using var sc = new ServiceController("Gust");
            return sc.Status != ServiceControllerStatus.Stopped;
        }
        catch (InvalidOperationException) { return false; } // not installed
    }

    private static int Usage()
    {
        Console.WriteLine("usage: Gust.exe (no argument: the tray) | --service | --console | --console-stop | --install | --uninstall");
        return 2;
    }
}
