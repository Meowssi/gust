namespace Gust.Core.Fans;

/// <summary>A fan or hardware app that can fight Gust over fan speeds. <paramref name="ProcessNames"/> have no ".exe".</summary>
public sealed record KnownFanApp(string Id, string Name, IReadOnlyList<string> ProcessNames);

/// <summary>The apps Gust looks for (spec §17). Gust closes one only when the user chose that.</summary>
public static class KnownFanApps
{
    public static IReadOnlyList<KnownFanApp> All { get; } =
    [
        new("afterburner", "MSI Afterburner", ["MSIAfterburner"]),
        new("fancontrol", "FanControl", ["FanControl"]),
        new("armourycrate", "Armoury Crate", ["ArmouryCrate"]),
        new("msicenter", "MSI Center", ["MSI Center", "MSI.CentralServer"]),
        new("speedfan", "SpeedFan", ["speedfan"]),
        new("argus", "Argus Monitor", ["ArgusMonitor"]),
        new("nzxtcam", "NZXT CAM", ["NZXT CAM"]),
        new("icue", "Corsair iCUE", ["iCUE"]),
        new("precisionx1", "EVGA Precision X1", ["PrecisionX_x64"]),
        new("aisuite", "ASUS AI Suite 3", ["AISuite3"]),
    ];

    public static KnownFanApp? Find(string? id) => All.FirstOrDefault(a => a.Id == id);
}
