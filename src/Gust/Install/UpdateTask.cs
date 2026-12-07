using System.Text;
using Gust.Update;

namespace Gust.Install;

/// <summary>Registers and removes the finisher task (<see cref="UpdateTaskXml"/>) with <c>schtasks</c> from System32.</summary>
internal static class UpdateTask
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static string Schtasks => Path.Combine(Environment.SystemDirectory, "schtasks.exe");

    /// <summary>Throws when Windows did not take the task: an update must not start without it.</summary>
    public static void Register(InstallLog log)
    {
        var xml = Path.Combine(UpdateTrust.Paths.UpdateDir, "finisher.xml");
        File.WriteAllText(xml, UpdateTaskXml.For(UpdateTrust.Paths.Supervisor, DateTime.Now), Encoding.Unicode);
        var (code, _) = Installer.RunCommand(log, Schtasks, ["/Create", "/TN", UpdateTaskXml.TaskName, "/XML", xml, "/F"], Timeout);
        if (code != 0) throw new InvalidOperationException($"Windows did not register the \"{UpdateTaskXml.TaskName}\" task (schtasks exit code {code}).");
    }

    /// <summary>Removes the task if it is there. A failure is only logged: a task with nothing to finish removes itself.</summary>
    public static void Delete(InstallLog log)
    {
        var (code, _) = Installer.RunCommand(log, Schtasks, ["/Query", "/TN", UpdateTaskXml.TaskName], Timeout);
        if (code != 0) return;
        var (deleted, _) = Installer.RunCommand(log, Schtasks, ["/Delete", "/TN", UpdateTaskXml.TaskName, "/F"], Timeout);
        if (deleted != 0) log.Error($"Could not remove the \"{UpdateTaskXml.TaskName}\" task (schtasks exit code {deleted})");
    }
}
