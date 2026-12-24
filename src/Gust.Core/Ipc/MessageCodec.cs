using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Gust.Core.Fans;
using Gust.Core.Settings;

namespace Gust.Core.Ipc;

/// <summary>
/// Encodes and decodes pipe messages (one JSON object per line, camelCase, with "type" first).
/// Decode never throws: a bad line returns null and a short English reason. It refuses an unknown type,
/// a missing field (nested ones too: every message field and every settings field is required), a value
/// SettingsValidator rejects, a non-frozen message whose v is not <see cref="ProtocolVersion"/>, a
/// command with a field it does not know, and a line over <see cref="MaxLineBytes"/> UTF-8 bytes.
/// Frozen messages (heartbeat, closeForUpdate, hello, goodbye) decode whatever their v, and ignore
/// fields they do not know, so an older tray can always read a newer service.
/// </summary>
public static class MessageCodec
{
    public const int ProtocolVersion = 8; // 4: temperature readings. 5: case setup, setCase and setFanSlot. 6: per-group and per-fan lighting. 7: setCaseDesign, setRadiatorSides. 8: setSpeedChoice
    public const int MaxLineBytes = 65536;
    private const int MaxHistorySamples = 200;

    private static readonly Dictionary<Type, string> NameOf = new()
    {
        [typeof(Heartbeat)] = "heartbeat",
        [typeof(CloseForUpdate)] = "closeForUpdate",
        [typeof(Hello)] = "hello",
        [typeof(Goodbye)] = "goodbye",
        [typeof(State)] = "state",
        [typeof(HistoryChunk)] = "historyChunk",
        [typeof(SetSpeedChoice)] = "setSpeedChoice",
        [typeof(SetMode)] = "setMode",
        [typeof(SetAllManual)] = "setAllManual",
        [typeof(SetGroupMode)] = "setGroupMode",
        [typeof(SetGroupManual)] = "setGroupManual",
        [typeof(SetGroupCurve)] = "setGroupCurve",
        [typeof(SetGroupInput)] = "setGroupInput",
        [typeof(SetLighting)] = "setLighting",
        [typeof(SetGroupLighting)] = "setGroupLighting",
        [typeof(SetFanLighting)] = "setFanLighting",
        [typeof(MaxNow)] = "maxNow",
        [typeof(GetHistory)] = "getHistory",
        [typeof(SetHandedOver)] = "setHandedOver",
        [typeof(SetFanGroup)] = "setFanGroup",
        [typeof(CloseFanApp)] = "closeFanApp",
        [typeof(SetFanAppAutoClose)] = "setFanAppAutoClose",
        [typeof(SetCase)] = "setCase",
        [typeof(SetCaseDesign)] = "setCaseDesign",
        [typeof(SetRadiatorSides)] = "setRadiatorSides",
        [typeof(SetFanSlot)] = "setFanSlot",
    };

