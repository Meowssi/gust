namespace Gust.Core.Sensors;

/// <summary>Which part of the PC a temperature comes from: decides its plain name and its place in the list.</summary>
public enum ReadingPart { Cpu, Gpu, Motherboard, Drive, Other }

/// <summary>Plain names and sanity rules for the sensor library's temperatures (spec §8: "CPU package", "Graphics card hot spot").</summary>
public static class ReadingNames
{
    /// <summary>Readings outside this range are a disconnected or broken sensor (an open thermistor reads -40 or 127): no reading.</summary>
    public const double MinSane = -20, MaxSane = 150;

    public static string Plain(ReadingPart part, string hardwareName, string sensorName)
    {
        ArgumentNullException.ThrowIfNull(hardwareName);
        ArgumentNullException.ThrowIfNull(sensorName);
        var sensor = sensorName.Trim();
        var hardware = hardwareName.Trim();
        return part switch
        {
            ReadingPart.Cpu => sensor.StartsWith("CPU", StringComparison.OrdinalIgnoreCase) ? sensor : $"CPU {sensor}",
            ReadingPart.Gpu => "Graphics card " + (sensor.StartsWith("GPU ", StringComparison.OrdinalIgnoreCase) ? sensor[4..] : sensor),
            ReadingPart.Motherboard => $"Motherboard {sensor}",
            ReadingPart.Drive => sensor.Equals("Temperature", StringComparison.OrdinalIgnoreCase) ? hardware
                : sensor.StartsWith("Temperature ", StringComparison.OrdinalIgnoreCase) ? $"{hardware} {sensor[12..].Trim()}"
                : $"{hardware} {sensor}",
            _ => $"{hardware} {sensor}",
        };
    }

    /// <summary>
    /// True for one core's own reading ("Core #3", "CPU Core #3", "P-Core #1", "E-Core #2"): listed after the drives, so a many-core CPU
    /// never pushes the drives out of the graph's 64.
    /// </summary>
    public static bool IsPerCore(string sensorName)
    {
        ArgumentNullException.ThrowIfNull(sensorName);
        var s = sensorName.Trim();
        if (s.StartsWith("CPU ", StringComparison.OrdinalIgnoreCase)) s = s[4..];
        if (s.Length > 2 && (s[0] is 'P' or 'E' or 'p' or 'e') && s[1] == '-') s = s[2..];
        return s.StartsWith("Core #", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Sensors the library files as temperatures that are not one (Intel's "Distance to TjMax" is a margin, not a temperature).</summary>
    public static bool IsTemperature(string sensorName) =>
        !sensorName.Contains("Distance to TjMax", StringComparison.OrdinalIgnoreCase);

    /// <summary>The value when finite and sane, rounded to 0.1 °C (the sensors' float values widen to long doubles), else null.</summary>
    public static double? Sane(double? c) => c is { } v && double.IsFinite(v) && v >= MinSane && v <= MaxSane ? Math.Round(v, 1) : null;

    /// <summary>
    /// The readings in list order (CPU, graphics card, motherboard, drives, other; then by key), with repeated names made unique by
    /// " (2)", " (3)" in that order.
    /// </summary>
    public static IReadOnlyList<TemperatureReading> Order(IEnumerable<(ReadingPart Part, TemperatureReading Reading)> readings)
    {
        ArgumentNullException.ThrowIfNull(readings);
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var result = new List<TemperatureReading>();
        foreach (var (_, r) in readings.OrderBy(x => x.Part).ThenBy(x => x.Reading.Key, StringComparer.Ordinal))
        {
            var n = seen.TryGetValue(r.Name, out var k) ? k + 1 : 1;
            seen[r.Name] = n;
            result.Add(n == 1 ? r : r with { Name = $"{r.Name} ({n})" });
        }
        return result;
    }
}
