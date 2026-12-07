namespace Gust.Core.Cases;

public enum SlotFace { Front, Top, Bottom, Side, Rear }

/// <summary>
/// One named fan position in a case. Coordinates are fractions of the case box: <c>X</c> -0.5 (left) to 0.5 (right) seen from the
/// front, <c>Y</c> 0 (floor) to 1 (roof), <c>Z</c> -0.5 (rear) to 0.5 (front). <paramref name="Axis"/> is the way the fan blows
/// ('x', 'y' or 'z'), so the view can turn its ring to face along it. <paramref name="OnRadiator"/> marks a described case's
/// radiator fan positions. <paramref name="Behind"/> marks a position on the far side of the radiator (fans on both sides).
/// </summary>
public sealed record CaseSlot(string Id, SlotFace Face, string Label, double X, double Y, double Z, char Axis, int SizeMm, bool OnRadiator = false,
    bool Behind = false);

/// <summary>A case shape. Three of these exist; every case in the table uses one (spec §10).</summary>
public sealed record CaseTemplate(string Id, string Name, string Summary, int Front, int Top, int Bottom, int Side, int Rear);

/// <summary>A case in the built-in table: a template, its box size in millimetres and its own slot counts.</summary>
/// <param name="Exact">The slot counts are from the maker's spec; false means approximate.</param>
public sealed record CaseModel(string Id, string Name, string Template, int WidthMm, int HeightMm, int DepthMm,
    int Front, int Top, int Bottom, int Side, int Rear, bool Exact, IReadOnlyList<string> Aliases)
{
    /// <summary>The faces a radiator can mount on: every face that has fan slots.</summary>
    public IReadOnlyList<string> RadiatorFaces => CaseLayout.Faces(this);
}

public static class CaseTemplates
{
    public const string Tower = "tower", Dual = "dual", SmallForm = "sff";
    public const string CustomCaseId = "custom";
    /// <summary>The case is the one described by <see cref="Settings.CaseSetup.Design"/> (the AI build).</summary>
    public const string DesignCaseId = "ai";

    public static IReadOnlyList<CaseTemplate> All { get; } =
    [
        new(Tower, "Standard tower", "Front intake, top and rear exhaust", Front: 3, Top: 2, Bottom: 0, Side: 0, Rear: 1),
        new(Dual, "Dual chamber", "Fans on the side, bottom and top, like the O11 Vision", Front: 0, Top: 3, Bottom: 3, Side: 3, Rear: 1),
        new(SmallForm, "Small form factor", "A compact box with fans on the top and side", Front: 0, Top: 2, Bottom: 0, Side: 2, Rear: 0),
    ];

    public static CaseTemplate? Find(string? id) => All.FirstOrDefault(t => t.Id == id);

    /// <summary>The template's own shape: its default size and slot counts, as a case that is not in the table.</summary>
    public static CaseModel Generic(string templateId)
    {
        var t = Find(templateId) ?? All[0];
        var (w, h, d) = t.Id switch { Dual => (285, 470, 465), SmallForm => (200, 300, 400), _ => (230, 480, 450) };
        return new CaseModel(CustomCaseId, t.Name, t.Id, w, h, d, t.Front, t.Top, t.Bottom, t.Side, t.Rear, true, []);
    }
}

public static class CaseLayout
{
    /// <summary>Every slot of a case, in the order front, top, bottom, side, rear (ids like <c>top-2</c>, <c>rear-1</c>).</summary>
    public static IReadOnlyList<CaseSlot> Slots(CaseModel c)
    {
        ArgumentNullException.ThrowIfNull(c);
        var list = new List<CaseSlot>();
        var dual = c.Template == CaseTemplates.Dual;
        var sff = c.Template == CaseTemplates.SmallForm;
        double Spread(int i, int n, double lo, double hi) => n == 1 ? (lo + hi) / 2 : lo + (hi - lo) * i / (n - 1);
        for (var i = 0; i < Math.Clamp(c.Front, 0, 4); i++)
            list.Add(new($"front-{i + 1}", SlotFace.Front, $"Front {i + 1}", dual ? 0.1 : 0, Spread(i, c.Front, 0.2, 0.85), 0.5, 'z', 120));
        var topX = dual ? 0.18 : 0;
        for (var i = 0; i < Math.Clamp(c.Top, 0, 4); i++)
            list.Add(new($"top-{i + 1}", SlotFace.Top, $"Top {i + 1}", topX, 1, Spread(i, c.Top, 0.3, -0.25), 'y', 120));
        for (var i = 0; i < Math.Clamp(c.Bottom, 0, 4); i++)
            list.Add(new($"bottom-{i + 1}", SlotFace.Bottom, $"Bottom {i + 1}", dual ? 0.18 : 0, 0, Spread(i, c.Bottom, 0.3, -0.25), 'y', 120));
        // Side fans stand in a column on the right-hand panel (dual chamber: beside the motherboard, as the O11 side mount).
        for (var i = 0; i < Math.Clamp(c.Side, 0, 4); i++)
            list.Add(new($"side-{i + 1}", SlotFace.Side, $"Side {i + 1}", sff ? 0.5 : 0.42, Spread(i, c.Side, 0.2, 0.85), dual ? 0.28 : 0.1, 'x', 120));
        for (var i = 0; i < Math.Clamp(c.Rear, 0, 2); i++)
            list.Add(new($"rear-{i + 1}", SlotFace.Rear, c.Rear == 1 ? "Rear" : $"Rear {i + 1}", 0, Spread(i, c.Rear, 0.8, 0.55), -0.5, 'z', 120));
        return list;
    }

    /// <summary>The faces with at least one slot: where a radiator can sit ("front", "top", "bottom", "side", "rear").</summary>
    public static IReadOnlyList<string> Faces(CaseModel c) =>
        [.. Slots(c).Select(s => s.Face).Distinct().Select(f => f.ToString().ToLowerInvariant())];
}
