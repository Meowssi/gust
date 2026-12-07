using Gust.Core.Ipc;

namespace Gust.Core.Tray;

/// <summary>
/// The window graph's axes (spec §8 Logs): the last 24 hours across, CPU and GPU temperature on a fixed
/// 0–110 °C axis, average RPM per controller on a second axis that starts at 0 and rounds up to 500s.
/// Values outside an axis are drawn at its edge.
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

    /// <summary>0 is the bottom of the plot (top + height), <paramref name="axisMax"/> the top; clamped.</summary>
    public static float ValueToY(double value, double axisMax, float top, float height)
    {
        if (axisMax <= 0 || !double.IsFinite(value)) value = 0;
        var fraction = Math.Clamp(axisMax <= 0 ? 0 : value / axisMax, 0, 1);
        return (float)(top + height - fraction * height);
    }

    /// <summary><paramref name="end"/> − <paramref name="window"/> is the left edge, <paramref name="end"/> the right; clamped.</summary>
    public static float TimeToX(DateTimeOffset t, DateTimeOffset end, TimeSpan window, float left, float width)
    {
        if (window <= TimeSpan.Zero) return left + width;
        var fraction = Math.Clamp(1 - (end - t).TotalSeconds / window.TotalSeconds, 0, 1);
        return (float)(left + fraction * width);
    }
}
