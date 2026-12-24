using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Security;
using System.Security.Principal;
using Gust.Core.Devices;
using Gust.Core.Devices.Thermaltake;
using Gust.Core.Install;
using Gust.Core.Logging;
using Gust.Core.Time;
using Gust.Hid;
using Gust.Sensors;
using Gust.Service;
using Gust.Update;
using Microsoft.Win32;

namespace Gust.Install;

/// <summary>
/// <c>Gust.exe --install</c> and <c>--uninstall</c> (spec §7 Setup). Not elevated, each relaunches itself
/// with the administrator prompt and returns the elevated copy's exit code. Elevated, it logs to
/// <c>C:\ProgramData\Gust\logs\install-YYYY-MM-DD.log</c> and writes short progress lines to the console.
/// <para>
/// First install: secure the data folder, register the event-log source, copy the exe to Program Files,
/// PawnIO via winget if missing, save 100% once per controller, disable Thermaltake's startup task, register
/// and start the service, add the logon entry and the Start menu entry, start the tray. Update (the service exists): trays told to
/// exit, then ended; service stopped (fans 100%); exe replaced; controllers not yet saved are saved; service
/// recovery re-applied (every time); service started; logon entry added only when the first install never
/// finished (<c>firstInstallComplete</c> missing; then recorded), so "Start with Windows" turned off stays off; Start menu entry
/// written (every time); tray started. A failed <c>sc</c> command stops the install with exit code 1.
/// </para>
/// <para>
/// The controller save (<c>32 53</c>) happens only through <see cref="TtController.SaveAllAt100Async"/>, and
/// once per controller ever: <c>install-state.json</c> records each saved key and survives uninstall, and a
/// file that cannot be read saves nothing.
/// </para>
/// </summary>
internal static class Installer
{
    /// <summary>Windows' own Program Files, wherever Windows is: only there does Windows keep ordinary users from changing the exe the service runs.</summary>
    public static readonly string InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Gust");
    public static readonly string InstalledExe = Path.Combine(InstallDir, "Gust.exe");

    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "Gust";
    private const string EventSource = "Gust";
    private const int ErrorCancelled = 1223; // the administrator prompt was cancelled

    private static readonly TimeSpan TrayExitWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ServiceStopWait = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LateStopWait = TimeSpan.FromSeconds(45); // past the service's own 30 s exit when it hangs
    private static readonly TimeSpan ThermaltakeExitWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan KillWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SaveTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WingetTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ShortCommandTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PollEvery = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan LogKeep = TimeSpan.FromDays(7);

    private static readonly IClock Clock = new SystemClock();

    public static int Install() => IsElevated() ? RunElevated("--install", folderRequired: true, InstallElevated) : RelaunchElevated("--install");

    public static int Uninstall() => IsElevated() ? RunElevated("--uninstall", folderRequired: false, UninstallElevated) : RelaunchElevated("--uninstall");

    // ---- Install ----

    private static int InstallElevated(InstallLog log)
    {
        if (ConsoleRunActive())
        {
            log.Error("A Gust --console run is active and owns the controllers; end it with --console-stop, then install again. Nothing was changed.");
            return 1;
        }
        using var updating = UpdateLock.TryTake();
        var unfinished = UpdateMarker.Load(UpdateTrust.Paths.Marker);
        if (!InstallGate.MayProceed(updating is not null, unfinished?.SupervisorPid, ParentProcessId(log)))
        {
            log.Error("An update of Gust is running; wait for it to finish, then install again. Nothing was changed.");
            return 1;
        }
        if (updating is not null && File.Exists(UpdateTrust.Paths.Marker))
        {
            log.Info("An earlier update never finished; this install replaces it");
            UpdateTask.Delete(log);
            File.Delete(UpdateTrust.Paths.Marker);
        }
        var service = new ServiceRegistration(log);
        if (ServiceRegistration.Exists())
        {
            log.Info("The Gust service exists: updating");
            return Update(log, service);
        }
        log.Info("Installing Gust");
        return FirstInstall(log, service);
    }

