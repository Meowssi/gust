using System.Text.Json.Serialization;
using Gust.Core.Control;
using Gust.Core.Fans;
using Gust.Core.Lighting;

namespace Gust.Core.Settings;

public sealed record GustSettings(
    [property: JsonRequired] int Version,
    [property: JsonRequired] List<GroupSettings> Groups,
    [property: JsonRequired] Dictionary<string, string> Assignments,
    [property: JsonRequired] List<string> HandedOver,
    [property: JsonRequired] LightingSettings Lighting,
    List<string>? AutoCloseApps = null,
    List<string>? Releasing = null,
    CaseSetup? Case = null,
    Dictionary<string, LightingSettings>? GroupLighting = null,
    Dictionary<string, LightingSettings>? FanLighting = null)
{
    public const string CaseId = "case", PumpId = "pump", GpuId = "gpu";

    public static GustSettings Default => new(
        2,
        [
            new GroupSettings(CaseId, "Case fans", GroupKind.Case, FanMode.Manual, 100,
                [new CurvePoint(50, 50), new CurvePoint(80, 100)], GroupInput.CpuGpuHotter),
            new GroupSettings(PumpId, "Pump", GroupKind.Pump, FanMode.Manual, 100,
                [new CurvePoint(50, 70), new CurvePoint(80, 100)], GroupInput.CpuGpuHotter),
            new GroupSettings(GpuId, "Graphics card", GroupKind.Gpu, FanMode.Manual, 100,
                [new CurvePoint(50, 40), new CurvePoint(80, 100)], GroupInput.Gpu),
        ],
        new Dictionary<string, string>(),
        [],
        LightingSettings.Default);

    /// <summary>The ids of the fan apps Gust closes on its own (the user's choice); empty when the field is absent.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> AutoClose => AutoCloseApps ?? [];

    /// <summary>
    /// The fans the user handed back that Gust has not yet given back to their hardware (persisted, so a restart finishes the job);
    /// empty when the field is absent. Gust still controls them: every fail-safe writes them 100% until the release succeeds.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<string> ReleasingKeys => Releasing ?? [];

    /// <summary>Groups with a look of their own (spec §2.7), by group id; empty when the field is absent.</summary>
    [JsonIgnore]
    public IReadOnlyDictionary<string, LightingSettings> GroupLooks => GroupLighting ?? [];

    /// <summary>Fans with a look of their own, by fan key; empty when the field is absent. Kept while the fan is not plugged in.</summary>
    [JsonIgnore]
    public IReadOnlyDictionary<string, LightingSettings> FanLooks => FanLighting ?? [];

    /// <summary>The group with this id; throws KeyNotFoundException when there is none.</summary>
    public GroupSettings Group(string id) =>
        Groups.FirstOrDefault(g => g.Id == id) ?? throw new KeyNotFoundException($"no group {id}");
}
