namespace Gust.Core.Control;

/// <summary>
/// The emergency rule (steady-temps spec §2), every mode, not editable. Trips when the 10 s average reaches CPU 90 or GPU 83 °C, when
/// one latest read reaches the backstop (CPU 100 or GPU 90 °C), or when a latest read is not a number. Clears only when no trip
/// condition holds and both the averages and the latest reads are below CPU 80 and GPU 75 °C (so a backstop trip, made while the
/// average is still cool, holds until the reads themselves cool down). A missing (null) value never trips. A missing CPU average blocks
/// clearing (the CPU is always required, so a hung sensor cannot show it cooled down); a missing GPU average does not (the GPU may be
/// absent). A non-finite latest read counts as hot: it trips and blocks clearing, because NaN fails every comparison and would otherwise
/// clear an active emergency. Averages are always finite or null (<see cref="TemperatureAverage"/>).
/// </summary>
public sealed class EmergencyRule
{
    public const double TripCpu = 90, TripGpu = 83, ClearCpu = 80, ClearGpu = 75, BackstopCpu = 100, BackstopGpu = 90;

    public bool Active { get; private set; }

    public bool Update(double? cpuAverage, double? gpuAverage, double? cpuLatest, double? gpuLatest)
    {
        cpuLatest = HotIfNotFinite(cpuLatest);
        gpuLatest = HotIfNotFinite(gpuLatest);
        var trip = cpuAverage >= TripCpu || gpuAverage >= TripGpu || cpuLatest >= BackstopCpu || gpuLatest >= BackstopGpu;
        if (trip) Active = true;
        else if (Active && cpuAverage is not null && !(cpuAverage >= ClearCpu) && !(gpuAverage >= ClearGpu)
                 && !(cpuLatest >= ClearCpu) && !(gpuLatest >= ClearGpu)) Active = false;
        return Active;
    }

    private static double? HotIfNotFinite(double? c) =>
        c is { } v && !double.IsFinite(v) ? double.PositiveInfinity : c;
}
