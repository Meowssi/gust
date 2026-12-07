using System.Management;

namespace Gust.Sensors;

/// <summary>
/// Decides whether a discrete GPU exists from Windows' own device list (spec §7), not from what LHM sees:
/// LHM can miss the GPU from a service before anyone logs in.
/// </summary>
public static class GpuPresence
{
    /// <summary>
    /// Reads <c>Win32_VideoController</c> names. When the query fails the answer is true: an unknown GPU is
    /// treated as present, so its temperature stays required and the fail-safe holds rather than ignoring it.
    /// </summary>
    public static bool IsDiscreteGpuPresent()
    {
        try
        {
            var names = new List<string>();
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
            using var results = searcher.Get();
            foreach (var item in results)
            {
                using (item)
                {
                    if (item["Name"] is string name) names.Add(name);
                }
            }
            return IsDiscrete(names);
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>
    /// The name rule: contains "NVIDIA" → discrete; contains "AMD" or "Radeon" and does not end in "Graphics"
    /// (AMD's built-in processor graphics are "AMD Radeon(TM) Graphics"; this AMD rule is untested) → discrete;
    /// anything else → not discrete.
    /// </summary>
    public static bool IsDiscrete(IEnumerable<string> adapterNames)
    {
        ArgumentNullException.ThrowIfNull(adapterNames);
        foreach (var raw in adapterNames)
        {
            var name = raw.Trim();
            if (name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) return true;
            if ((name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || name.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
                && !name.EndsWith("Graphics", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
