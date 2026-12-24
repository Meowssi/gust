using Gust.Core.Ipc;

namespace Gust.Core.Tray;

/// <summary>
/// The window graph's axes (spec §8 Logs): CPU and GPU temperature on a fixed 0–110 °C axis,
/// average RPM per group on a second axis that starts at 0 and rounds up to 500s.
/// </summary>
public static class GraphScale
{
    public const double TempAxisMaxC = 110;
    public const int RpmStep = 500;

    /// <summary>The highest average RPM in the samples, rounded up to a multiple of 500; at least 500.</summary>
    public static int RpmAxisMax(IEnumerable<HistoryChunkSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var max = 0;
        foreach (var s in samples)
            foreach (var r in s.AvgRpm)
                if (r > max) max = r;
        var steps = Math.Max(1, (max + RpmStep - 1) / RpmStep);
        return steps * RpmStep;
    }
}
