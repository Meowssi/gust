using System.Text.Json.Serialization;
using Gust.Core.Control;
using Gust.Core.Fans;

namespace Gust.Core.Settings;

public sealed record GroupSettings(
    [property: JsonRequired] string Id,
    [property: JsonRequired] string Name,
    [property: JsonRequired] GroupKind Kind,
    [property: JsonRequired] FanMode Mode,
    [property: JsonRequired] int ManualSpeed,
    [property: JsonRequired] List<CurvePoint> Curve,
    [property: JsonRequired] GroupInput Input);
