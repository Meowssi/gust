using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gust.Core.Cases;

/// <param name="Face">"front", "top", "bottom", "side" or "rear".</param>
public sealed record DesignRadiator(string Face, int LengthMm, int FanSizeMm);

public sealed record DesignGpu(int LengthMm, int HeightMm, int ThicknessMm, int Fans);

/// <summary>
/// One fan position, in millimetres: <paramref name="X"/> from the glass side towards the motherboard side, <paramref name="Y"/>
/// from the floor up, <paramref name="Z"/> from the rear towards the front.
/// </summary>
public sealed record DesignMount(string Face, int SizeMm, int X, int Y, int Z);

/// <summary>
/// A described PC (AI case spec): what the AI build asks Claude for, what the service stores, and what the 3D view draws. It is
/// data only. Every value in a stored or sent design is inside <see cref="CaseDesignRules"/>' ranges.
/// </summary>
public sealed record CaseDesign(
    string CaseName,
    int WidthMm,
    int HeightMm,
    int DepthMm,
    bool DualChamber,
    int RearChamberWidthMm,
    List<string> Glass,
    bool PsuShroud,
    string Motherboard,
    string Cooler,
    DesignRadiator? Radiator,
    DesignGpu? Gpu,
    int RamSticks,
    List<DesignMount> Mounts);

/// <summary>
/// The one set of limits for a <see cref="CaseDesign"/>. <see cref="Normalize"/> clamps a reply into them (or rejects it);
/// <see cref="Validate"/> accepts only a design Normalize would leave exactly as it is, so the pipe and the settings file hold the
/// same rules without a second copy of them.
/// </summary>
public static class CaseDesignRules
{
    public const int MaxMounts = 24, MaxJsonBytes = 32 * 1024, MaxName = 80;
    public const int MinWidth = 150, MaxWidth = 400, MinHeight = 200, MaxHeight = 750, MinDepth = 200, MaxDepth = 750;
    public const int MinChamber = 60, MaxChamber = 180, MinMainChamber = 140;
    /// <summary>How far a fan's middle sits from its wall: plain, and with a radiator between it and the wall.</summary>
    public const int FanInset = 18, RadiatorFanInset = 46;

