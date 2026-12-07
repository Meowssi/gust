namespace Gust.Core.Fans;

public enum GroupKind { Case, Pump, Gpu, Custom }

public enum GroupInput { Cpu, Gpu, CpuGpuHotter }

/// <summary>Lowest speed a group may ask for. The pump group never goes below 70%; every other group below 30%.</summary>
public static class FanFloors
{
    public const int Case = 30, Pump = 70;

    public static int For(GroupKind kind) => kind == GroupKind.Pump ? Pump : Case;

    /// <summary>The higher of the group's floor and the fan's own minimum.</summary>
    public static int Effective(GroupKind kind, int fanMinPercent) => Math.Max(For(kind), fanMinPercent);
}
