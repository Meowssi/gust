using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Fans;
using Gust.Core.Lighting;
using Gust.Core.Sensors;
using Gust.Core.Settings;

namespace Gust.Core.Ipc;

// Pipe messages: newline-delimited JSON, one object per line, camelCase, each with "type" (added by
// MessageCodec) and "v" (protocol version). Every field is required. Encode and decode only through
// MessageCodec.

// ---- Frozen: these fields are never renamed or removed, so any tray can judge any service. ----

/// <summary>
/// Ages are whole milliseconds, never "never" (they count from the moment counting started).
/// <paramref name="Controllers"/> lists USB-controller devices only (the tray rescues only those). The frozen fields come first and
/// never change; <paramref name="Sources"/> is appended after them and is the one exception to "every field is required":
/// a v1 service sends none, so a line without it decodes to null.
/// </summary>
/// <param name="Sources">Every fan source, one entry each; null from a v1 service.</param>
/// <param name="Version">The service's release number (<see cref="BuildInfo.Number"/>), appended like Sources; null from an older
/// service. An update's health check, run by the OLD exe, reads it from the NEW service, so its name never changes.</param>
public sealed record Heartbeat(int V, long TempAgeMs, long ControlAgeMs, IReadOnlyList<HeartbeatController> Controllers,
                               [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
                               IReadOnlyList<HeartbeatSource>? Sources = null,
                               [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
                               string? Version = null);

public sealed record HeartbeatController(string Key, long RtAgeMs, bool NotObeying, bool Gone);

/// <param name="Devices">How many of the source's watched devices (USB, or with a controlled fan) are present (not gone).</param>
/// <param name="Protecting">True when none of those watched devices is stuck or not obeying (true at 0).</param>
public sealed record HeartbeatSource(string Id, int Devices, bool Protecting);

public sealed record CloseForUpdate(int V);

public sealed record Hello(int V);

public sealed record Goodbye(int V);

// ---- Service to tray, versioned. ----

/// <param name="Rpm">Null until the port has been read, or when its last read failed.</param>
/// <param name="ReportedPercent">The speed the controller reports; null like <paramref name="Rpm"/>.</param>
/// <param name="TargetPercent">The speed Gust writes to this fan (100 when it has none yet, and for a fan left alone).</param>
/// <param name="Controlled">True when Gust writes this fan; false when it is left alone (read, never written).</param>
/// <param name="Name">The fan's name from its source (for example "Port 1", "System Fan #1").</param>
/// <param name="CanControl">The fan's speed can be set (it has SetSpeed), so it can be handed over.</param>
/// <param name="OtherWriter">Another app seems to be writing this fan's speed.</param>
/// <param name="Releasing">The user handed the fan back and Gust has not yet given it to its hardware (it waits while a fail-safe holds
/// its device at 100%). <paramref name="Controlled"/> stays true until then: every fail-safe still writes it 100%.</param>
public sealed record PortState(int Port, int? Rpm, int? ReportedPercent, int TargetPercent, bool NoFan, bool Stalled, bool Controlled,
    string Name, bool CanControl, bool OtherWriter, bool Releasing);

/// <param name="Source">The id of the fan source that lists the device ("tt", "mb").</param>
public sealed record ControllerState(
    string Key, ushort ProductId, ControllerFamily Family, bool Tested, bool Gone, bool Stuck, IReadOnlyList<PortState> Ports, string Source);

public sealed record State(
    int V,
    double? CpuC,
    double? GpuC,
    bool PawnIoMissing,
    bool BoardFansAvailable,
    IReadOnlyList<BoardFan> BoardFans,
    IReadOnlyList<ControllerState> Controllers,
    IReadOnlyList<GroupState> Groups,
    bool MaxNow,
    LightingSettings Lighting,
    IReadOnlyList<string> Alarms,
    IReadOnlyList<FanAppState> FanApps,
    IReadOnlyList<ReadingState> Readings,
    CaseSetup? Case,
    IReadOnlyList<KeyedLighting> GroupLighting,
    IReadOnlyList<KeyedLighting> FanLighting);

/// <summary>A group's or a fan's own look (key: group id or fan key).</summary>
public sealed record KeyedLighting(string Key, LightingSettings Lighting);

/// <summary>One temperature reading as the window shows it (spec §8), in the history's reading order. <paramref name="C"/> is null
/// while it has no fresh reading.</summary>
public sealed record ReadingState(string Key, string Name, double? C);

/// <summary>One column of the history: a reading (key, plain name) or a group (id, name).</summary>
public sealed record SeriesInfo(string Key, string Name);

/// <summary>Another fan app. Listed while it runs, or while Gust is set to close it on its own.</summary>
public sealed record FanAppState(string Id, string Name, bool Running, bool AutoClose);

/// <param name="FloorPercent">The group's floor (pump 70, others 30); a fan with a higher minimum of its own uses that.</param>
/// <param name="TargetPercent">The highest target among the group's present controlled fans; the group's own speed when it has none.</param>
/// <param name="InputMissing">An Auto group whose temperature input is not reading: its fans are at 100%.</param>
/// <param name="FanKeys">The present fans in the group (<see cref="FanKey"/> text), controlled or not.</param>
public sealed record GroupState(
    string Id,
    string Name,
    GroupKind Kind,
    FanMode Mode,
    int ManualSpeed,
    IReadOnlyList<CurvePoint> Curve,
    GroupInput Input,
    int FloorPercent,
    int TargetPercent,
    bool InputMissing,
    IReadOnlyList<string> FanKeys);

/// <param name="AvgRpm">One average rpm per group, in the order of the chunk's <see cref="HistoryChunk.Groups"/> (0: no fan reading).</param>
/// <param name="Readings">One value per reading, in the order of the chunk's <see cref="HistoryChunk.Readings"/> (null: no reading).
/// May be shorter than that list (readings first seen later).</param>
public sealed record HistoryChunkSample(DateTimeOffset Utc, double? CpuC, double? GpuC, IReadOnlyList<int> AvgRpm, IReadOnlyList<double?> Readings);

/// <summary>
/// At most 200 samples per line; <paramref name="Final"/> marks the last chunk of a reply. <paramref name="Readings"/> and
/// <paramref name="Groups"/> name the samples' columns; every chunk of a reply carries them (they only grow during a run).
/// </summary>
public sealed record HistoryChunk(int V, IReadOnlyList<HistoryChunkSample> Samples, bool Final,
    IReadOnlyList<SeriesInfo> Readings, IReadOnlyList<SeriesInfo> Groups);

// ---- Tray to service commands, versioned. ----

/// <summary>
/// Sets every group to one choice in one step (<see cref="SpeedChoiceRules"/>), also a group with no fan yet, so a fan handed over
/// later runs the same; pump groups go to 100%. Ends Max now.
/// </summary>
public sealed record SetSpeedChoice(int V, SpeedChoice Choice);

/// <summary>Sets the mode of every group except pump groups, and ends Max now.</summary>
public sealed record SetMode(int V, FanMode Mode);

/// <summary>Sets the manual speed of every group except pump groups.</summary>
public sealed record SetAllManual(int V, int Percent);

/// <summary>Sets one group's mode, and ends Max now.</summary>
public sealed record SetGroupMode(int V, string GroupId, FanMode Mode);

/// <summary>Never below the group's floor (pump 70).</summary>
public sealed record SetGroupManual(int V, string GroupId, int Percent);

/// <summary>No point below the group's floor (pump 70).</summary>
public sealed record SetGroupCurve(int V, string GroupId, IReadOnlyList<CurvePoint> Points);

public sealed record SetGroupInput(int V, string GroupId, GroupInput Input);

/// <summary>"All fans": every fan shows this look; every group and fan look is cleared (spec §2.7).</summary>
public sealed record SetLighting(int V, LightingSettings Lighting);

/// <summary>The group's own look; null: the group follows "All fans" again.</summary>
public sealed record SetGroupLighting(int V, string GroupId, LightingSettings? Lighting);

/// <summary>The fan's own look; null: the fan follows its group again.</summary>
public sealed record SetFanLighting(int V, string FanKey, LightingSettings? Lighting);

public sealed record MaxNow(int V, bool On);

public sealed record GetHistory(int V);

/// <summary>On: Gust controls this fan. Off: hand it back to the hardware's own control. Not for USB controller fans.</summary>
public sealed record SetHandedOver(int V, string FanKey, bool On);

/// <summary>Puts a fan in a group (a pump group gives it the 70% floor).</summary>
public sealed record SetFanGroup(int V, string FanKey, string GroupId);

/// <summary>Closes this other fan app once (the user chose it). The service does it within 2 s.</summary>
public sealed record CloseFanApp(int V, string AppId);

/// <summary>On: Gust closes this app whenever it runs (the user's choice, saved). Off: it leaves it alone again.</summary>
public sealed record SetFanAppAutoClose(int V, string AppId, bool On);

/// <summary>
/// Picks the user's case (spec §10): a table id (or "custom") and a template; <paramref name="Radiator"/> is a face name or "" for none.
/// Placed fans that still have a slot in the new shape stay.
/// </summary>
public sealed record SetCase(int V, string CaseId, string Template, string Radiator);

/// <summary>
/// Uses a described case (AI case spec): the case, its parts and its fan positions. Plain data, held to
/// <see cref="Cases.CaseDesignRules"/>. Placed fans that still have a slot in it stay.
/// </summary>
public sealed record SetCaseDesign(int V, Cases.CaseDesign Design);

/// <summary>The case's radiator has fans on both sides, or not (AI case spec). Needs a case with a radiator.</summary>
public sealed record SetRadiatorSides(int V, bool Both);

/// <summary>Puts a fan in a case slot (<paramref name="Slot"/> "" takes it out). A fan already in that slot is taken out. Needs a case first.</summary>
public sealed record SetFanSlot(int V, string FanKey, string Slot);
