using System.Globalization;
using System.Xml.Linq;

namespace Gust.Update;

/// <summary>
/// The finisher task, for <c>schtasks /Create /XML</c>: SYSTEM, a minute after start-up (a power cut) and every 5 minutes (a
/// supervisor that died without a restart), on battery too. It exits at once while the supervisor holds the update lock.
/// </summary>
public static class UpdateTaskXml
{
    public const string TaskName = "Gust finish update";

    public static string For(string supervisorPath, DateTime now)
    {
        ArgumentException.ThrowIfNullOrEmpty(supervisorPath);
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        XElement E(string name, params object[] content) => new(ns + name, content);
        var start = now.AddMinutes(5).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

        // The order inside a trigger is fixed by the schema: Enabled, StartBoundary, Repetition, then the trigger's own.
        var task = E("Task", new XAttribute("version", "1.2"),
            E("Triggers",
                E("BootTrigger", E("Enabled", "true"), E("Delay", "PT1M")),
                E("TimeTrigger", E("Enabled", "true"), E("StartBoundary", start),
                    E("Repetition", E("Interval", "PT5M"), E("StopAtDurationEnd", "false")))),
            E("Principals", E("Principal", new XAttribute("id", "Author"), E("UserId", "S-1-5-18"), E("RunLevel", "HighestAvailable"))),
            E("Settings",
                E("MultipleInstancesPolicy", "IgnoreNew"),
                E("DisallowStartIfOnBatteries", "false"),
                E("StopIfGoingOnBatteries", "false"),
                E("StartWhenAvailable", "true"),
                E("Enabled", "true"),
                E("ExecutionTimeLimit", "PT30M")),
            E("Actions", new XAttribute("Context", "Author"),
                E("Exec", E("Command", supervisorPath), E("Arguments", "--finish-update"))));
        return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" + task;
    }
}
