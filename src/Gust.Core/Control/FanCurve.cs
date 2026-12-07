using System.Text.Json.Serialization;

namespace Gust.Core.Control;

public readonly record struct CurvePoint(
    [property: JsonRequired] int TempC,
    [property: JsonRequired] int SpeedPercent);

/// <summary>Temperature to fan speed: linear between points, flat outside, rounded up, clamped 30-100.</summary>
public sealed class FanCurve
{
    private const int MinSpeed = 30;
    private const int MaxSpeed = 100;
    private readonly CurvePoint[] _points;

    public FanCurve(IReadOnlyList<CurvePoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count == 0) throw new ArgumentException("A curve needs at least one point.", nameof(points));
        _points = points.OrderBy(p => p.TempC).ToArray();
    }

    public static IReadOnlyList<CurvePoint> Default { get; } =
        [new CurvePoint(50, 50), new CurvePoint(80, 100)];

    public int SpeedFor(double tempC)
    {
        // Fail safe: an unreadable temperature must never pick the lowest speed.
        if (!double.IsFinite(tempC)) return MaxSpeed;
        double speed;
        var first = _points[0];
        var last = _points[^1];
        if (tempC <= first.TempC) speed = first.SpeedPercent;
        else if (tempC >= last.TempC) speed = last.SpeedPercent;
        else
        {
            speed = last.SpeedPercent;
            for (var i = 1; i < _points.Length; i++)
            {
                var a = _points[i - 1];
                var b = _points[i];
                if (tempC > b.TempC) continue;
                speed = b.TempC == a.TempC
                    ? b.SpeedPercent
                    : a.SpeedPercent + (tempC - a.TempC) * (b.SpeedPercent - a.SpeedPercent) / (b.TempC - a.TempC);
                break;
            }
        }
        // The 1e-9 stops floating-point noise (e.g. 75.00000000000001) from rounding an exact value up a whole percent.
        var rounded = (int)Math.Ceiling(speed - 1e-9);
        return Math.Clamp(rounded, MinSpeed, MaxSpeed);
    }
}