    public static readonly IReadOnlyList<string> Faces = ["front", "top", "bottom", "side", "rear"];
    public static readonly IReadOnlyList<string> GlassPanels = ["left", "front", "top"];
    public static readonly IReadOnlyList<string> Boards = ["eatx", "atx", "matx", "itx"];
    public static readonly IReadOnlyList<string> Coolers = ["aio", "air", "none"];
    public static readonly IReadOnlyList<int> FanSizes = [80, 92, 120, 140, 200];
    public static readonly IReadOnlyList<int> RadiatorLengths = [120, 140, 240, 280, 360, 420];

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        MaxDepth = 8,
    };

    /// <summary>
    /// Reads a JSON reply. Rejects anything that is not the fixed shape; clamps what is out of range, saying so in
    /// <paramref name="notes"/>. Never throws.
    /// </summary>
    public static CaseDesign? Parse(string? json, out IReadOnlyList<string> notes, out string? error)
    {
        notes = [];
        error = null;
        if (string.IsNullOrWhiteSpace(json)) { error = "the reply was empty"; return null; }
        if (Encoding.UTF8.GetByteCount(json) > MaxJsonBytes) { error = "the reply was too large"; return null; }
        CaseDesign? raw;
        try { raw = JsonSerializer.Deserialize<CaseDesign>(json, Options); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            error = "the reply was not in the expected shape";
            return null;
        }
        if (raw is null) { error = "the reply was empty"; return null; }
        return Normalize(raw, out notes, out error);
    }

    public static string Serialize(CaseDesign design) => JsonSerializer.Serialize(design, Options);

    /// <summary>Null when valid; otherwise why not. A valid design is one <see cref="Normalize"/> does not change.</summary>
    public static string? Validate(CaseDesign? design)
    {
        if (design is null) return "case model missing";
        if (Normalize(design, out _, out var error) is not { } clean) return "case model: " + error;
        return Serialize(clean) == Serialize(design) ? null : "case model: a value is out of range";
    }

    /// <summary>
    /// The design clamped into the limits, or null with <paramref name="error"/> when it cannot be used (a required part missing, an
    /// unknown word, no fan positions or too many).
    /// </summary>
    public static CaseDesign? Normalize(CaseDesign d, out IReadOnlyList<string> notes, out string? error)
    {
        var said = new List<string>();
        notes = said;
        error = null;
        if (d is null) { error = "no model"; return null; }
        if (d.Glass is null || d.Mounts is null || d.CaseName is null || d.Motherboard is null || d.Cooler is null) { error = "a part of the model is missing"; return null; }
        if (d.Mounts.Count == 0) { error = "the model has no fan positions"; return null; }
        if (d.Mounts.Count > MaxMounts) { error = $"the model has {d.Mounts.Count} fan positions, at most {MaxMounts}"; return null; }
        if (d.Glass.Count > 8 || d.Glass.Any(g => g is null || !GlassPanels.Contains(g))) { error = "unknown glass panel"; return null; }
        if (!Boards.Contains(d.Motherboard)) { error = "unknown motherboard size"; return null; }
        if (!Coolers.Contains(d.Cooler)) { error = "unknown cooler type"; return null; }
        if (d.Mounts.Any(m => m is null || m.Face is null || !Faces.Contains(m.Face))) { error = "a fan position is on an unknown face"; return null; }
        if (d.Radiator is { } r0 && (r0.Face is null || !Faces.Contains(r0.Face))) { error = "the radiator is on an unknown face"; return null; }

        var sizeClamped = false;
        int Clamp(int v, int lo, int hi)
        {
            var c = Math.Clamp(v, lo, hi);
            if (c != v) sizeClamped = true;
            return c;
        }

        var name = CleanText(d.CaseName, MaxName);
        if (name.Length == 0) name = "Your case";
        var width = Clamp(d.WidthMm, MinWidth, MaxWidth);
        var height = Clamp(d.HeightMm, MinHeight, MaxHeight);
        var depth = Clamp(d.DepthMm, MinDepth, MaxDepth);
        var dual = d.DualChamber && width - MinMainChamber >= MinChamber;
        var chamber = dual ? Clamp(d.RearChamberWidthMm, MinChamber, Math.Min(MaxChamber, width - MinMainChamber)) : 0;
        var main = width - chamber;
        var glass = GlassPanels.Where(d.Glass.Contains).ToList();
        var gpu = d.Gpu is { } g ? new DesignGpu(Clamp(g.LengthMm, 100, 400), Clamp(g.HeightMm, 60, 180), Clamp(g.ThicknessMm, 20, 90), Clamp(g.Fans, 0, 3)) : null;
        var ram = Clamp(d.RamSticks, 0, 8);

        DesignRadiator? radiator = null;
        if (d.Radiator is { } r)
        {
            var length = Nearest(RadiatorLengths, r.LengthMm);
            // A radiator's length says its fan size: 140, 280 and 420 take 140 mm fans, the rest 120 mm.
            var fanSize = length % 140 == 0 ? 140 : 120;
            if (length != r.LengthMm || fanSize != r.FanSizeMm) said.Add($"Radiator set to {length} mm with {fanSize} mm fans.");
            radiator = new DesignRadiator(r.Face, length, fanSize);
        }

        // Sizes first, then the in-plane position, kept inside the case. The face alone decides the distance from the wall.
        var moved = 0;
        var resized = 0;
        var mounts = new List<DesignMount>();
        foreach (var m in d.Mounts)
        {
            var size = Nearest(FanSizes, m.SizeMm);
            if (size != m.SizeMm) resized++;
            var half = size / 2;
            static int Inside(int v, int half, int length) => length < 2 * half ? length / 2 : Math.Clamp(v, half, length - half);
            var x = Inside(m.X, half, main);
            var y = Inside(m.Y, half, height);
            var z = Inside(m.Z, half, depth);
            var movedHere = m.Face switch
            {
                "side" => y != m.Y || z != m.Z,
                "top" or "bottom" => x != m.X || z != m.Z,
                _ => x != m.X || y != m.Y,
            };
            if (movedHere) moved++;
            mounts.Add(AtWall(new DesignMount(m.Face, size, x, y, z), FanInset, main, height, depth));
        }

        // A position lying on another one on the same face is dropped.
        var kept = new List<DesignMount>();
        foreach (var m in Ordered(mounts))
        {
            if (kept.Any(k => k.Face == m.Face && Overlaps(k, m))) continue;
            kept.Add(m);
        }
        var dropped = mounts.Count - kept.Count;

        if (radiator is not null && kept.All(m => m.Face != radiator.Face))
        {
            said.Add($"Radiator left out: no fan position on the {radiator.Face}.");
            radiator = null;
        }
        if (radiator is not null)
            foreach (var i in RadiatorIndexes(kept, radiator))
                kept[i] = AtWall(kept[i], RadiatorFanInset, main, height, depth);

        if (sizeClamped) said.Add("Some sizes were outside what Gust allows and were limited.");
        if (resized > 0) said.Add($"{resized} fan size(s) changed to a standard size.");
        if (moved > 0) said.Add($"{moved} fan position(s) moved inside the case.");
        if (dropped > 0) said.Add($"{dropped} fan position(s) left out: they overlapped another.");

        return new CaseDesign(name, width, height, depth, dual, chamber, glass, d.PsuShroud, d.Motherboard, d.Cooler, radiator, gpu, ram, kept);
    }

    /// <summary>The faces the radiator can sit on: its own, and every face with a position for each of its fans. None without one.</summary>
    public static IReadOnlyList<string> RadiatorFaces(CaseDesign d) => d.Radiator is not { } r ? []
        : [.. Faces.Where(f => f == r.Face || d.Mounts.Count(m => m.Face == f) >= r.LengthMm / r.FanSizeMm)];

    /// <summary>The design with its radiator on another of <see cref="RadiatorFaces"/>; null for any other face.</summary>
    public static CaseDesign? MoveRadiator(CaseDesign d, string face) =>
        d.Radiator is { } r && RadiatorFaces(d).Contains(face) ? Normalize(d with { Radiator = r with { Face = face } }, out _, out _) : null;

    /// <summary>The case the design describes, in the shape the rest of Gust uses for a case.</summary>
    public static CaseModel Model(CaseDesign d)
    {
        int Count(string face) => d.Mounts.Count(m => m.Face == face);
        return new CaseModel(CaseTemplates.DesignCaseId, d.CaseName, TemplateOf(d), d.WidthMm, d.HeightMm, d.DepthMm,
            Count("front"), Count("top"), Count("bottom"), Count("side"), Count("rear"), false, []);
    }

    public static string TemplateOf(CaseDesign d) =>
        d.DualChamber ? CaseTemplates.Dual : d.HeightMm < 360 ? CaseTemplates.SmallForm : CaseTemplates.Tower;

    /// <summary>
    /// The design's fan slots, ids and labels made here (never taken from the model): per face, <c>side-1</c> and so on, in the
    /// same order and direction as the built-in cases. Slots that carry the radiator are marked.
    /// </summary>
    public static IReadOnlyList<CaseSlot> Slots(CaseDesign d)
    {
        var ordered = Ordered(d.Mounts).ToList();
        var onRadiator = d.Radiator is { } r ? RadiatorIndexes(ordered, r).ToHashSet() : [];
        var totals = ordered.GroupBy(m => m.Face).ToDictionary(g => g.Key, g => g.Count());
        var seen = new Dictionary<string, int>();
        var list = new List<CaseSlot>(ordered.Count);
        for (var i = 0; i < ordered.Count; i++)
        {
            var m = ordered[i];
            var n = seen[m.Face] = seen.GetValueOrDefault(m.Face) + 1;
            var face = Enum.Parse<SlotFace>(m.Face, ignoreCase: true);
            var label = face == SlotFace.Rear && totals[m.Face] == 1 ? "Rear" : $"{face} {n}";
            var axis = face switch { SlotFace.Top or SlotFace.Bottom => 'y', SlotFace.Side => 'x', _ => 'z' };
            list.Add(new CaseSlot($"{m.Face}-{n}", face, label, (double)m.X / d.WidthMm - 0.5, (double)m.Y / d.HeightMm,
                (double)m.Z / d.DepthMm - 0.5, axis, m.SizeMm, onRadiator.Contains(i)));
        }
        return list;
    }

    private static IEnumerable<DesignMount> Ordered(IEnumerable<DesignMount> mounts) =>
        mounts.OrderBy(m => Faces.ToList().IndexOf(m.Face))
            .ThenBy(m => m.Face switch { "front" or "side" => m.Y, "rear" => -m.Y, _ => -m.Z })
            .ThenBy(m => m.Face == "side" ? -m.Z : m.X)
            .ThenBy(m => m.SizeMm);

    /// <summary>Which of the (ordered) mounts the radiator's fans take: those on its face, its own fan size first.</summary>
    private static List<int> RadiatorIndexes(IReadOnlyList<DesignMount> mounts, DesignRadiator r) =>
        [.. Enumerable.Range(0, mounts.Count)
            .Where(i => mounts[i].Face == r.Face)
            .OrderBy(i => mounts[i].SizeMm == r.FanSizeMm ? 0 : 1)
            .ThenBy(i => i)
            .Take(r.LengthMm / r.FanSizeMm)];

    private static DesignMount AtWall(DesignMount m, int inset, int main, int height, int depth) => m.Face switch
    {
        "front" => m with { Z = depth - inset },
        "rear" => m with { Z = inset },
        "top" => m with { Y = height - inset },
        "bottom" => m with { Y = inset },
        _ => m with { X = main - inset }, // side: the wall beside the motherboard
    };

    private static bool Overlaps(DesignMount a, DesignMount b)
    {
        double du, dv;
        switch (a.Face)
        {
            case "side": du = a.Y - b.Y; dv = a.Z - b.Z; break;
            case "top" or "bottom": du = a.X - b.X; dv = a.Z - b.Z; break;
            default: du = a.X - b.X; dv = a.Y - b.Y; break;
        }
        return Math.Sqrt(du * du + dv * dv) < 0.75 * Math.Min(a.SizeMm, b.SizeMm);
    }

    private static int Nearest(IReadOnlyList<int> allowed, int value) => allowed.MinBy(a => Math.Abs((long)a - value));

    /// <summary>Printable text only (no control or direction-changing characters, which could forge a log line), trimmed and cut.</summary>
    internal static string CleanText(string s, int max)
    {
        var sb = new StringBuilder();
        foreach (var rune in s.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse) continue;
            if (sb.Length + rune.Utf16SequenceLength > max) break;
            sb.Append(rune.ToString());
        }
        return sb.ToString().Trim();
    }
}
