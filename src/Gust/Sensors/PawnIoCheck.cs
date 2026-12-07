using System.ServiceProcess;

namespace Gust.Sensors;

/// <summary>
/// PawnIO is the driver LHM needs for CPU temperature and motherboard fans. It registers as a kernel
/// driver service; the name is confirmed live (Task 10 Step 2) and recorded in docs/hardware-notes.md.
/// </summary>
public static class PawnIoCheck
{
    public const string ServiceName = "PawnIO";

    /// <summary>True when a driver or service named PawnIO (case-insensitive) is registered. False when the list cannot be read.</summary>
    public static bool IsInstalled()
    {
        try
        {
            return HasPawnIo(ServiceController.GetDevices()) || HasPawnIo(ServiceController.GetServices());
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool HasPawnIo(ServiceController[] controllers)
    {
        bool found = false;
        foreach (var c in controllers)
        {
            if (string.Equals(c.ServiceName, ServiceName, StringComparison.OrdinalIgnoreCase)) found = true;
            c.Dispose();
        }
        return found;
    }
}
