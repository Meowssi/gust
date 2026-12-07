using System.Diagnostics;
using Gust.Core;
using Gust.Core.Install;
using Gust.Update;

namespace Gust.Install;

/// <summary>
/// <c>--supervise-update</c> and <c>--finish-update</c>, run from <c>update\supervisor.exe</c>: a copy of the OLD exe, so
/// the new release never judges itself. The supervisor runs the new exe's install and checks or undoes it; the finisher
/// (a task) does the checking when the supervisor did not live to.
/// </summary>
internal static class UpdateSupervisor
{
    public static int Supervise() => Run("--supervise-update", log =>
    {
        var paths = UpdateTrust.Paths;
        using var updating = UpdateLock.TryTake();
        if (updating is null)
        {
            log.Error("Another install or update is running. Nothing was changed.");
            return (int)ApplyExit.Busy;
        }
        if (AppVersion.Parse(BuildInfo.Number) is not { } installed) return (int)ApplyExit.Failed;
        // Verified again, from the admin-only copies, into a folder of its own: this is the exe that will be run.
        var staged = Staging.Prepare(paths.UpdateDir, Path.Combine(paths.UpdateDir, "run"), UpdateTrust.Keys, UpdateTrust.Flavor,
            installed, UpdateApply.ExeVersion);
        if (staged.Refusal != Refusal.None)
        {
            log.Error($"The staged download was refused ({staged.Refusal}). Nothing was changed.");
            // --apply-update may already have said "under way" (a slow PC), so the answer goes where the tray looks.
            try { UpdateResult.NotStarted(installed.ToString(), $"the download was refused ({staged.Refusal})").Save(paths.Result); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Error($"Could not record the result: {ex.Message}"); }
            return (int)ApplyExit.Refused;
        }
        var marker = new UpdateMarker(Guid.NewGuid().ToString("N"), installed.ToString(), staged.Version!.ToString(),
            Environment.ProcessId, SettingsExisted: File.Exists(paths.Settings), WantTray: TrayRunning(Installer.ParentProcessId(log)));
        var result = UpdateRun.Apply(new UpdateHost(log, marker, staged.ExePath), marker);
        return result.State == UpdateResult.Ok ? 0 : (int)ApplyExit.Failed;
    });

    public static int Finish()
    {
        var paths = UpdateTrust.Paths;
        // Every 5 minutes while an update runs: say nothing and leave.
        if (UpdateLock.IsHeld()) return 0;
        return Run("--finish-update", log =>
        {
            using var updating = UpdateLock.TryTake();
            if (updating is null) return 0;
            if (UpdateMarker.Load(paths.Marker) is { } marker)
            {
                log.Info($"Finishing the update from {marker.From} to {marker.To}");
                return UpdateRun.Finish(new UpdateHost(log, marker, newExe: null), marker).State == UpdateResult.Ok ? 0 : 1;
            }
            if (File.Exists(paths.Marker))
            {
                log.Error($"{paths.Marker} cannot be read; making sure the service runs and clearing it");
                new ServiceRegistration(log).StartAgain(TimeSpan.FromSeconds(45));
                File.Delete(paths.Marker);
            }
            UpdateTask.Delete(log);
            return 0;
        });
    }

    private static int Run(string argument, Func<InstallLog, int> body)
    {
        if (!Installer.IsElevated() || !string.Equals(Environment.ProcessPath, UpdateTrust.Paths.Supervisor, StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine($"{argument} runs only as part of an update; nothing was changed.");
            return (int)ApplyExit.Failed;
        }
        return Installer.RunElevated(argument, folderRequired: true, body);
    }

    /// <param name="parent">The <c>--apply-update</c> process, a Gust still waiting for this one: not a tray.</param>
    private static bool TrayRunning(int? parent)
    {
        using var self = Process.GetCurrentProcess();
        var found = false;
        foreach (var p in Process.GetProcessesByName("Gust"))
        {
            using (p) found |= p.SessionId == self.SessionId && TrayProcessRule.IsTray(p.ProcessName, p.SessionId, p.Id, self.Id, parent);
        }
        return found;
    }
}
