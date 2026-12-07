namespace Gust.Core.Tray;

/// <summary>
/// Which lines the window graph shows (spec §8): the CPU and GPU lines (on by default) and the chosen readings by key (none by
/// default). Saved as window preferences: "1"/"0" for CPU and GPU, the reading keys one per line.
/// </summary>
public sealed record ChartChoice(bool Cpu, bool Gpu, IReadOnlySet<string> Readings)
{
    public static ChartChoice Default { get; } = new(true, true, new HashSet<string>(StringComparer.Ordinal));

    public static ChartChoice Parse(string? cpu, string? gpu, string? readings) => new(
        cpu != "0", gpu != "0",
        new HashSet<string>((readings ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.Ordinal));

    public static string Flag(bool on) => on ? "1" : "0";

    public string ReadingsText => string.Join('\n', Readings.Order(StringComparer.Ordinal));

    public ChartChoice WithReading(string key, bool on)
    {
        var set = new HashSet<string>(Readings, StringComparer.Ordinal);
        if (on) set.Add(key);
        else set.Remove(key);
        return this with { Readings = set };
    }
}
