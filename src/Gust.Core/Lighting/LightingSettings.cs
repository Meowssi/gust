using System.Text.Json.Serialization;
using Gust.Core.Devices;

namespace Gust.Core.Lighting;

public enum Effect { Solid, Rainbow, Flow, Wave, Breathing, Blink, Ripple, Off }

public sealed record LightingSettings(
    [property: JsonRequired] Effect Effect,
    [property: JsonRequired] Rgb Color,
    [property: JsonRequired] int BrightnessPercent,
    [property: JsonRequired] int Speed)
{
    public static LightingSettings Default { get; } = new(Effect.Rainbow, new Rgb(255, 255, 255), 100, 2);
}
