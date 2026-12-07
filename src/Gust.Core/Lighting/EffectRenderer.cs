using Gust.Core.Devices;

namespace Gust.Core.Lighting;

public static class EffectRenderer
{
    public static bool IsAnimated(Effect e) => e is not (Effect.Solid or Effect.Off);

    public static TimeSpan Period(int speed) => speed switch
    {
        1 => TimeSpan.FromSeconds(8),
        2 => TimeSpan.FromSeconds(4),
        3 => TimeSpan.FromSeconds(2),
        4 => TimeSpan.FromSeconds(1),
        _ => throw new ArgumentOutOfRangeException(nameof(speed), speed, "Speed must be 1 to 4."),
    };

    public static void Render(LightingSettings s, TimeSpan t, Span<Rgb> leds)
    {
        var n = leds.Length;
        if (n == 0) return;
        // Phase is computed only for animated effects, so a bad speed never breaks Solid or Off.
        double Phase()
        {
            var period = Period(s.Speed);
            var ph = (double)(t.Ticks % period.Ticks) / period.Ticks;
            return ph < 0 ? ph + 1 : ph;
        }
        var p = IsAnimated(s.Effect) ? Phase() : 0;
        var gain = s.BrightnessPercent / 100.0;

        for (var i = 0; i < n; i++)
        {
            var pos = (double)i / n;
            Rgb c;
            switch (s.Effect)
            {
                case Effect.Solid: c = Scale(s.Color, 1, gain); break;
                case Effect.Off: c = new Rgb(0, 0, 0); break;
                case Effect.Rainbow: c = Scale(Hue(360 * p), 1, gain); break;
                case Effect.Flow: c = Scale(Hue(360 * (p + pos)), 1, gain); break;
                case Effect.Wave: c = Scale(s.Color, 0.5 + 0.5 * Math.Sin(2 * Math.PI * (p + pos)), gain); break;
                case Effect.Breathing: c = Scale(s.Color, 0.5 - 0.5 * Math.Cos(2 * Math.PI * p), gain); break;
                case Effect.Blink: c = Scale(s.Color, p < 0.5 ? 1 : 0, gain); break;
                case Effect.Ripple: c = Scale(s.Color, Math.Max(0, 1 - 4 * Math.Abs(pos - p)), gain); break;
                default: throw new ArgumentOutOfRangeException(nameof(s), s.Effect, "Unknown effect.");
            }
            leds[i] = c;
        }
    }

    private static Rgb Scale(Rgb c, double factor, double gain) =>
        new(Ch(c.R, factor, gain), Ch(c.G, factor, gain), Ch(c.B, factor, gain));

    private static byte Ch(byte v, double factor, double gain)
    {
        var r = Math.Round(v * factor * gain, MidpointRounding.AwayFromZero);
        return (byte)Math.Clamp(r, 0, 255);
    }

    /// <summary>Hue in degrees (wraps mod 360) at full saturation and value.</summary>
    private static Rgb Hue(double degrees)
    {
        var h = degrees % 360;
        if (h < 0) h += 360;
        var sector = h / 60;
        var k = (int)Math.Floor(sector) % 6;
        var f = sector - Math.Floor(sector);
        var up = (byte)Math.Round(255 * f, MidpointRounding.AwayFromZero);
        var down = (byte)Math.Round(255 * (1 - f), MidpointRounding.AwayFromZero);
        return k switch
        {
            0 => new Rgb(255, up, 0),
            1 => new Rgb(down, 255, 0),
            2 => new Rgb(0, 255, up),
            3 => new Rgb(0, down, 255),
            4 => new Rgb(up, 0, 255),
            _ => new Rgb(255, 0, down),
        };
    }
}
