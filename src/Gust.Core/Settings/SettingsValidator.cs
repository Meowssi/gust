using Gust.Core.Control;
using Gust.Core.Fans;
using Gust.Core.Lighting;

namespace Gust.Core.Settings;

/// <summary>Each method returns null when the value is valid, or a short English reason.</summary>
public static class SettingsValidator
{
    public static string? Validate(GustSettings s)
    {
        if (s is null) return "settings missing";
        if (s.Version != 2) return $"unsupported version {s.Version}";
        if (s.Groups is null) return "groups missing";
        if (s.Groups.Count is < 3 or > 16) return $"{s.Groups.Count} groups, needs 3-16";
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in s.Groups)
        {
            if (g is null) return "group missing";
            var r = ValidateGroupId(g.Id);
            if (r != null) return r;
            if (!ids.Add(g.Id)) return $"duplicate group id {g.Id}";
            if (g.Name is null || g.Name.Length is < 1 or > 40) return $"group {g.Id}: name must be 1-40 characters";
            if (!Enum.IsDefined(g.Kind)) return $"group {g.Id}: unknown kind";
            if (!Enum.IsDefined(g.Mode)) return $"group {g.Id}: unknown fan mode";
            if (!Enum.IsDefined(g.Input) || g.Input is not (GroupInput.Cpu or GroupInput.Gpu or GroupInput.CpuGpuHotter))
                return $"group {g.Id}: unknown input";
            var floor = FanFloors.For(g.Kind);
            r = ValidateSpeed(g.ManualSpeed, floor);
            if (r != null) return $"group {g.Id}: {r}";
            if (g.Curve is null) return $"group {g.Id}: curve missing";
            r = ValidateCurve(g.Curve, floor);
            if (r != null) return $"group {g.Id}: {r}";
        }
        foreach (var (id, kind) in new[] { (GustSettings.CaseId, GroupKind.Case), (GustSettings.PumpId, GroupKind.Pump), (GustSettings.GpuId, GroupKind.Gpu) })
        {
            var g = s.Groups.FirstOrDefault(x => x.Id == id);
            if (g is null) return $"missing built-in group {id}";
            if (g.Kind != kind) return $"group {id}: built-in group must be kind {kind}";
        }
        if (s.Assignments is null) return "assignments missing";
        if (s.Assignments.Count > 256) return $"{s.Assignments.Count} assignments, at most 256";
        foreach (var (key, group) in s.Assignments)
        {
            if (!FanKey.TryParse(key, out _)) return $"assignment key '{key}' is not a fan key";
            if (group is null || !ids.Contains(group)) return $"assignment for {key} names unknown group {group}";
        }
        if (s.HandedOver is null) return "handed-over list missing";
        if (s.HandedOver.Count > 256) return $"{s.HandedOver.Count} handed-over fans, at most 256";
        foreach (var key in s.HandedOver)
            if (!FanKey.TryParse(key, out _)) return $"handed-over key '{key}' is not a fan key";
        if (s.Releasing is { } releasing)
        {
            if (releasing.Count > 256) return $"{releasing.Count} fans being given back, at most 256";
            foreach (var key in releasing)
                if (!FanKey.TryParse(key, out _)) return $"releasing key '{key}' is not a fan key";
            var handedOver = new HashSet<string>(s.HandedOver, StringComparer.Ordinal);
            if (releasing.FirstOrDefault(handedOver.Contains) is { } both) return $"fan {both} is both handed over and being given back";
        }
        if (s.Lighting is null) return "lighting missing";
        var lighting = ValidateLighting(s.Lighting);
        if (lighting is not null) return lighting;
        if (s.AutoCloseApps is { } apps)
        {
            if (apps.Count > 32) return $"{apps.Count} auto-close apps, at most 32";
            foreach (var id in apps)
                if (KnownFanApps.Find(id) is null) return $"auto-close app '{id}' is not a known fan app";
        }
        if (s.Case is { } placement)
        {
            var bad = CaseSetupRules.Validate(placement);
            if (bad is not null) return bad;
        }
        if (s.GroupLighting is { } groupLooks)
        {
            if (groupLooks.Count > MaxLooks) return $"{groupLooks.Count} group looks, at most {MaxLooks}";
            foreach (var (id, look) in groupLooks)
            {
                if (!ids.Contains(id)) return $"look for unknown group {id}";
                if ((look is null ? "missing" : ValidateLighting(look)) is { } bad) return $"group {id} look: {bad}";
            }
        }
        if (s.FanLighting is { } fanLooks)
        {
            if (fanLooks.Count > MaxLooks) return $"{fanLooks.Count} fan looks, at most {MaxLooks}";
            foreach (var (key, look) in fanLooks)
            {
                if (!FanKey.TryParse(key, out _)) return $"fan look key '{key}' is not a fan key";
                if ((look is null ? "missing" : ValidateLighting(look)) is { } bad) return $"fan {key} look: {bad}";
            }
        }
        return null;
    }

    /// <summary>
    /// At most this many group looks, and this many fan looks: the state carries every look, and at this cap (with the longest keys)
    /// it stays far under <see cref="Ipc.MessageCodec.MaxLineBytes"/>.
    /// </summary>
    public const int MaxLooks = 64;

    /// <summary>
    /// Load-time repairs that must never cost the whole file (run before <see cref="Validate"/>): an auto-close id Gust does not know
    /// (an app dropped from the list, or a typo) is dropped, and a fan in both the handed-over and the releasing list is treated as
    /// handed over (dropped from releasing). Returns the settings unchanged when there is nothing to repair; <paramref name="notes"/>
    /// says what was repaired, one plain-English line, or null.
    /// </summary>
    public static GustSettings Sanitize(GustSettings s, out string? notes)
    {
        notes = null;
        if (s is null) return s!;
        var lines = new List<string>();
        if (s.AutoCloseApps is { } apps && apps.Any(id => id is null || KnownFanApps.Find(id) is null))
        {
            var unknown = apps.Where(id => id is null || KnownFanApps.Find(id) is null).Select(id => id ?? "(none)").ToList();
            lines.Add($"dropped unknown auto-close apps {string.Join(", ", unknown)}");
            s = s with { AutoCloseApps = [.. apps.Where(id => id is not null && KnownFanApps.Find(id) is not null)] };
        }
        if (s.GroupLighting is { } groupLooks && s.Groups is { } groups && groupLooks.Keys.Any(id => groups.All(g => g?.Id != id)))
        {
            var unknown = groupLooks.Keys.Where(id => groups.All(g => g?.Id != id)).ToList();
            lines.Add($"dropped looks for unknown groups {string.Join(", ", unknown)}");
            s = s with { GroupLighting = groupLooks.Where(kv => !unknown.Contains(kv.Key)).ToDictionary(StringComparer.Ordinal) };
        }
        if (s.Releasing is { } releasing && s.HandedOver is { } handedOver)
        {
            var set = new HashSet<string>(handedOver.Where(k => k is not null), StringComparer.Ordinal);
            var both = releasing.Where(k => k is not null && set.Contains(k)).ToList();
            if (both.Count > 0)
            {
                lines.Add($"fan {string.Join(", ", both)} was both handed over and being given back; kept as handed over");
                s = s with { Releasing = [.. releasing.Where(k => k is null || !set.Contains(k))] };
            }
        }
        if (s.Case is { } placement)
        {
            var repaired = CaseSetupRules.Sanitize(placement, out var caseNotes);
            if (caseNotes is not null) lines.Add(caseNotes);
            s = s with { Case = repaired }; // always: a null radiator or slot list is repaired without a note
        }
        if (lines.Count > 0) notes = "Settings: " + string.Join("; ", lines);
        return s;
    }

    public static string? ValidateGroupId(string id)
    {
        if (id is null || id.Length is < 1 or > 40) return "group id must be 1-40 characters";
        foreach (var c in id)
            if (!(c is >= 'a' and <= 'z' || c is >= '0' and <= '9' || c == '-')) return $"group id '{id}' may only use a-z, 0-9 and -";
        return null;
    }

    public static string? ValidateV1(GustSettingsV1 s)
    {
        if (s is null) return "settings missing";
        if (s.Version != 1) return $"unsupported version {s.Version}";
        if (!Enum.IsDefined(s.Mode)) return "unknown fan mode";
        var r = ValidateSpeed(s.AllManualSpeed);
        if (r != null) return "all-manual speed: " + r;
        if (s.ControllerManualSpeeds is null) return "controller speeds missing";
        foreach (var (key, speed) in s.ControllerManualSpeeds)
        {
            r = ValidateKey(key);
            if (r != null) return "controller key: " + r;
            r = ValidateSpeed(speed);
            if (r != null) return $"controller speed for '{key}': {r}";
        }
        if (s.Curve is null) return "curve missing";
        r = ValidateCurve(s.Curve);
        if (r != null) return r;
        if (s.Lighting is null) return "lighting missing";
        return ValidateLighting(s.Lighting);
    }

    public static string? ValidateSpeed(int p, int floor = 30) =>
        p < floor || p > 100 ? $"speed {p} is outside {floor}-100" : null;

    public static string? ValidateCurve(IReadOnlyList<CurvePoint> pts, int floor = 30)
    {
        if (pts is null) return "curve missing";
        if (pts.Count is < 2 or > 8) return $"curve has {pts.Count} points, needs 2-8";
        foreach (var p in pts)
        {
            if (p.TempC is < 0 or > 110) return $"curve temperature {p.TempC} is outside 0-110";
            var r = ValidateSpeed(p.SpeedPercent, floor);
            if (r != null) return "curve " + r;
        }
        var sorted = pts.Select(p => p.TempC).OrderBy(t => t).ToArray();
        for (var i = 1; i < sorted.Length; i++)
            if (sorted[i] <= sorted[i - 1]) return "curve temperatures must be strictly increasing";
        return null;
    }

    public static string? ValidateLighting(LightingSettings l)
    {
        if (l is null) return "lighting missing";
        if (!Enum.IsDefined(l.Effect)) return "unknown lighting effect";
        if (l.BrightnessPercent is < 0 or > 100) return $"brightness {l.BrightnessPercent} is outside 0-100";
        if (l.Speed is < 1 or > 4) return $"lighting speed {l.Speed} is outside 1-4";
        return null;
    }

    public static string? ValidateKey(string key) =>
        key is null || key.Length is < 1 or > 200 ? "key must be 1-200 characters" : null;
}
