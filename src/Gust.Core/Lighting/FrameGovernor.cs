using Gust.Core.Time;

namespace Gust.Core.Lighting;

/// <summary>
/// Steps the lighting frame rate (20, 15, 10) down when the machine is busy and back up when idle.
/// CPU values are percents of the whole machine (0.8 means 0.8%).
/// </summary>
public sealed class FrameGovernor
{
    private static readonly int[] Levels = [10, 15, 20];
    private static readonly TimeSpan DownWindow = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan UpWindow = TimeSpan.FromSeconds(60);
    private const double DownThreshold = 0.8;
    private const double UpThreshold = 0.4;

    private readonly IClock _clock;
    private readonly List<(TimeSpan At, double Cpu)> _samples = [];
    private TimeSpan? _firstSinceClear;
    private int _level = Levels.Length - 1;

    public FrameGovernor(IClock clock) => _clock = clock;

    public int FramesPerSecond => Levels[_level];

    public void ReportCpu(double machineCpuPercent)
    {
        if (!double.IsFinite(machineCpuPercent)) return;
        var now = _clock.Now;
        _firstSinceClear ??= now;
        _samples.Add((now, machineCpuPercent));
        _samples.RemoveAll(s => now - s.At > UpWindow);

        if (_level > 0 && Average(now, DownWindow) is double hi && hi > DownThreshold)
        {
            _level--;
            _samples.Clear();
            _firstSinceClear = null;
        }
        else if (_level < Levels.Length - 1 && Average(now, UpWindow) is double lo && lo < UpThreshold)
        {
            _level++;
            _samples.Clear();
            _firstSinceClear = null;
        }
    }

    // Average over the window, or null until the window has fully elapsed since the first sample after the last clear.
    private double? Average(TimeSpan now, TimeSpan window)
    {
        if (_firstSinceClear is not { } first || now - first < window) return null;
        var inWindow = _samples.Where(s => now - s.At <= window).ToList();
        if (inWindow.Count == 0) return null;
        return inWindow.Average(s => s.Cpu);
    }
}
