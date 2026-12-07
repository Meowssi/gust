using Gust.Core.Devices;
using Gust.Core.Ipc;
using Gust.Core.Lighting;

namespace Gust.Core.Tray;

/// <summary>
/// The colour a fan glows in the 3D view: the look <see cref="TrayLighting.LookOf"/> gives it (its own, else its group's, else
/// "All fans"), the same look the Fans list and the controllers show. This is the single place that maps a fan key to its colour.
/// </summary>
public static class CaseColours
{
    private const int Leds = 12;

    /// <summary>The fan's colour at time <paramref name="t"/> (the effect's phase). Black while its look is Off.</summary>
    public static Rgb OfFan(State state, string fanKey, TimeSpan t)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(fanKey);
        Span<Rgb> leds = stackalloc Rgb[Leds];
        EffectRenderer.Render(TrayLighting.LookOf(state, fanKey), t, leds);
        // Animated effects run round the ring: each fan reads a different LED so the case is not one flat colour.
        return leds[Stable(fanKey) % Leds];
    }

    /// <summary>The fan detail panel's lighting line: whose look the fan shows, and its effect.</summary>
    public static string LightingLine(State state, string fanKey)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(fanKey);
        var view = TrayLighting.View(state, LightTarget.Fan(fanKey));
        var from = view.Own ? "its own look" : "follows " + (view.Follows ?? TrayLighting.AllFansName);
        return $"Lighting: {from} ({view.Look.Effect})";
    }

    /// <summary>True when any lit fan shows an animated look, so the view must redraw colours every frame.</summary>
    public static bool AnyAnimated(State state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return TrayLighting.LitFans(state).Any(k => EffectRenderer.IsAnimated(TrayLighting.LookOf(state, k).Effect));
    }

    private static int Stable(string s)
    {
        var h = 17;
        foreach (var c in s) h = unchecked(h * 31 + c);
        return h & 0x7FFFFFFF;
    }
}