    private static int FirstInstall(InstallLog log, ServiceRegistration service)
    {
        EnsureEventSource(log);
        if (!CopyExe(log)) return 1;
        EnsurePawnIo(log);
        var notSaved = SaveControllersOnce(log, service);
        DisableThermaltakeTask(log);
        ClearFirstInstallComplete(log);
        if (!service.Create(InstalledExe)) return Stop(log, "registering the service failed");
        if (!service.ConfigureRecovery()) return Stop(log, "setting the service's restart-on-failure failed");
        log.Info("Registered the Gust service (starts at boot, restarts after a failure)");
        if (!service.Start()) return Stop(log, "starting the service failed");
        SetRunValue(log);
        AddStartMenuShortcut(log);
        StartTray(log);
        RecordFirstInstallComplete(log);
        return Done(log, "Gust is installed", notSaved);
    }

    /// <summary>
    /// The update path. It also repairs what a first install that stopped part-way may have left out: the
    /// service's restart-on-failure settings and the logon entry are applied on every update.
    /// </summary>
    private static int Update(InstallLog log, ServiceRegistration service)
    {
        if (!service.CloseTrays()) return Stop(log, "telling the trays to exit failed; nothing was changed");
        // From here on nothing may leave the PC without a running service: every way out, an unexpected error included,
        // starts it again.
        try
        {
            return StopAndReplace(log, service);
        }
        catch (Exception ex)
        {
            log.Error($"Unexpected error: {ex}");
            return RestartAfterFailure(log, service, "the update failed part-way");
        }
    }

    private static int StopAndReplace(InstallLog log, ServiceRegistration service)
    {
        EndTrays(log, TrayExitWait);
        if (!service.StopAndWait(ServiceStopWait)) return RestartAfterFailure(log, service, "the service did not stop; nothing was replaced");
#if GUST_FAULT_INSTALL
        TestFault.Throw("the install fails after the service is stopped");
#endif
        if (!CopyExe(log)) return RestartAfterFailure(log, service, "copying the new exe failed; the old one is kept");
        var notSaved = SaveControllersOnce(log, service);
        if (!service.ConfigureRecovery()) return RestartAfterFailure(log, service, "setting the service's restart-on-failure failed");
        if (!service.Start()) return RestartAfterFailure(log, service, "starting the service failed");
        var repaired = RepairRunValue(log);
        AddStartMenuShortcut(log);
        StartTray(log);
        if (repaired) RecordFirstInstallComplete(log); // this update finished the first install
        return Done(log, "Gust is updated", notSaved);
    }

    /// <summary>
    /// An update that failed after the service was stopped: start the service and the tray again (so the fans are
    /// not left without Gust's watchdog), log how that went, and return 1.
    /// </summary>
    private static int RestartAfterFailure(InstallLog log, ServiceRegistration service, string why)
    {
        log.Error($"Stopped: {why}. Starting the service and the tray again.");
        log.Info(service.StartAgain(LateStopWait) ? "The Gust service is running again" : "ERROR: the Gust service could not be started again; start it with: sc start Gust");
        StartTray(log);
        return 1;
    }

    private static int Stop(InstallLog log, string why)
    {
        log.Error($"Stopped: {why}.");
        return 1;
    }

    private static int Done(InstallLog log, string what, int notSaved)
    {
        if (notSaved > 0)
            log.Error($"{what}, but {notSaved} controller(s) were NOT saved at 100% (see above); their power-on default was left as it was.");
        else
            log.Info(what);
        return 0;
    }

    /// <summary>Registers the Application event-log source the service falls back to. A failure is logged; the install carries on.</summary>
    private static void EnsureEventSource(InstallLog log)
    {
        try
        {
            if (EventLog.SourceExists(EventSource))
            {
                log.Detail($"Event-log source {EventSource} already registered");
                return;
            }
            EventLog.CreateEventSource(EventSource, "Application");
            log.Info($"Registered the event-log source {EventSource}");
        }
        catch (Exception ex) when (ex is SecurityException or InvalidOperationException or ArgumentException or Win32Exception)
        {
            log.Error($"Could not register the event-log source {EventSource}: {ex.Message}; carrying on");
        }
    }

