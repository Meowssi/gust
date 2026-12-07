using Gust.Core.Ipc;
using Gust.Core.Settings;
using Gust.Core.Tray;

namespace Gust.Core.Cases;

/// <summary>The case itself, in millimetres. <paramref name="Chamber"/> is the width of a power chamber behind the board, or 0.</summary>
public sealed record SceneCase(int Width, int Height, int Depth, int Chamber, IReadOnlyList<string> Glass, bool PsuShroud);

/// <summary>A radiator: the face it is on and where its middle is (same axes as <see cref="DesignMount"/>).</summary>
/// <param name="Both">Fans on both sides, so the case wall behind it is cut away when looked at from there.</param>
public sealed record SceneRadiator(string Face, int Length, double X, double Y, double Z, bool Both = false);

public sealed record SceneGpu(int Length, int Height, int Thickness, int Fans);

/// <param name="Filled">A fan Gust detects sits here; an empty position is drawn as an outline.</param>
public sealed record SceneSlot(string Id, string Face, int Size, double X, double Y, double Z, bool Filled, bool Selected, bool Behind = false);

/// <summary>What the 3D view draws: the case, the parts in it and its fan positions. Sent to the page as JSON.</summary>
public sealed record CaseScene(string Background, SceneCase Case, string Board, int Ram, string Cooler, SceneRadiator? Radiator,
    SceneGpu? Gpu, IReadOnlyList<SceneSlot> Slots, bool CardSelected = false)
{
    public string Type => "scene";
}

public sealed record SceneFan(string Slot, string Color, int Rpm);

/// <summary>The part of the picture that changes while it is open: each placed fan's colour and speed.</summary>
/// <param name="Card">The speed of each graphics card fan Gust reads, in the list's order; they are part of the card, not in a slot.</param>
public sealed record SceneFans(IReadOnlyList<SceneFan> Fans, string Accent, IReadOnlyList<int> Card)
{
    public string Type => "fans";
}

/// <summary>Turns the user's case into what the page draws, so that the page decides nothing about the PC itself.</summary>
public static class CaseScenes
{
    /// <summary>From a fan's middle on the radiator's face to the radiator's middle, towards that wall.</summary>
    private const int RadiatorBehindFan = 26;
    /// <summary>What a click on the graphics card says, in place of a position's id.</summary>
    public const string CardId = "card";
    private const string Dark = "#000000";

    /// <param name="setup">The chosen case; null draws a plain tower.</param>
    /// <param name="detected">The keys of the fans Gust detects now. A position held by any other fan is drawn empty.</param>
    /// <param name="selected">The keys of the selected fans.</param>
    public static CaseScene Build(CaseSetup? setup, IReadOnlyCollection<string> detected, IReadOnlyCollection<string> selected, string background)
    {
        ArgumentNullException.ThrowIfNull(detected);
        ArgumentNullException.ThrowIfNull(selected);
        var chosen = setup ?? new CaseSetup(CaseTemplates.CustomCaseId, CaseTemplates.Tower, "", new Dictionary<string, string>());
        var design = chosen.CaseId == CaseTemplates.DesignCaseId && chosen.Design is { Mounts: not null } d ? d : null;
        var model = CaseSetupRules.Model(chosen);
        var dual = design?.DualChamber ?? model.Template == CaseTemplates.Dual;
        var small = model.Template == CaseTemplates.SmallForm;
        var chamber = design?.RearChamberWidthMm
            ?? (dual ? Math.Max(0, Math.Min(105, model.WidthMm - CaseDesignRules.MinMainChamber)) : 0);
        var box = new SceneCase(model.WidthMm, model.HeightMm, model.DepthMm, chamber,
            design?.Glass ?? (dual ? ["left", "front"] : ["left"]), design?.PsuShroud ?? (!dual && model.Bottom == 0));
        var radiatorFace = design is null ? chosen.Radiator : design.Radiator?.Face ?? "";

        var slots = CaseSetupRules.SlotsOf(chosen);
        var inCase = CaseSetupRules.FansBySlot(chosen);
        SceneSlot Scene(CaseSlot slot, string face, double x, double y, double z)
        {
            var fan = inCase.GetValueOrDefault(slot.Id) is { } key && detected.Contains(key) ? key : null;
            return new SceneSlot(slot.Id, face, slot.SizeMm, Round(x), Round(y), Round(z), fan is not null,
                fan is not null && selected.Contains(fan), slot.Behind);
        }
        var placed = slots.Where(s => !s.Behind).Select(slot =>
        {
            var face = slot.Face.ToString().ToLowerInvariant();
            var (x, y, z) = ((slot.X + 0.5) * box.Width, slot.Y * box.Height, (slot.Z + 0.5) * box.Depth);
            // A described case's positions already sit the right distance from their wall; a table case's lie on it.
            if (design is null) (x, y, z) = Inside(box, face, slot.SizeMm, face == radiatorFace, x, y, z);
            return (Slot: slot, Scene: Scene(slot, face, x, y, z));
        }).ToList();

        if (design is null) Together(box, radiatorFace, placed);
        // Fans on both sides: the radiator and its front fans move one fan thickness into the case, to leave room behind.
        if (chosen.BothSides)
            for (var i = 0; i < placed.Count; i++)
                if (placed[i].Slot.OnRadiator) placed[i] = (placed[i].Slot, Toward(placed[i].Scene, -RadiatorBehindFan));
        var onRadiator = placed.Where(p => p.Slot.OnRadiator).Select(p => p.Scene).ToList();
        SceneRadiator? radiator = null;
        if (radiatorFace.Length > 0 && onRadiator.Count > 0)
        {
            var length = design?.Radiator?.LengthMm ?? CaseDesignRules.RadiatorLengths.MinBy(l => Math.Abs(l - onRadiator.Count * 120));
            var middle = Toward(new SceneSlot("", radiatorFace, 0, onRadiator.Average(s => s.X), onRadiator.Average(s => s.Y),
                onRadiator.Average(s => s.Z), false, false), RadiatorBehindFan);
            radiator = new SceneRadiator(radiatorFace, length, middle.X, middle.Y, middle.Z, chosen.BothSides);
        }

        var all = placed.Select(p => p.Scene).ToList();
        // Each position behind the radiator mirrors the front one with the same number, on the radiator's far side.
        foreach (var slot in slots.Where(s => s.Behind))
        {
            var front = placed.First(p => p.Slot.Id == slot.Id.Replace("-b", "-", StringComparison.Ordinal)).Scene;
            var at = Toward(front, 2 * RadiatorBehindFan);
            all.Add(Scene(slot, front.Face, at.X, at.Y, at.Z));
        }

        var gpu = design is null ? new SceneGpu(small ? 240 : 285, 125, 45, 2)
            : design.Gpu is { } g ? new SceneGpu(g.LengthMm, g.HeightMm, g.ThicknessMm, g.Fans) : null;
        return new CaseScene(background, box, design?.Motherboard ?? (small ? "itx" : "atx"), design?.RamSticks ?? (small ? 2 : 4),
            design?.Cooler ?? (radiator is null ? "none" : "aio"), radiator, gpu, all, gpu is not null && selected.Any(CaseFans.OnCard));
    }

