using Gust.Core.Time;

namespace Gust.Core.Control;

/// <summary>Returns the highest speed pushed within the window, so a rise applies at once and a drop only after the window passes.</summary>
public sealed class PeakHoldSmoother
{
    private readonly IClock _clock;
    private readonly TimeSpan _window;
    private readonly List<(TimeSpan At, int Speed)> _samples = [];

    public PeakHoldSmoother(IClock clock, TimeSpan window)
    {
        _clock = clock;
        _window = window;
    }

    public int Push(int speed)
    {
        var now = _clock.Now;
        _samples.RemoveAll(s => now - s.At > _window);
        _samples.Add((now, speed));
        return _samples.Max(s => s.Speed);
    }

    public void Reset() => _samples.Clear();
}
