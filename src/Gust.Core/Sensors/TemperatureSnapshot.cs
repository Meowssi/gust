namespace Gust.Core.Sensors;

/// <summary>
/// One temperature the sensor library reads (spec §8): a stable key (the library's sensor identifier), a plain name, and the value in
/// °C (null when it gave no sane reading).
/// </summary>
public sealed record TemperatureReading(string Key, string Name, double? C);

/// <summary>One motherboard fan as the sensor library reads it.</summary>
public sealed record BoardFan(string Name, int Rpm);

/// <summary>
/// One read of every temperature source. A null temperature means the source could not be read.
/// <paramref name="GpuRequired"/> is true when a discrete GPU exists (spec §7), so its reading is required.
/// </summary>
public sealed record TemperatureSnapshot(
    double? CpuPackageC,
    double? GpuCoreC,
    bool GpuRequired,
    IReadOnlyList<BoardFan> BoardFans,
    bool PawnIoMissing,
    bool BoardFansAvailable,
    IReadOnlyList<TemperatureReading>? Readings = null);

public interface ITemperatureSource : IDisposable
{
    /// <summary>May block; only the sensor thread calls it.</summary>
    TemperatureSnapshot Read();
}
