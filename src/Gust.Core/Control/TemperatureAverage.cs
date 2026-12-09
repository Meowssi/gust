using Gust.Core.Time;

namespace Gust.Core.Control;

/// <summary>
/// The mean of the finite reads at most <c>window</c> old, rounded to 0.1 °C; null when there is none (steady-temps spec §1). A null or
/// non-finite read is not averaged: the emergency rule and the safety monitor act on the raw read instead.
/// </summary>
public sealed class TemperatureAverage
{
    private readonly IClock _clock;
    private readonly TimeSpan _window;
    private readonly List<(TimeSpan At, double C)> _reads = [];

    public TemperatureAverage(IClock clock, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        _window = window;
    }

    public void Add(double? c)
    {
        var now = _clock.Now;
        Prune(now);
        if (c is { } v && double.IsFinite(v)) _reads.Add((now, v));
    }

    public double? Value
    {
        get
        {
            Prune(_clock.Now);
            return _reads.Count == 0 ? null : Math.Round(_reads.Average(r => r.C), 1);
        }
    }

    public void Reset() => _reads.Clear();

    private void Prune(TimeSpan now) => _reads.RemoveAll(r => now - r.At > _window);
}
