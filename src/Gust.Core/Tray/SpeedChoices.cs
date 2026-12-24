using System.Globalization;
using Gust.Core.Control;
using Gust.Core.Fans;
using Gust.Core.Ipc;

namespace Gust.Core.Tray;

/// <summary>What the window shows of the speed choice (<see cref="SpeedChoiceRules"/>).</summary>
public static class SpeedChoices
{
    public static IReadOnlyList<SpeedChoice> All { get; } = Enum.GetValues<SpeedChoice>();

    /// <summary>The choice the service is running now; null when its groups hold something else (speeds set in an older Gust).</summary>
    public static SpeedChoice? Current(State s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.MaxNow) return SpeedChoice.Full;
        if (!s.Groups.Where(g => g.Kind == GroupKind.Pump).All(IsFull)) return null;
        var groups = StateView.ControlGroups(s);
        foreach (var choice in All)
            if (groups.Count > 0 && groups.All(g => Has(g, choice))) return choice;
        return null;
    }

    /// <summary>Whether the group already runs the choice. A pump group's only choice is 100%.</summary>
    public static bool Has(GroupState g, SpeedChoice choice)
    {
        ArgumentNullException.ThrowIfNull(g);
        return g.Kind == GroupKind.Pump || SpeedChoiceRules.Curve(choice) is not { } curve
            ? IsFull(g)
            : g.Mode == FanMode.Auto && g.Input == GroupInput.CpuGpuHotter && g.Curve.SequenceEqual(curve);
    }

    /// <summary>The short line on the choice's button.</summary>
    public static string Hint(SpeedChoice choice) =>
        SpeedChoiceRules.Curve(choice) is { } curve ? $"{curve[0].SpeedPercent}% and up" : "Always 100%";

    /// <summary>What the choice does, in one line.</summary>
    public static string Explain(SpeedChoice? choice) => choice switch
    {
        null => "Your fans still use speeds set in an older Gust. Pick one of these to replace them.",
        { } c when SpeedChoiceRules.Curve(c) is { } curve =>
            $"{c}: {curve[0].SpeedPercent}% up to {curve[0].TempC}°, then faster as your PC gets hotter. 100% from {curve[^1].TempC}°.",
        _ => "Full: every fan at 100%, all the time.",
    };

    /// <summary>What the fans do now: the temperature that counts, and the speed it gives.</summary>
    public static string Now(State s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var groups = StateView.ControlGroups(s).Where(g => StateView.RunsAny(s, g)).ToList();
        // Each fan's own target: a group's is only the highest of them, and one held at 100% must not hide the others.
        var keys = groups.SelectMany(g => g.FanKeys).ToHashSet(StringComparer.Ordinal);
        var ports = s.Controllers.Where(c => !c.Gone)
            .SelectMany(c => c.Ports.Where(p => p.Controlled && !p.Releasing && keys.Contains(new FanKey(c.Source, c.Key, p.Port).ToString()))).ToList();
        if (ports.Count == 0) return "Gust is not controlling any fan yet. Switch fans on under Fans.";
        var speeds = ports.Where(p => !p.NoFan).Select(p => p.TargetPercent).Distinct().Order().ToList();
        if (speeds.Count == 0) return "None of the fans Gust controls is reporting a speed yet.";
        var fans = speeds.Count == 1 ? $"fans at {speeds[0]}%" : $"fans at {speeds[0]}% to {speeds[^1]}%";
        if (groups.All(g => g.InputMissing)) return $"No temperature reading, so {fans} to be safe.";
        var (cpu, gpu) = (Finite(s.CpuC), Finite(s.GpuC));
        // Speeds from an older Gust may follow one temperature or none: only the choices always follow the hotter one.
        if (Current(s) is null || (cpu is null && gpu is null)) return $"Now: {fans}.";
        var (name, hot) = gpu is null || cpu >= gpu ? ("CPU", cpu!.Value) : ("Graphics card", gpu.Value);
        return $"Now: {name} {Math.Round(hot, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture)}°, {fans}.";
    }

    private static bool IsFull(GroupState g) => g.Mode == FanMode.Manual && g.ManualSpeed == 100;

    private static double? Finite(double? v) => v is { } x && double.IsFinite(x) ? x : null;
}
