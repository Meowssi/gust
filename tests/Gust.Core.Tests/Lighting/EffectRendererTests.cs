using Gust.Core.Devices;
using Gust.Core.Lighting;

namespace Gust.Core.Tests.Lighting;

public class EffectRendererTests
{
    private static readonly Rgb Red = new(255, 0, 0);

    private static Rgb[] Render(Effect e, TimeSpan t, int leds = 4, int brightness = 100, int speed = 1)
    {
        var buf = new Rgb[leds];
        EffectRenderer.Render(new LightingSettings(e, Red, brightness, speed), t, buf);
        return buf;
    }

    [Fact]
    public void Solid_AllLedsColour() =>
        Assert.All(Render(Effect.Solid, TimeSpan.FromSeconds(3)), c => Assert.Equal(Red, c));

    [Fact]
    public void Off_AllBlack() =>
        Assert.All(Render(Effect.Off, TimeSpan.FromSeconds(3)), c => Assert.Equal(new Rgb(0, 0, 0), c));

    [Fact]
    public void Brightness50_HalvesChannels()
    {
        var leds = Render(Effect.Solid, TimeSpan.Zero, brightness: 50);
        Assert.All(leds, c => Assert.Equal(new Rgb(128, 0, 0), c));
        // 255 * 30% = 76.5 pins round-half-away-from-zero (banker's rounding gives 76).
        Assert.All(Render(Effect.Solid, TimeSpan.Zero, brightness: 30), c => Assert.Equal(new Rgb(77, 0, 0), c));
        // Brightness also applies to an animated effect: Flow LED 1 at t=0 is hue 90 = (128,255,0).
        Assert.Equal(new Rgb(64, 128, 0), Render(Effect.Flow, TimeSpan.Zero, brightness: 50)[1]);
    }

    [Fact]
    public void Breathing_DarkAtStart_FullAtHalfPeriod_AndWaveRippleValues()
    {
        Assert.All(Render(Effect.Breathing, TimeSpan.Zero), c => Assert.Equal(new Rgb(0, 0, 0), c));
        Assert.All(Render(Effect.Breathing, TimeSpan.FromSeconds(4)), c => Assert.Equal(Red, c));

        // Wave, speed 2 (4 s), t = 1 s -> p = 0.25: LED 0 sin(pi/2) = 1 -> full; LED 2 sin(3pi/2) = -1 -> dark.
        var wave = Render(Effect.Wave, TimeSpan.FromSeconds(1), speed: 2);
        Assert.Equal(new Rgb(255, 0, 0), wave[0]);
        Assert.Equal(new Rgb(0, 0, 0), wave[2]);
        // t = 0.5 s -> p = 0.125: LED 0 factor 0.5 + 0.5 sin(pi/4) = 0.8536 -> 218.
        Assert.Equal(new Rgb(218, 0, 0), Render(Effect.Wave, TimeSpan.FromSeconds(0.5), speed: 2)[0]);

        // Ripple, speed 1 (8 s), t = 2 s -> p = 0.25: LED 1 sits on the crest, LED 0 and 3 are out of reach.
        var crest = Render(Effect.Ripple, TimeSpan.FromSeconds(2));
        Assert.Equal(new Rgb(255, 0, 0), crest[1]);
        Assert.Equal(new Rgb(0, 0, 0), crest[0]);
        Assert.Equal(new Rgb(0, 0, 0), crest[3]);
        // t = 1 s -> p = 0.125: LEDs 0 and 1 are 0.125 away -> factor 0.5 -> 127.5 -> 128.
        var half = Render(Effect.Ripple, TimeSpan.FromSeconds(1));
        Assert.Equal(new Rgb(128, 0, 0), half[0]);
        Assert.Equal(new Rgb(128, 0, 0), half[1]);
    }

    [Fact]
    public void Blink_OnThenOff()
    {
        Assert.All(Render(Effect.Blink, TimeSpan.FromSeconds(1)), c => Assert.Equal(Red, c));
        Assert.All(Render(Effect.Blink, TimeSpan.FromSeconds(5)), c => Assert.Equal(new Rgb(0, 0, 0), c));
    }

    [Fact]
    public void Rainbow_SameHueAllLeds()
    {
        var leds = Render(Effect.Rainbow, TimeSpan.FromSeconds(2));
        Assert.All(leds, c => Assert.Equal(leds[0], c));
        Assert.Equal(new Rgb(128, 255, 0), leds[0]); // hue 90 degrees
    }

    [Fact]
    public void Flow_DifferentHuesAcrossLeds()
    {
        var leds = Render(Effect.Flow, TimeSpan.Zero);
        Assert.Equal(4, leds.Distinct().Count());
        Assert.Equal(Red, leds[0]);
        Assert.Equal(new Rgb(128, 255, 0), leds[1]); // hue 90
        Assert.Equal(new Rgb(0, 255, 255), leds[2]); // hue 180
        Assert.Equal(new Rgb(128, 0, 255), leds[3]); // hue 270
    }

    [Fact]
    public void Render_IsDeterministic()
    {
        var a = Render(Effect.Ripple, TimeSpan.FromSeconds(1.3), speed: 2);
        var b = Render(Effect.Ripple, TimeSpan.FromSeconds(1.3), speed: 2);
        Assert.Equal(a, b);

        Assert.Equal(TimeSpan.FromSeconds(8), EffectRenderer.Period(1));
        Assert.Equal(TimeSpan.FromSeconds(4), EffectRenderer.Period(2));
        Assert.Equal(TimeSpan.FromSeconds(2), EffectRenderer.Period(3));
        Assert.Equal(TimeSpan.FromSeconds(1), EffectRenderer.Period(4));
        Assert.Throws<ArgumentOutOfRangeException>(() => EffectRenderer.Period(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => EffectRenderer.Period(5));
        Assert.Throws<ArgumentOutOfRangeException>(() => Render(Effect.Rainbow, TimeSpan.Zero, speed: 5));
        // A bad speed does not affect effects that never animate.
        Assert.All(Render(Effect.Solid, TimeSpan.Zero, speed: 0), c => Assert.Equal(Red, c));
        Assert.All(Render(Effect.Off, TimeSpan.Zero, speed: 9), c => Assert.Equal(new Rgb(0, 0, 0), c));
        // Blink at 1 s is on at speed 2 (p 0.25), off at speed 3 (p 0.5); at 0.5 s it is off at speed 4 (p 0.5).
        Assert.Equal(Red, Render(Effect.Blink, TimeSpan.FromSeconds(1), speed: 2)[0]);
        Assert.Equal(new Rgb(0, 0, 0), Render(Effect.Blink, TimeSpan.FromSeconds(1), speed: 3)[0]);
        Assert.Equal(new Rgb(0, 0, 0), Render(Effect.Blink, TimeSpan.FromSeconds(0.5), speed: 4)[0]);
    }

    [Fact]
    public void IsAnimated_FalseOnlyForSolidAndOff()
    {
        Effect[] animated = [Effect.Rainbow, Effect.Flow, Effect.Wave, Effect.Breathing, Effect.Blink, Effect.Ripple];
        Effect[] still = [Effect.Solid, Effect.Off];
        Assert.All(animated, e => Assert.True(EffectRenderer.IsAnimated(e)));
        Assert.All(still, e => Assert.False(EffectRenderer.IsAnimated(e)));
        Assert.Equal(Enum.GetValues<Effect>().Length, animated.Length + still.Length);
    }
}