    private static readonly Dictionary<string, Type> TypeOf = NameOf.ToDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);

    private static readonly HashSet<Type> Frozen = [typeof(Heartbeat), typeof(CloseForUpdate), typeof(Hello), typeof(Goodbye)];

    private static readonly JsonSerializerOptions Strict = MakeOptions(JsonUnmappedMemberHandling.Disallow);
    private static readonly JsonSerializerOptions Lenient = MakeOptions(JsonUnmappedMemberHandling.Skip);

    private static JsonSerializerOptions MakeOptions(JsonUnmappedMemberHandling unmapped) => new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
        RespectRequiredConstructorParameters = true, // a missing field is an error, never a default
        RespectNullableAnnotations = true,           // null only where the record says T?
        UnmappedMemberHandling = unmapped,
    };

    /// <summary>One line, without the trailing newline. Throws for an object that is not a pipe message.</summary>
    public static string Encode(object m)
    {
        ArgumentNullException.ThrowIfNull(m);
        if (!NameOf.TryGetValue(m.GetType(), out var name))
            throw new ArgumentException($"{m.GetType().Name} is not a pipe message.", nameof(m));
        var body = JsonSerializer.Serialize(m, m.GetType(), Strict); // every message has at least "v"
        return $"{{\"type\":\"{name}\",{body[1..]}";
    }

    public static object? Decode(string line, out string? error)
    {
        error = null;
        if (line is null) { error = "no line"; return null; }
        var bytes = Encoding.UTF8.GetByteCount(line);
        if (bytes > MaxLineBytes) { error = $"line is {bytes} bytes, over {MaxLineBytes}"; return null; }

        JsonObject obj;
        try
        {
            if (JsonNode.Parse(line) is not JsonObject o) { error = "not a JSON object"; return null; }
            obj = o;
        }
        catch (Exception ex)
        {
            error = "not valid JSON: " + ex.Message;
            return null;
        }

        try
        {
            if (obj["type"] is not JsonValue tv || !tv.TryGetValue<string>(out var name)) { error = "missing type"; return null; }
            if (!TypeOf.TryGetValue(name, out var type)) { error = $"unknown type '{name}'"; return null; }
            if (obj["v"] is not JsonValue vv || !vv.TryGetValue<int>(out var v)) { error = $"{name}: missing or bad v"; return null; }
            var frozen = Frozen.Contains(type);
            if (!frozen && v != ProtocolVersion) { error = $"{name}: version {v} is not {ProtocolVersion}"; return null; }

            obj.Remove("type");
            object? message;
            try
            {
                message = obj.Deserialize(type, frozen ? Lenient : Strict);
            }
            catch (Exception ex)
            {
                error = $"{name}: invalid: {ex.Message}";
                return null;
            }
            if (message is null) { error = $"{name}: invalid: null"; return null; }

            var invalid = Validate(message);
            if (invalid is not null) { error = $"{name}: {invalid}"; return null; }
            return message;
        }
        catch (Exception ex)
        {
            error = "not a valid message: " + ex.Message;
            return null;
        }
    }

    /// <summary>The wire name of a message type ("setMode"), or null for an object that is not one.</summary>
    internal static string? TypeName(object m) => m is not null && NameOf.TryGetValue(m.GetType(), out var n) ? n : null;

    /// <summary>
    /// The value checks (SettingsValidator), shared with GustEngine.Apply so a command built in code is
    /// held to the same rules as one read from the pipe. Null when valid.
    /// </summary>
    internal static string? Validate(object m) => m switch
    {
        SetSpeedChoice c => Enum.IsDefined(c.Choice) ? null : "unknown speed choice",
        SetMode c => Enum.IsDefined(c.Mode) ? null : "unknown fan mode",
        SetAllManual c => SettingsValidator.ValidateSpeed(c.Percent),
        SetGroupMode c => SettingsValidator.ValidateGroupId(c.GroupId) ?? (Enum.IsDefined(c.Mode) ? null : "unknown fan mode"),
        SetGroupManual c => SettingsValidator.ValidateGroupId(c.GroupId) ?? SettingsValidator.ValidateSpeed(c.Percent),
        SetGroupCurve c => SettingsValidator.ValidateGroupId(c.GroupId) ?? SettingsValidator.ValidateCurve(c.Points),
        SetGroupInput c => SettingsValidator.ValidateGroupId(c.GroupId) ?? ValidateInput(c.Input),
        SetLighting c => SettingsValidator.ValidateLighting(c.Lighting),
        SetGroupLighting c => SettingsValidator.ValidateGroupId(c.GroupId) ?? (c.Lighting is null ? null : SettingsValidator.ValidateLighting(c.Lighting)),
        SetFanLighting c => ValidateFanKey(c.FanKey) ?? (c.Lighting is null ? null : SettingsValidator.ValidateLighting(c.Lighting)),
        SetHandedOver c => ValidateHandOverKey(c.FanKey),
        SetFanGroup c => ValidateFanKey(c.FanKey) ?? (c.GroupId is { Length: >= 1 and <= 64 } ? null : "group id must be 1-64 characters"),
        CloseFanApp c => ValidateFanAppId(c.AppId),
        SetFanAppAutoClose c => ValidateFanAppId(c.AppId),
        SetCase c => ValidateCase(c),
        SetCaseDesign c => Cases.CaseDesignRules.Validate(c.Design),
        SetFanSlot c => ValidateFanKey(c.FanKey) ?? (c.Slot is { Length: <= 16 } ? null : "slot id must be at most 16 characters"),
        HistoryChunk c => c.Samples.Count > MaxHistorySamples ? $"{c.Samples.Count} samples, at most {MaxHistorySamples}" : null,
        State s => ValidateState(s),
        _ => null,
    };

    private static string? ValidateFanKey(string key) =>
        FanKey.TryParse(key, out _) ? null
        : key is { Length: > FanKey.MaxLength } ? $"fan key is over {FanKey.MaxLength} characters"
        : $"fan key '{key}' is not valid";

    /// <summary>A USB controller fan is always controlled by Gust: it is never handed over or back.</summary>
    private static string? ValidateHandOverKey(string key) =>
        ValidateFanKey(key)
        ?? (key.StartsWith(FanSourceIds.Thermaltake + "|", StringComparison.Ordinal) ? $"fan {key} is a USB controller fan: Gust always controls it" : null);

    private static string? ValidateCase(SetCase c)
    {
        if (c.CaseId is not { Length: >= 1 and <= 40 } || c.Template is null || c.Radiator is not { Length: <= 16 }) return "bad case";
        CaseSetupRules.WithCase(null, c.CaseId, c.Template, c.Radiator, out var error);
        return error;
    }

    private static string? ValidateFanAppId(string id) =>
        KnownFanApps.Find(id) is not null ? null : "unknown fan app";

    private static string? ValidateInput(GroupInput input) =>
        input is GroupInput.Cpu or GroupInput.Gpu or GroupInput.CpuGpuHotter ? null : "unknown input";

    /// <summary>Each group is held to the settings rules: its id, its enums, and its speeds against its own floor.</summary>
    private static string? ValidateState(State s)
    {
        foreach (var g in s.Groups)
        {
            if (g is null) return "group missing";
            var r = SettingsValidator.ValidateGroupId(g.Id);
            if (r is not null) return r;
            if (!Enum.IsDefined(g.Kind)) return $"group {g.Id}: unknown kind";
            if (!Enum.IsDefined(g.Mode)) return $"group {g.Id}: unknown fan mode";
            r = ValidateInput(g.Input);
            if (r is not null) return $"group {g.Id}: {r}";
            var floor = FanFloors.For(g.Kind);
            r = SettingsValidator.ValidateSpeed(g.ManualSpeed, floor) ?? SettingsValidator.ValidateCurve(g.Curve, floor);
            if (r is not null) return $"group {g.Id}: {r}";
        }
        foreach (var k in s.GroupLighting)
        {
            if (k is null) return "group look missing";
            var bad = SettingsValidator.ValidateGroupId(k.Key) ?? SettingsValidator.ValidateLighting(k.Lighting);
            if (bad is not null) return $"group {k.Key} look: {bad}";
        }
        foreach (var k in s.FanLighting)
        {
            if (k is null) return "fan look missing";
            var bad = ValidateFanKey(k.Key) ?? SettingsValidator.ValidateLighting(k.Lighting);
            if (bad is not null) return $"fan {k.Key} look: {bad}";
        }
        var lighting = SettingsValidator.ValidateLighting(s.Lighting);
        if (lighting is not null) return lighting;
        return s.Case is { } placement ? CaseSetupRules.Validate(placement) : null;
    }
}