    /// <summary>The position moved <paramref name="mm"/> towards its own wall (negative: into the case).</summary>
    private static SceneSlot Toward(SceneSlot s, double mm) => s.Face switch
    {
        "side" => s with { X = Round(s.X + mm) },
        "front" => s with { Z = Round(s.Z + mm) },
        "rear" => s with { Z = Round(s.Z - mm) },
        "top" => s with { Y = Round(s.Y + mm) },
        _ => s with { Y = Round(s.Y - mm) },
    };

    /// <summary>
    /// Every placed and detected fan's colour (red when stalled, dark without lights) and speed. The other lit parts take the first lit fan's
    /// colour. With <paramref name="moving"/> false (Windows animations off) nothing spins.
    /// </summary>
    public static SceneFans Fans(State state, TimeSpan t, bool moving)
    {
        ArgumentNullException.ThrowIfNull(state);
        var bySlot = state.Case is { } c ? CaseSetupRules.FansBySlot(c) : [];
        var byKey = CaseFans.List(state).ToDictionary(f => f.Key, StringComparer.Ordinal);
        var list = new List<SceneFan>();
        var accent = Dark;
        foreach (var (slot, key) in bySlot.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!byKey.TryGetValue(key, out var fan)) continue; // not detected: nothing is drawn there
            var colour = Dark;
            if (fan.Stalled) colour = "#ff5e57";
            else if (fan.HasLights)
            {
                var rgb = CaseColours.OfFan(state, key, t);
                colour = $"#{rgb.R:x2}{rgb.G:x2}{rgb.B:x2}";
                if (accent == Dark) accent = colour;
            }
            list.Add(new SceneFan(slot, colour, moving && !fan.Stalled ? Math.Max(0, fan.Rpm ?? 0) : 0));
        }
        var card = byKey.Values.Where(f => CaseFans.OnCard(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => moving && !f.Stalled ? Math.Max(0, f.Rpm ?? 0) : 0).ToList();
        return new SceneFans(list, accent, card);
    }

    /// <summary>A table case's positions are spread along their wall; the ones a radiator carries sit side by side.</summary>
    private static void Together(SceneCase box, string face, List<(CaseSlot Slot, SceneSlot Scene)> placed)
    {
        var on = Enumerable.Range(0, placed.Count).Where(i => placed[i].Scene.Face == face).ToList();
        if (on.Count < 2) return;
        var list = on.Select(i => placed[i].Scene).ToList();
        // The line they stand on is the direction they differ in most.
        double Spread(Func<SceneSlot, double> of) => list.Max(of) - list.Min(of);
        var (ys, zs) = (Spread(s => s.Y), Spread(s => s.Z));
        var vertical = ys >= zs;
        Func<SceneSlot, double> along = vertical ? s => s.Y : s => s.Z;
        var length = vertical ? box.Height : box.Depth;
        var step = list[0].Size + 2.0;
        var half = (step * (list.Count - 1) + list[0].Size) / 2;
        var middle = length < 2 * half ? length / 2.0 : Math.Clamp(list.Average(along), half, length - half);
        var rank = on.OrderBy(i => along(placed[i].Scene)).ToList();
        for (var n = 0; n < rank.Count; n++)
        {
            var (slot, scene) = placed[rank[n]];
            var at = Round(middle + (n - (rank.Count - 1) / 2.0) * step);
            placed[rank[n]] = (slot, vertical ? scene with { Y = at } : scene with { Z = at });
        }
    }

    private static double Round(double v) => Math.Round(v, 1);

    private static (double X, double Y, double Z) Inside(SceneCase box, string face, int size, bool radiator, double x, double y, double z)
    {
        var main = box.Width - box.Chamber;
        var inset = radiator ? CaseDesignRules.RadiatorFanInset : CaseDesignRules.FanInset;
        double half = size / 2.0;
        static double Keep(double v, double half, double length) => length < 2 * half ? length / 2 : Math.Clamp(v, half, length - half);
        (x, y, z) = (Keep(x, half, main), Keep(y, half, box.Height), Keep(z, half, box.Depth));
        return face switch
        {
            "front" => (x, y, box.Depth - inset),
            "rear" => (x, y, inset),
            "top" => (x, box.Height - inset, z),
            "bottom" => (x, inset, z),
            _ => (main - inset, y, z),
        };
    }
}
