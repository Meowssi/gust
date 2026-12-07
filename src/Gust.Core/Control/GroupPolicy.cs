namespace Gust.Core.Control;

public sealed record GroupPolicyInput(FanMode Mode, int ManualSpeed, int? CurveSpeed, bool InputMissing, int FloorPercent);

/// <summary>Speed of one fan group (spec §8): never below its floor, never above 100, and 100 when Auto cannot be trusted.</summary>
public static class GroupPolicy
{
    private const int MaxSpeed = 100;

    /// <summary>The group's speed: Manual uses ManualSpeed; Auto uses CurveSpeed, or 100 when the input is missing or CurveSpeed is null. Clamped to [FloorPercent, 100].</summary>
    public static int Speed(GroupPolicyInput g)
    {
        ArgumentNullException.ThrowIfNull(g);
        var speed = g.Mode == FanMode.Auto
            ? (g.InputMissing || g.CurveSpeed is null ? MaxSpeed : g.CurveSpeed.Value)
            : g.ManualSpeed;
        return Math.Clamp(speed, Math.Min(g.FloorPercent, MaxSpeed), MaxSpeed);
    }

    /// <summary>One fan's normal target: Math.Clamp(groupSpeed, fanFloor, 100).</summary>
    public static int FanSpeed(int groupSpeed, int fanFloor) =>
        Math.Clamp(groupSpeed, Math.Min(fanFloor, MaxSpeed), MaxSpeed);
}
