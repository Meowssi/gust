namespace Gust.Core.Control;

/// <summary>
/// Trips at CPU 90 or GPU 83 C; clears only when CPU is below 80 and GPU below 75. A missing (null) reading
/// neither trips nor blocks clearing. A non-finite reading (NaN, infinity) counts as hot: it trips and blocks
/// clearing, because NaN fails every comparison and would otherwise clear an active emergency.
/// </summary>
public sealed class EmergencyRule
{
    public bool Active { get; private set; }

    public bool Update(double? cpuC, double? gpuC)
    {
        cpuC = HotIfNotFinite(cpuC);
        gpuC = HotIfNotFinite(gpuC);
        if (cpuC >= 90 || gpuC >= 83) Active = true;
        else if (Active && !(cpuC >= 80) && !(gpuC >= 75)) Active = false;
        return Active;
    }

    private static double? HotIfNotFinite(double? c) =>
        c is { } v && !double.IsFinite(v) ? double.PositiveInfinity : c;
}
