namespace Gust.Core.Fans;

/// <param name="MinPercent">The lowest speed the source allows for this fan (30 unless it says more).</param>
/// <param name="Leds">Lighting LEDs on this fan; 0 when it has no lights.</param>
/// <param name="LikelyPump">The name suggests a pump, so the 70% pump floor probably applies.</param>
public sealed record FanDescriptor(FanKey Key, string Name, FanCapabilities Capabilities, int MinPercent, int Leds, bool LikelyPump = false);
