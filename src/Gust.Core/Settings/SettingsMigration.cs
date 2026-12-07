using Gust.Core.Devices.Thermaltake;
using Gust.Core.Fans;

namespace Gust.Core.Settings;

/// <summary>Moves v1 settings to v2 without ever giving a port a lower speed than v1 did.</summary>
public static class SettingsMigration
{
    public static GustSettings FromV1(GustSettingsV1 v1)
    {
        var d = GustSettings.Default;
        var groups = new List<GroupSettings>
        {
            d.Group(GustSettings.CaseId) with
            {
                Mode = v1.Mode,
                ManualSpeed = v1.AllManualSpeed,
                Curve = [.. v1.Curve],
                Input = GroupInput.CpuGpuHotter,
            },
            d.Group(GustSettings.PumpId),
            d.Group(GustSettings.GpuId),
        };
        var assignments = new Dictionary<string, string>();
        var n = 0;
        foreach (var (controllerKey, speed) in v1.ControllerManualSpeeds.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (speed == v1.AllManualSpeed) continue;
            n++;
            var id = $"ctrl-{n}";
            groups.Add(new GroupSettings(id, $"Controller {n}", GroupKind.Custom, v1.Mode, speed, [.. v1.Curve], GroupInput.CpuGpuHotter));
            for (var port = 1; port <= TtFamilies.PortCount; port++)
                assignments[new FanKey("tt", controllerKey, port).ToString()] = id;
        }
        return new GustSettings(2, groups, assignments, [], v1.Lighting);
    }
}
