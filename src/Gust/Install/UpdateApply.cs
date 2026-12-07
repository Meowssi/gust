using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Security.AccessControl;
using System.Security.Principal;
using Gust.Core;
using Gust.Core.Time;
using Gust.Update;

namespace Gust.Install;

/// <summary>
/// <c>--apply-update &lt;folder&gt;</c>, run by the INSTALLED exe with the administrator prompt: copy the download where only
/// administrators can write, verify the copies, and hand over to a supervisor (a copy of this old, trusted exe). Stops at
/// the first failure with nothing changed.
/// </summary>
internal static class UpdateApply
{
    private static readonly TimeSpan HandOverWait = TimeSpan.FromSeconds(15);

    public static int Run(string folder)
    {
        if (!Installer.IsElevated())
        {
            Console.WriteLine("--apply-update needs administrator rights; nothing was changed.");
            return (int)ApplyExit.Failed;
        }
        return Installer.RunElevated("--apply-update", folderRequired: true, log => (int)Apply(log, folder));
    }

    private static ApplyExit Apply(InstallLog log, string folder)
    {
        var paths = UpdateTrust.Paths;
        if (!string.Equals(Environment.ProcessPath, paths.InstalledExe, StringComparison.OrdinalIgnoreCase))
        {
            log.Error($"Only the installed Gust ({paths.InstalledExe}) applies updates. Nothing was changed.");
            return ApplyExit.Failed;
        }
        if (!SameAccountAsDesktop(log))
        {
            log.Error("The administrator prompt was answered with another account. Sign in as an administrator to update. Nothing was changed.");
            return ApplyExit.OtherAccount;
        }
        using var applying = UpdateLock.TryTake(UpdateLock.Apply);
        if (applying is null || UpdateLock.IsHeld() || File.Exists(paths.Marker))
        {
            log.Error("An update or install is already running (or unfinished). Nothing was changed.");
            return ApplyExit.Busy;
        }
        if (AppVersion.Parse(BuildInfo.Number) is not { } installed)
        {
            log.Error($"This build has no release number ({BuildInfo.Number}). Nothing was changed.");
            return ApplyExit.Failed;
        }

        try
        {
            EmptySecured(paths.UpdateDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A supervisor or finisher still running keeps its own exe from being deleted.
            log.Error($"{paths.UpdateDir} is still in use ({ex.Message}). Nothing was changed.");
            return ApplyExit.Busy;
        }
        var staged = Staging.Prepare(folder, paths.UpdateDir, UpdateTrust.Keys, UpdateTrust.Flavor, installed, ExeVersion);
        if (staged.Refusal != Refusal.None)
        {
            log.Error($"The download was refused ({staged.Refusal}). Nothing was changed.");
            return staged.Refusal == Refusal.CannotCopy ? ApplyExit.Failed : ApplyExit.Refused;
        }
        log.Info($"Verified Gust {staged.Version}; handing over to the supervisor");

        SafeCopy.Replace(paths.InstalledExe, paths.Supervisor);
        using var supervisor = Process.Start(new ProcessStartInfo(paths.Supervisor, "--supervise-update") { UseShellExecute = false, CreateNoWindow = true });
        if (supervisor is null) return ApplyExit.Failed;
        // Held until the supervisor has written its marker, so no second apply can empty the folder under it.
        var clock = new SystemClock(); // does not count sleep
        var deadline = clock.Now + HandOverWait;
        while (clock.Now < deadline && !File.Exists(paths.Marker) && !supervisor.WaitForExit(TimeSpan.FromMilliseconds(250))) { }
        var running = !supervisor.HasExited; // read first: one that ends right now has written its marker already
        var outcome = HandOver.Judge(File.Exists(paths.Marker), running);
        if (outcome != ApplyExit.HandedOver) log.Error("The supervisor did not take over; see its lines above.");
        return outcome;
    }

    /// <summary>The version an exe reports about itself, or null.</summary>
    internal static string? ExeVersion(string path) => FileVersionInfo.GetVersionInfo(path).ProductVersion;

    /// <summary>An empty folder that only SYSTEM and Administrators can read or write.</summary>
    private static void EmptySecured(string folder)
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
        {
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }
        new DirectoryInfo(folder).Create(security);
    }

    /// <summary>
    /// True when this elevated process is the user at the desktop. A prompt answered with another account's password would
    /// start the tray and write settings for the wrong person.
    /// </summary>
    private static bool SameAccountAsDesktop(InstallLog log)
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            using var identity = WindowsIdentity.GetCurrent();
            using var searcher = new ManagementObjectSearcher(
                $"SELECT * FROM Win32_Process WHERE Name = 'explorer.exe' AND SessionId = {self.SessionId.ToString(CultureInfo.InvariantCulture)}");
            using var results = searcher.Get();
            foreach (var o in results)
            {
                using var process = (ManagementObject)o;
                var owner = new object[1];
                if (Convert.ToUInt32(process.InvokeMethod("GetOwnerSid", owner), CultureInfo.InvariantCulture) == 0
                    && string.Equals(owner[0] as string, identity.User?.Value, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or InvalidCastException)
        {
            log.Error($"Could not tell who is signed in: {ex.Message}");
        }
        return false;
    }
}