    /// <summary>
    /// Copies this exe to Program Files, whole or not at all (retried for a few seconds while a just-stopped process lets go
    /// of the file).
    /// </summary>
    private static bool CopyExe(InstallLog log)
    {
        var source = Environment.ProcessPath;
        if (string.IsNullOrEmpty(source))
        {
            log.Error("Could not find this program's own path; nothing was copied");
            return false;
        }
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase))
        {
            log.Info($"Running from {InstalledExe}; nothing to copy");
            return true;
        }
        try
        {
            SafeCopy.Replace(source, InstalledExe);
            log.Info($"Copied {source} to {InstalledExe}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Error($"Could not copy {source} to {InstalledExe}: {ex.Message}");
            return false;
        }
    }

    /// <summary>PawnIO through winget when it is missing. A failure is logged and the install carries on (fans stay at 100% without CPU temperature).</summary>
    private static void EnsurePawnIo(InstallLog log)
    {
        if (PawnIoCheck.IsInstalled())
        {
            log.Info("PawnIO driver: already installed");
            return;
        }
        // The installing user's own winget (an app execution alias), never one found on PATH while elevated. Under
        // UAC with the same account, the elevated copy's LOCALAPPDATA is still that user's.
        var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        if (!File.Exists(winget))
        {
            log.Error($"PawnIO is missing and winget was not found at {winget}, so PawnIO was not installed. CPU temperature cannot be read "
                + "and the fail-safe will hold fans at 100% until PawnIO is installed. Carrying on.");
            return;
        }
        log.Info($"Installing the PawnIO driver with {winget} (needed for CPU temperature); this can take a minute");
        var (code, _) = RunCommand(log, winget,
            ["install", "--id", "namazso.PawnIO", "--exact", "--accept-package-agreements", "--accept-source-agreements"], WingetTimeout);
        if (PawnIoCheck.IsInstalled())
        {
            log.Info("PawnIO driver: installed");
            return;
        }
        log.Error($"PawnIO is still missing (winget exit code {code}). CPU temperature cannot be read and the fail-safe will hold fans at 100% until PawnIO is installed. Carrying on.");
    }

    /// <summary>
    /// Saves 100% as the power-on default of every controller not yet marked <c>saved100</c>, and marks it.
    /// Never when install-state.json cannot be read or written, Thermaltake's app will not close, or the Gust
    /// service is running. Each controller is opened with Init (sent before the save) and closed after.
    /// Returns how many controllers needed a save and did not get a recorded one (0 when all are saved), so
    /// a skipped save is reported as NOT saved, never as a plain success.
    /// </summary>
    private static int SaveControllersOnce(InstallLog log, ServiceRegistration service)
    {
        var discovery = new HidDiscovery();
        var found = discovery.Enumerate();
        if (found.Count == 0)
        {
            log.Info("No Thermaltake controller found; nothing to save");
            return 0;
        }

        var state = InstallState.Load(DataFolder.InstallStatePath);
        if (!state.IsReadable)
        {
            log.Error($"{DataFolder.InstallStatePath} cannot be read ({state.Error}). Saving no controller, so none can be saved twice; "
                + "fix or remove the file by hand to save later. Carrying on.");
            return found.Select(c => c.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count(); // which are saved is unknown
        }
        foreach (var info in found.Where(c => state.IsSaved(c.Key)))
            log.Info($"Controller 0x{info.ProductId:X4} ({info.Key}) already saved 100% at an earlier install; not saving again");

        var toSave = state.KeysToSave(found.Select(c => c.Key)).ToList();
        foreach (var key in toSave.ToList())
        {
            var info = found.First(c => c.Key == key);
            if (TtFamilies.SupportsSave(info.Family)) continue;
            toSave.Remove(key);
            log.Info($"Controller 0x{info.ProductId:X4} ({info.Key}): no save sent ({info.Family} controllers freeze on it); "
                + "it starts at its own default speed until the Gust service sets 100% at boot");
        }
        if (toSave.Count == 0) return 0;

        // Prove the file can be written before any save, so a save is never left unrecorded.
        if (!WriteInstallState(log, state))
        {
            log.Error("Saving no controller, because the save could not be recorded. Carrying on.");
            return toSave.Count;
        }
        if (!CloseThermaltake(log))
        {
            log.Error("Thermaltake's app is still running; saving no controller. Carrying on.");
            return toSave.Count;
        }
        // Right before the first controller is opened: the service must not own the controllers (Windows may
        // have restarted it, for example a restart pending from an earlier failure).
        if (!service.EnsureStopped(ServiceStopWait))
        {
            log.Error("The Gust service is running and owns the controllers; saving no controller. Carrying on.");
            return toSave.Count;
        }

        var notSaved = 0;
        for (var i = 0; i < toSave.Count; i++)
        {
            var key = toSave[i];
            var info = found.First(c => c.Key == key);
            var name = $"0x{info.ProductId:X4} ({info.Key})";
            if (!SaveOne(log, discovery, info, name))
            {
                notSaved++;
                continue;
            }
            state.MarkSaved(key);
            if (!WriteInstallState(log, state))
            {
                var left = toSave.Count - i - 1;
                log.Error($"Controller {name}: saved 100% as its power-on default, but this could NOT be recorded; a later install "
                    + $"would save it again unless {DataFolder.InstallStatePath} is fixed. Saving no more controllers ({left} left unsaved).");
                notSaved += left;
                break;
            }
            log.Info($"Controller {name}: saved 100% as its power-on default");
        }
        return notSaved;
    }

    private static bool SaveOne(InstallLog log, HidDiscovery discovery, ControllerInfo info, string name)
    {
        try
        {
            using var controller = (TtController)discovery.Open(info, sendInit: true);
            using var cts = new CancellationTokenSource(SaveTimeout);
            // The constructor queued Init at Fan priority, and Fan requests run in order: this read is sent after
            // Init, so Init reaches the controller before SaveAllAt100Async seals the queue (sealing drops a
            // waiting Fan request).
            var first = controller.ReadFanAsync(1, RequestPriority.Fan, cts.Token).GetAwaiter().GetResult();
            log.Detail($"Controller {name}: Init sent; port 1 read before the save: {(first is { } r ? $"{r.SpeedPercent}% {r.Rpm} rpm" : "no reading")}");
            var saved = controller.SaveAllAt100Async(cts.Token).GetAwaiter().GetResult();
            // TtController exposes only this result, not the Save reply's bytes, so the result is what is logged.
            log.Detail($"Controller {name}: SaveAllAt100Async returned {saved} (the Save reply bytes are not exposed by TtController)");
            if (!saved)
                log.Error($"Controller {name}: NOT saved. A port did not read back 100%, a request failed, or the save was not acknowledged; nothing was saved on it.");
            return saved;
        }
        catch (IOException ex)
        {
            log.Error($"Controller {name}: could not be opened ({ex.Message}); NOT saved");
            return false;
        }
        catch (OperationCanceledException)
        {
            log.Error($"Controller {name}: the save did not finish in {SaveTimeout.TotalSeconds:0} s; NOT recorded as saved");
            return false;
        }
    }

    /// <summary>Ends Thermaltake's processes (the guard's kill) and waits until none is left. False when one is still running after 10 s.</summary>
    private static bool CloseThermaltake(InstallLog log)
    {
        var guard = new ThermaltakeGuard(log.File!);
        var deadline = Clock.Now + ThermaltakeExitWait;
        while (true)
        {
            var running = ThermaltakeApp.ProcessNames.Where(IsRunning).ToList();
            if (running.Count == 0) return true;
            if (Clock.Now >= deadline)
            {
                log.Error($"Thermaltake's {string.Join(", ", running)} did not close within {ThermaltakeExitWait.TotalSeconds:0} s");
                return false;
            }
            log.Info($"Closing Thermaltake's {string.Join(", ", running)}");
            guard.KillRunning();
            Thread.Sleep(PollEvery);
        }
    }

    private static bool IsRunning(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        foreach (var p in processes) p.Dispose();
        return processes.Length > 0;
    }

    /// <summary>The guard's own check: disables the task if it is enabled and records it in install-state.json.</summary>
    private static void DisableThermaltakeTask(InstallLog log)
    {
        new ThermaltakeGuard(log.File!).DisableStartupTask();
        log.Info($"Checked Thermaltake's \"{ThermaltakeGuard.TaskName}\" startup task (disabled if it was enabled; details in the log)");
    }

    /// <summary>
    /// The last step of a successful first install: <c>firstInstallComplete: true</c>. From then on an update leaves
    /// the logon entry alone, so turning "Start with Windows" off in the tray sticks.
    /// </summary>
    private static void RecordFirstInstallComplete(InstallLog log)
    {
        var state = InstallState.Load(DataFolder.InstallStatePath);
        if (!state.IsReadable)
        {
            log.Error($"{DataFolder.InstallStatePath} cannot be read ({state.Error}); the finished install is not recorded (updates will leave the logon entry alone)");
            return;
        }
        state.MarkFirstInstallComplete();
        if (WriteInstallState(log, state)) log.Detail("Recorded firstInstallComplete in install-state.json");
    }

    /// <summary>
    /// A new first install starts over: a <c>firstInstallComplete</c> left from before an uninstall is removed, so an
    /// install that stops part-way gets its logon entry from the next update. An unreadable file is left alone.
    /// </summary>
    private static void ClearFirstInstallComplete(InstallLog log)
    {
        var state = InstallState.Load(DataFolder.InstallStatePath);
        if (!state.IsReadable || !state.FirstInstallComplete) return;
        state.ClearFirstInstallComplete();
        if (WriteInstallState(log, state)) log.Detail("Cleared firstInstallComplete left from an earlier install");
    }

    /// <summary>
    /// The update path: writes the logon entry only when the first install never finished (see
    /// <see cref="InstallState.RunValueNeedsRepair"/>). True when it did (the update then records the install as finished).
    /// </summary>
    private static bool RepairRunValue(InstallLog log)
    {
        var state = InstallState.Load(DataFolder.InstallStatePath);
        if (!state.IsReadable)
        {
            log.Error($"{DataFolder.InstallStatePath} cannot be read ({state.Error}); the logon entry is left as it is");
            return false;
        }
        if (!state.RunValueNeedsRepair)
        {
            log.Info("The logon entry is left as it is (the first install finished; the tray's \"Start with Windows\" setting decides it)");
            return false;
        }
        log.Info("The first install never finished: adding the logon entry");
        SetRunValue(log);
        return true;
    }

    private static void SetRunValue(InstallLog log)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            key.SetValue(RunValueName, $"\"{InstalledExe}\"", RegistryValueKind.String);
            log.Info(@"Added the tray to start at logon (HKCU\...\Run, value Gust)");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
        {
            log.Error($"Could not add the logon entry: {ex.Message}; carrying on");
        }
    }

    private static string StartMenuShortcutPath =>
        ShellShortcut.StartMenuPath(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms));

    /// <summary>
    /// The all-users Start menu entry "Gust", pointing at the installed exe, so a closed tray can be opened again by
    /// searching for Gust. Written on every install and update (it has no setting of its own). A failure is logged; the
    /// install carries on.
    /// </summary>
    private static void AddStartMenuShortcut(InstallLog log)
    {
        var path = StartMenuShortcutPath;
        try
        {
            ShellShortcut.Write(path, InstalledExe, InstallDir, "Open the Gust fan and lighting window");
            log.Info($"Added Gust to the Start menu ({path})");
        }
        catch (Exception ex)
        {
            // Every error: the shortcut is a convenience, and an update must never be undone over it.
            log.Error($"Could not add Gust to the Start menu ({path}): {ex.Message}; carrying on");
        }
    }

    private static void RemoveStartMenuShortcut(InstallLog log)
    {
        var path = StartMenuShortcutPath;
        try
        {
            if (!File.Exists(path))
            {
                log.Info("No Start menu entry to remove");
                return;
            }
            File.Delete(path);
            log.Info("Removed Gust from the Start menu");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Error($"Could not remove the Start menu entry ({path}): {ex.Message}; carrying on");
        }
    }

    /// <summary>Starts the tray without admin rights: explorer.exe hands the program to the user's own desktop session.</summary>
    internal static void StartTray(InstallLog log)
    {
        var (code, _) = RunCommand(log, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
            [InstalledExe], ShortCommandTimeout);
        // explorer.exe returns 1 even when it started the program, so its code is logged, never treated as a failure.
        log.Info($"Asked Windows to start the tray (explorer.exe exit code {code})");
    }

    // ---- Uninstall ----

    private static int UninstallElevated(InstallLog log)
    {
        using var updating = UpdateLock.TryTake();
        if (updating is null) return Stop(log, "an update of Gust is running; wait for it to finish. Nothing was removed");
        if (ServiceRegistration.Exists())
        {
            var service = new ServiceRegistration(log);
            if (!service.StopAndWait(ServiceStopWait)) return Stop(log, "the service did not stop; nothing was removed");
            if (!service.Delete()) return Stop(log, "removing the service failed");
            log.Info("Removed the Gust service");
        }
        else
        {
            log.Info("The Gust service is not installed");
        }

        UpdateTask.Delete(log);
        RemoveRunValue(log);
        RemoveStartMenuShortcut(log);
        ReenableThermaltakeTask(log);
        EndTrays(log, TimeSpan.Zero);
        DeleteInstallDirDetached(log);
        log.Info("Restart the PC to give motherboard and graphics card fans back to their own control.");
        log.Info($"Gust is uninstalled ({DataFolder.Root} is kept)");
        return 0;
    }

    private static void RemoveRunValue(InstallLog log)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key?.GetValue(RunValueName) is null)
            {
                log.Info("No logon entry to remove");
                return;
            }
            key.DeleteValue(RunValueName, throwOnMissingValue: false);
            log.Info("Removed the logon entry");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
        {
            log.Error($"Could not remove the logon entry: {ex.Message}; carrying on");
        }
    }

    /// <summary>Turns Thermaltake's task back on only when install-state.json says Gust turned it off; then clears that mark.</summary>
    private static void ReenableThermaltakeTask(InstallLog log)
    {
        if (log.File is null) // the data folder could not be secured: its contents are not trusted either
        {
            log.Error($"The data folder is not usable, so it is unknown whether Gust disabled Thermaltake's \"{ThermaltakeGuard.TaskName}\" task; it is left as it is");
            return;
        }
        var state = InstallState.Load(DataFolder.InstallStatePath);
        if (!state.IsReadable)
        {
            log.Error($"{DataFolder.InstallStatePath} cannot be read ({state.Error}), so it is unknown whether Gust disabled Thermaltake's task; it is left as it is");
            return;
        }
        if (!state.TtTaskDisabledByGust)
        {
            log.Info($"Gust did not disable Thermaltake's \"{ThermaltakeGuard.TaskName}\" task; leaving it as it is");
            return;
        }
        var (code, _) = RunCommand(log, Path.Combine(Environment.SystemDirectory, "schtasks.exe"),
            ["/Change", "/TN", ThermaltakeGuard.TaskName, "/ENABLE"], ShortCommandTimeout);
        if (code != 0)
        {
            log.Error($"Could not turn Thermaltake's \"{ThermaltakeGuard.TaskName}\" task back on (schtasks exit code {code}); carrying on");
            return;
        }
        log.Info($"Turned Thermaltake's \"{ThermaltakeGuard.TaskName}\" startup task back on");
        state.ClearTtTaskDisabled();
        WriteInstallState(log, state);
    }

    /// <summary>
    /// Removes Program Files\Gust after this process has exited: cmd waits about 2 s (three pings) and then
    /// deletes the folder. Started detached, so its result cannot be checked here.
    /// </summary>
    private static void DeleteInstallDirDetached(InstallLog log)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            $"/c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"{InstallDir}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.SystemDirectory, // never inside the folder it deletes
        };
        try
        {
            using var p = Process.Start(psi);
            log.Info(p is null
                ? $"Could not start the removal of {InstallDir}; delete it by hand"
                : $"{InstallDir} will be removed in about 2 s (process {p.Id}; its result is not checked)");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            log.Error($"Could not start the removal of {InstallDir}: {ex.Message}; delete it by hand");
        }
    }

    // ---- Trays ----

    /// <summary>Waits up to <paramref name="wait"/> for every tray process to exit, then ends the rest.</summary>
    internal static void EndTrays(InstallLog log, TimeSpan wait)
    {
        var parent = ParentProcessId(log);
        var deadline = Clock.Now + wait;
        while (true)
        {
            var trays = FindTrays(parent);
            if (trays.Count == 0)
            {
                log.Info("No tray is running");
                return;
            }
            if (Clock.Now >= deadline)
            {
                foreach (var p in trays) EndTray(log, p);
                return;
            }
            foreach (var p in trays) p.Dispose();
            Thread.Sleep(PollEvery);
        }
    }

    private static void EndTray(InstallLog log, Process p)
    {
        using (p)
        {
            try
            {
                var id = p.Id;
                p.Kill();
                if (p.WaitForExit(KillWait)) log.Info($"Ended the tray (process {id})");
                else log.Error($"The tray (process {id}) did not end within {KillWait.TotalSeconds:0} s");
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                log.Detail($"Could not end a tray process: {ex.Message} (it may have just exited)");
            }
        }
    }

    private static List<Process> FindTrays(int? parent)
    {
        var self = Environment.ProcessId;
        var trays = new List<Process>();
        foreach (var p in TrayProcessRule.ProcessNames.SelectMany(Process.GetProcessesByName))
        {
            bool tray;
            try { tray = TrayProcessRule.IsTray(p.ProcessName, p.SessionId, p.Id, self, parent); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { tray = false; } // already gone
            if (tray) trays.Add(p);
            else p.Dispose();
        }
        return trays;
    }

    /// <summary>The process that launched this one (WMI). Null, logged, when it cannot be read.</summary>
    internal static int? ParentProcessId(InstallLog log)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                $"SELECT ParentProcessId FROM Win32_Process WHERE ProcessId = {Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}");
            using var results = searcher.Get();
            foreach (var o in results)
            {
                using (o) return Convert.ToInt32(o["ParentProcessId"], CultureInfo.InvariantCulture);
            }
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or InvalidCastException or OverflowException)
        {
            log.Error($"Could not read this process's parent ({ex.Message}); a Gust that launched this one may be ended as a tray");
        }
        return null;
    }

    // ---- install-state.json ----

    /// <summary>Through <see cref="InstallState.Save"/> (atomic; the format the Thermaltake guard reads and writes). False, logged, on an IO error.</summary>
    private static bool WriteInstallState(InstallLog log, InstallState state)
    {
        var path = DataFolder.InstallStatePath;
        try
        {
            state.Save(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Error($"Could not write {path}: {ex.Message}");
            return false;
        }
    }

    // ---- Elevation, logging, commands ----

    internal static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>Relaunches this exe with the administrator prompt and the same argument, waits, and returns its exit code.</summary>
    private static int RelaunchElevated(string arg)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            Console.WriteLine("Could not find this program's own path; run it as administrator instead.");
            return 1;
        }
        Console.WriteLine($"{arg} needs administrator rights; asking Windows.");
        try
        {
            using var child = Process.Start(new ProcessStartInfo(exe, arg) { Verb = "runas", UseShellExecute = true });
            if (child is null)
            {
                Console.WriteLine("The elevated copy did not start; nothing was changed.");
                return 1;
            }
            child.WaitForExit();
            var code = child.ExitCode;
            Console.WriteLine($"{arg} finished with exit code {code}. Details: {DataFolder.LogsPath}\\install-*.log");
            return code;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            Console.WriteLine("The administrator prompt was cancelled; nothing was changed.");
            return 3;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Console.WriteLine($"Could not start the elevated copy: {ex.Message}; nothing was changed.");
            return 1;
        }
    }

    /// <summary>
    /// Secures the data folder before anything is written into it (a link planted there is removed, never
    /// followed), then runs <paramref name="body"/> with the install log. When the folder cannot be secured, an
    /// install stops (nothing changed yet); an uninstall carries on with console output only and writes nothing there.
    /// </summary>
    internal static int RunElevated(string arg, bool folderRequired, Func<InstallLog, int> body)
    {
        var log = new InstallLog();
        try
        {
            DataFolder.EnsureSecured();
            var file = new FileLog(DataFolder.LogsPath, "install", "[Gust]", Clock);
            file.PruneOlderThan(LogKeep);
            log.File = file;
        }
        catch (Exception ex)
        {
            // log.File is still null here: nothing below writes into the data folder. The console and the event log only.
            var line = ex is DataFolderUntrustedException
                ? $"The folder {DataFolder.Root} is not trusted: {ex.Message}. Gust repaired nothing and wrote nothing there. "
                    + $"Delete {DataFolder.Root} (or make Administrators its owner and remove any link in it), then run {arg} again."
                : $"Could not secure the data folder {DataFolder.Root}: {ex.Message}";
            log.Error(line);
            if (folderRequired)
            {
                log.Error("Stopped: nothing was changed.");
                WriteEventLog($"Gust {arg} stopped, nothing was changed. {line}");
                return 1;
            }
            log.Error("Carrying on without a log file and without reading or writing anything in that folder.");
            WriteEventLog($"Gust {arg} is carrying on without its data folder. {line}");
        }

        log.Info($"Gust {arg} (process {Environment.ProcessId}, from {Environment.ProcessPath})");
        int code;
        try { code = body(log); }
        catch (Exception ex)
        {
            log.Error($"Unexpected error: {ex}");
            code = 1;
        }
        log.Info($"Gust {arg} finished with exit code {code}" + (log.File is { } f ? $"; log: {f.TodayPath}" : ""));
        return code;
    }

    /// <summary>The Application event log, source Gust (registered by a finished install; otherwise Windows registers it now). Never throws.</summary>
    private static void WriteEventLog(string line)
    {
        try { EventLog.WriteEntry(EventSource, line, EventLogEntryType.Error); }
        catch (Exception) { /* the console line is all there is */ }
    }

    private static bool ConsoleRunActive()
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(Program.ConsoleStopEvent, out var handle)) return false;
            handle.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException) { return true; } // it exists
    }

    /// <summary>
    /// Runs a program (no shell, arguments passed one by one), logs the command line, its exit code and its
    /// output, and returns them. A program that does not finish in time is ended and counts as exit code -1;
    /// one that cannot be started counts as -1 too.
    /// </summary>
    internal static (int ExitCode, string Output) RunCommand(InstallLog log, string file, IReadOnlyList<string> args, TimeSpan timeout)
    {
        var shown = file + " " + string.Join(" ", args.Select(a => a.Contains(' ', StringComparison.Ordinal) ? $"\"{a}\"" : a));
        log.Detail($"Running: {shown}");
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        int code;
        string output;
        try
        {
            using var p = Process.Start(psi);
            if (p is null)
            {
                code = -1;
                output = "it did not start";
            }
            else
            {
                var stdout = p.StandardOutput.ReadToEndAsync();
                var stderr = p.StandardError.ReadToEndAsync();
                if (p.WaitForExit(timeout))
                {
                    p.WaitForExit(); // the output readers finish too
                    code = p.ExitCode;
                    output = (stdout.Result + stderr.Result).Trim();
                }
                else
                {
                    try { p.Kill(entireProcessTree: true); } catch (Exception) { /* it may have just ended */ }
                    code = -1;
                    output = $"it did not finish within {timeout.TotalSeconds:0} s and was ended";
                }
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            code = -1;
            output = $"it could not be started: {ex.Message}";
        }

        log.Detail($"{shown} -> exit code {code}" + (output.Length > 0 ? $"; output: {output}" : ""));
        if (code != 0 && output.Length > 0) Console.WriteLine($"  {Path.GetFileName(file)}: {output}");
        return (code, output);
    }
}

/// <summary>The installer's log: short lines to the console and the install log file; detail to the file only.</summary>
internal sealed class InstallLog
{
    /// <summary>Null until the data folder is secured (and when it cannot be).</summary>
    public FileLog? File { get; set; }

    public void Info(string m)
    {
        Console.WriteLine(m);
        File?.Info(m);
    }

    public void Error(string m)
    {
        Console.WriteLine("ERROR: " + m);
        File?.Error(m);
    }

    public void Detail(string m) => File?.Info(m);
}
