using System.Text.Json.Serialization;
using Gust.Core.Control;
using Gust.Core.Lighting;

namespace Gust.Core.Settings;

public sealed record GustSettingsV1(
    [property: JsonRequired] int Version,
    [property: JsonRequired] FanMode Mode,
    [property: JsonRequired] int AllManualSpeed,
    [property: JsonRequired] Dictionary<string, int> ControllerManualSpeeds,
    [property: JsonRequired] List<CurvePoint> Curve,
    [property: JsonRequired] LightingSettings Lighting)
{
    public static GustSettingsV1 Default =>
        new GustSettingsV1(1, FanMode.Manual, 100, new Dictionary<string, int>(), [.. FanCurve.Default], LightingSettings.Default);
}
