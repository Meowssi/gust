using Gust.Core.Fans;
using Gust.Core.Settings;

namespace Gust.Core.Control;

/// <summary>The one speed choice the user makes, for every fan Gust controls except pumps, which stay at 100%.</summary>
public enum SpeedChoice { Quiet, Normal, Cool, Full }

/// <summary>
/// What each <see cref="SpeedChoice"/> sets: Quiet, Normal and Cool are one fixed curve each, read at the hotter of CPU and graphics
/// card; Full is Manual 100%. Every curve reaches 100% before the emergency temperatures (<see cref="EmergencyRule"/>), and the floors
/// and fail-safes apply to them as to any other setting.
/// </summary>
public static class SpeedChoiceRules
{
    /// <summary>The choice's curve; null for Full, which has none.</summary>
    public static IReadOnlyList<CurvePoint>? Curve(SpeedChoice choice) => choice switch
    {
        SpeedChoice.Quiet => [new CurvePoint(60, 30), new CurvePoint(80, 100)],
        SpeedChoice.Normal => [new CurvePoint(50, 50), new CurvePoint(80, 100)],
        SpeedChoice.Cool => [new CurvePoint(50, 70), new CurvePoint(70, 100)],
        SpeedChoice.Full => null,
        _ => throw new ArgumentOutOfRangeException(nameof(choice)),
    };

    /// <summary>The group with the choice set; a pump group goes to 100% whatever the choice.</summary>
    public static GroupSettings Apply(GroupSettings g, SpeedChoice choice)
    {
        ArgumentNullException.ThrowIfNull(g);
        return g.Kind == GroupKind.Pump || Curve(choice) is not { } curve
            ? g with { Mode = FanMode.Manual, ManualSpeed = 100 }
            : g with { Mode = FanMode.Auto, Curve = [.. curve], Input = GroupInput.CpuGpuHotter };
    }
}
