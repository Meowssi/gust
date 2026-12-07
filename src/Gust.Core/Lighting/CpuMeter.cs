using Gust.Core.Time;

namespace Gust.Core.Lighting;

/// <summary>
/// A process's share of the whole machine (Global Constraints), for <see cref="FrameGovernor.ReportCpu"/>:
/// Δ process CPU time / (Δ wall time × logical processors) × 100, over the window since the last figure.
/// A window shorter than 0.5 s gives NaN (the governor ignores it) and keeps its start, so a sample taken
/// right after construction never lands a huge figure from a few microseconds.
/// </summary>
public sealed class CpuMeter
{
    private static readonly TimeSpan MinWindow = TimeSpan.FromMilliseconds(500);

    private readonly IClock _clock;
    private readonly Func<TimeSpan> _processCpuTime;
    private readonly int _processorCount;
    private TimeSpan _lastCpu;
    private TimeSpan _lastWall;

    public CpuMeter(IClock clock, Func<TimeSpan> processCpuTime, int processorCount)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(processCpuTime);
        ArgumentOutOfRangeException.ThrowIfLessThan(processorCount, 1);
        _clock = clock;
        _processCpuTime = processCpuTime;
        _processorCount = processorCount;
        _lastCpu = processCpuTime();
        _lastWall = clock.Now;
    }

    public double Sample()
    {
        var wall = _clock.Now;
        var dWall = wall - _lastWall;
        if (dWall < MinWindow) return double.NaN;
        var cpu = _processCpuTime();
        var dCpu = cpu - _lastCpu;
        _lastCpu = cpu;
        _lastWall = wall;
        return dCpu.Ticks / (dWall.Ticks * (double)_processorCount) * 100;
    }
}
