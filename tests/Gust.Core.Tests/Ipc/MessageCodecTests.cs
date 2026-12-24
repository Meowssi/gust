using System.Text;
using System.Text.Json.Nodes;
using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Lighting;
using Gust.Core.Settings;
using Gust.Core.Sensors;

namespace Gust.Core.Tests.Ipc;

public class MessageCodecTests
{
    private static Heartbeat SampleHeartbeat(int v = 1) =>
        new(v, 1500, 800, [new HeartbeatController("A", 250, false, true), new HeartbeatController("B", 12000, true, false)]);

    private static State SampleState() => new(
        MessageCodec.ProtocolVersion, 61.5, null, false, true,
        [new BoardFan("CPU_FAN", 1200), new BoardFan("SYS_FAN1", 0)],
        [new ControllerState("quad-1", 0x2260, ControllerFamily.RiingQuad, true, false, false,
            [new PortState(1, 1500, 70, 70, false, false, true, "Port 1", true, false, false), new PortState(2, null, null, 100, true, false, true, "Port 2", true, false, false)], "tt")],
        [
            new GroupState("case", "Case fans", GroupKind.Case, FanMode.Auto, 70, [new CurvePoint(50, 50), new CurvePoint(80, 100)],
                GroupInput.CpuGpuHotter, 30, 70, false, ["tt|quad-1|1"]),
            new GroupState("pump", "Pump", GroupKind.Pump, FanMode.Manual, 100, [new CurvePoint(50, 70), new CurvePoint(80, 100)],
                GroupInput.Cpu, 70, 100, false, ["tt|quad-1|2"]),
        ],
        false,
        new LightingSettings(Effect.Breathing, new Rgb(10, 20, 30), 80, 3),
        ["Fan stalled: quad-1 port 2"],
        [new FanAppState("afterburner", "MSI Afterburner", true, false)],
        [new ReadingState("lhm|/nvme/0/temperature/0", "Drive: Samsung SSD", 41.5), new ReadingState("lhm|/lpc/0/temperature/2", "Motherboard: System", null)],
        new CaseSetup("lian-li-o11-vision", "dual", "side", new Dictionary<string, string> { ["tt|quad-1|1"] = "side-1" }),
        [new KeyedLighting("pump", new LightingSettings(Effect.Solid, new Rgb(255, 0, 0), 60, 2))],
        [new KeyedLighting("tt|quad-1|1", new LightingSettings(Effect.Off, new Rgb(0, 0, 0), 0, 1))]);

    private static HistoryChunk SampleHistory(int count, int controllers)
    {
        var samples = new List<HistoryChunkSample>();
        var start = new DateTimeOffset(2026, 12, 4, 23, 59, 59, 999, TimeSpan.FromHours(-5));
        for (var i = 0; i < count; i++)
            samples.Add(new HistoryChunkSample(start.AddSeconds(10 * i), 99.123456789012345, 87.98765432109876,
                Enumerable.Repeat(99999, controllers).ToList(), [41.25, null]));
        return new HistoryChunk(MessageCodec.ProtocolVersion, samples, true,
            [new SeriesInfo("lhm|/nvme/0/temperature/0", "Drive: Samsung SSD"), new SeriesInfo("lhm|/lpc/0/temperature/2", "Motherboard: System")],
            [.. Enumerable.Range(1, controllers).Select(i => new SeriesInfo($"g{i}", $"Group {i}"))]);
    }

    /// <summary>One sample of every message type the codec knows (24), and a fan look set back to null.</summary>
    private static IReadOnlyList<object> EveryMessage() =>
    [
        SampleHeartbeat(MessageCodec.ProtocolVersion), new CloseForUpdate(MessageCodec.ProtocolVersion), new Hello(MessageCodec.ProtocolVersion), new Goodbye(MessageCodec.ProtocolVersion),
        SampleState(), SampleHistory(3, 3),
        new SetMode(MessageCodec.ProtocolVersion, FanMode.Auto), new SetAllManual(MessageCodec.ProtocolVersion, 40),
        new SetGroupMode(MessageCodec.ProtocolVersion, "ctrl-1", FanMode.Manual), new SetGroupManual(MessageCodec.ProtocolVersion, "ctrl-1", 70),
        new SetGroupCurve(MessageCodec.ProtocolVersion, "case", [new CurvePoint(40, 30), new CurvePoint(60, 60), new CurvePoint(85, 100)]),
        new SetGroupInput(MessageCodec.ProtocolVersion, "gpu", GroupInput.Gpu),
        new SetLighting(MessageCodec.ProtocolVersion, new LightingSettings(Effect.Solid, new Rgb(255, 0, 128), 50, 1)),
        new SetSpeedChoice(MessageCodec.ProtocolVersion, SpeedChoice.Cool), new MaxNow(MessageCodec.ProtocolVersion, true), new GetHistory(MessageCodec.ProtocolVersion),
        new SetHandedOver(MessageCodec.ProtocolVersion, "mb|/lpc/nct6687d/0|2", true), new SetFanGroup(MessageCodec.ProtocolVersion, "tt|quad-1|1", "pump"),
        new CloseFanApp(MessageCodec.ProtocolVersion, "afterburner"), new SetFanAppAutoClose(MessageCodec.ProtocolVersion, "fancontrol", true),
        new SetCase(MessageCodec.ProtocolVersion, "lian-li-o11-vision", "dual", "side"), new SetFanSlot(MessageCodec.ProtocolVersion, "tt|quad-1|1", "side-1"),
        new SetGroupLighting(MessageCodec.ProtocolVersion, "pump", new LightingSettings(Effect.Breathing, new Rgb(0, 128, 255), 70, 3)),
        new SetFanLighting(MessageCodec.ProtocolVersion, "tt|quad-1|3", new LightingSettings(Effect.Solid, new Rgb(255, 0, 0), 100, 1)),
        new SetFanLighting(MessageCodec.ProtocolVersion, "tt|quad-1|3", null), // back to following its group
    ];

    [Fact]
    public void Heartbeat_EncodesFrozenFieldNames()
    {
        Assert.Equal(
            """{"type":"heartbeat","v":1,"tempAgeMs":1500,"controlAgeMs":800,"controllers":[{"key":"A","rtAgeMs":250,"notObeying":false,"gone":true},{"key":"B","rtAgeMs":12000,"notObeying":true,"gone":false}]}""",
            MessageCodec.Encode(SampleHeartbeat()));
        Assert.Equal("""{"type":"closeForUpdate","v":1}""", MessageCodec.Encode(new CloseForUpdate(1)));
        Assert.Equal("""{"type":"hello","v":1}""", MessageCodec.Encode(new Hello(1)));
        Assert.Equal("""{"type":"goodbye","v":1}""", MessageCodec.Encode(new Goodbye(1)));
        Assert.Equal(8, MessageCodec.ProtocolVersion);
        Assert.Equal(65536, MessageCodec.MaxLineBytes);
    }

    [Fact]
    public void Decode_UnknownType_Error()
    {
        Assert.Null(MessageCodec.Decode("""{"type":"reboot","v":1}""", out var error));
        Assert.Equal("unknown type 'reboot'", error);

        Assert.Null(MessageCodec.Decode("""{"type":"Heartbeat","v":1,"tempAgeMs":1,"controlAgeMs":1,"controllers":[]}""", out error));
        Assert.Equal("unknown type 'Heartbeat'", error); // names are case-sensitive

        Assert.Null(MessageCodec.Decode("""{"v":1}""", out error));
        Assert.Equal("missing type", error);

        Assert.Null(MessageCodec.Decode("""[1,2]""", out error));
        Assert.Equal("not a JSON object", error);

        Assert.Null(MessageCodec.Decode("not json", out error));
        Assert.StartsWith("not valid JSON: ", error);
    }

    [Fact]
    public void Decode_CommandWrongVersion_Error()
    {
        Assert.Null(MessageCodec.Decode("""{"type":"setMode","v":1,"mode":"Auto"}""", out var error));
        Assert.Equal("setMode: version 1 is not 8", error);

        Assert.Null(MessageCodec.Decode("""{"type":"maxNow","v":0,"on":true}""", out error));
        Assert.Equal("maxNow: version 0 is not 8", error);

        var state = JsonNode.Parse(MessageCodec.Encode(SampleState()))!.AsObject();
        state["v"] = 1;
        Assert.Null(MessageCodec.Decode(state.ToJsonString(), out error));
        Assert.Equal("state: version 1 is not 8", error);

        Assert.Null(MessageCodec.Decode("""{"type":"getHistory","v":"1"}""", out error));
        Assert.Equal("getHistory: missing or bad v", error);
    }

    [Fact]
    public void Decode_FrozenMessageAnyVersion_Ok()
    {
        // A newer service may send v 8 and add fields; an older tray still reads the frozen ones.
        var hb = MessageCodec.Decode(
            """{"type":"heartbeat","v":8,"tempAgeMs":2500,"controlAgeMs":900,"controllers":[{"key":"k","rtAgeMs":11000,"notObeying":true,"gone":false,"extra":1}],"future":"x"}""",
            out var error);
        Assert.Null(error);
        var h = Assert.IsType<Heartbeat>(hb);
        Assert.Equal(8, h.V);
        Assert.Equal(2500L, h.TempAgeMs);
        Assert.Equal(900L, h.ControlAgeMs);
        var c = Assert.Single(h.Controllers);
        Assert.Equal(new HeartbeatController("k", 11000, true, false), c);

        Assert.Equal(new Hello(99), MessageCodec.Decode("""{"type":"hello","v":99}""", out error));
        Assert.Null(error);
        Assert.Equal(new Goodbye(0), MessageCodec.Decode("""{"type":"goodbye","v":0}""", out error));
        Assert.Null(error);
        Assert.Equal(new CloseForUpdate(2), MessageCodec.Decode("""{"type":"closeForUpdate","v":2}""", out error));
        Assert.Null(error);
    }

    [Fact]
    public void Decode_SpeedBelow30_Error()
    {
        Assert.Null(MessageCodec.Decode("""{"type":"setAllManual","v":8,"percent":29}""", out var error));
        Assert.Equal("setAllManual: speed 29 is outside 30-100", error);

        Assert.Null(MessageCodec.Decode("""{"type":"setGroupManual","v":8,"groupId":"case","percent":0}""", out error));
        Assert.Equal("setGroupManual: speed 0 is outside 30-100", error);

        Assert.Null(MessageCodec.Decode("""{"type":"setAllManual","v":8,"percent":101}""", out error));
        Assert.Equal("setAllManual: speed 101 is outside 30-100", error);

        Assert.Null(MessageCodec.Decode("""{"type":"setGroupManual","v":8,"groupId":"","percent":50}""", out error));
        Assert.Equal("setGroupManual: group id must be 1-40 characters", error);

        Assert.Equal(new SetAllManual(MessageCodec.ProtocolVersion, 30), MessageCodec.Decode("""{"type":"setAllManual","v":8,"percent":30}""", out error));
        Assert.Null(error);
    }

    [Fact]
    public void Decode_CurveBadPoints_Error()
    {
        Assert.Null(MessageCodec.Decode("""{"type":"setGroupCurve","v":8,"groupId":"case","points":[{"tempC":50,"speedPercent":50}]}""", out var error));
        Assert.Equal("setGroupCurve: curve has 1 points, needs 2-8", error);

        Assert.Null(MessageCodec.Decode("""{"type":"setGroupCurve","v":8,"groupId":"case","points":[{"tempC":50,"speedPercent":50},{"tempC":111,"speedPercent":100}]}""", out error));
        Assert.Equal("setGroupCurve: curve temperature 111 is outside 0-110", error);

        Assert.Null(MessageCodec.Decode("""{"type":"setGroupCurve","v":8,"groupId":"case","points":[{"tempC":50,"speedPercent":20},{"tempC":80,"speedPercent":100}]}""", out error));
        Assert.Equal("setGroupCurve: curve speed 20 is outside 30-100", error);

        Assert.Null(MessageCodec.Decode("""{"type":"setGroupCurve","v":8,"groupId":"case","points":[{"tempC":80,"speedPercent":50},{"tempC":80,"speedPercent":100}]}""", out error));
        Assert.Equal("setGroupCurve: curve temperatures must be strictly increasing", error);

        // A point missing a field never comes back with a default 0.
        Assert.Null(MessageCodec.Decode("""{"type":"setGroupCurve","v":8,"groupId":"case","points":[{"tempC":50},{"tempC":80,"speedPercent":100}]}""", out error));
        Assert.StartsWith("setGroupCurve: invalid: ", error);

        Assert.Null(MessageCodec.Decode("""{"type":"setGroupCurve","v":8,"groupId":"case","points":null}""", out error));
        Assert.StartsWith("setGroupCurve: invalid: ", error);
    }

    [Fact]
    public void Decode_HandOverAndFanGroup_Validated()
    {
        Assert.Equal(new SetHandedOver(MessageCodec.ProtocolVersion, "mb|chip|2", false), MessageCodec.Decode("""{"type":"setHandedOver","v":8,"fanKey":"mb|chip|2","on":false}""", out var error));
        Assert.Null(error);
        Assert.Equal("""{"type":"setHandedOver","v":8,"fanKey":"mb|chip|2","on":true}""", MessageCodec.Encode(new SetHandedOver(MessageCodec.ProtocolVersion, "mb|chip|2", true)));

        Assert.Null(MessageCodec.Decode("""{"type":"setHandedOver","v":8,"fanKey":"tt|quad-1|1","on":false}""", out error));
        Assert.Equal("setHandedOver: fan tt|quad-1|1 is a USB controller fan: Gust always controls it", error);
        Assert.Null(MessageCodec.Decode("""{"type":"setHandedOver","v":8,"fanKey":"mb|chip|02","on":true}""", out error));
        Assert.Equal("setHandedOver: fan key 'mb|chip|02' is not valid", error);
        Assert.Null(MessageCodec.Decode("""{"type":"setHandedOver","v":2,"fanKey":"mb|chip|2","on":true}""", out error));
        Assert.Equal("setHandedOver: version 2 is not 8", error);

        Assert.Equal(new SetFanGroup(MessageCodec.ProtocolVersion, "tt|quad-1|1", "pump"), MessageCodec.Decode("""{"type":"setFanGroup","v":8,"fanKey":"tt|quad-1|1","groupId":"pump"}""", out error));
        Assert.Null(error);
        var id64 = new string('a', 64);
        Assert.IsType<SetFanGroup>(MessageCodec.Decode($$"""{"type":"setFanGroup","v":8,"fanKey":"tt|quad-1|1","groupId":"{{id64}}"}""", out error));
        Assert.Null(error);
        Assert.Null(MessageCodec.Decode($$"""{"type":"setFanGroup","v":8,"fanKey":"tt|quad-1|1","groupId":"{{id64}}a"}""", out error));
        Assert.Equal("setFanGroup: group id must be 1-64 characters", error);
        Assert.Null(MessageCodec.Decode("""{"type":"setFanGroup","v":8,"fanKey":"tt|quad-1|1","groupId":""}""", out error));
        Assert.Equal("setFanGroup: group id must be 1-64 characters", error);
        Assert.Null(MessageCodec.Decode("""{"type":"setFanGroup","v":8,"fanKey":"quad-1","groupId":"pump"}""", out error));
        Assert.Equal("setFanGroup: fan key 'quad-1' is not valid", error);
        Assert.Null(MessageCodec.Decode("""{"type":"setFanGroup","v":2,"fanKey":"tt|quad-1|1","groupId":"pump"}""", out error));
        Assert.Equal("setFanGroup: version 2 is not 8", error);
    }

    [Fact]
    public void Decode_OversizedLine_Error()
    {
        const string hello = """{"type":"hello","v":1}""";
        var atLimit = hello + new string(' ', MessageCodec.MaxLineBytes - hello.Length);
        Assert.Equal(65536, Encoding.UTF8.GetByteCount(atLimit));
        Assert.Equal(new Hello(1), MessageCodec.Decode(atLimit, out var error));
        Assert.Null(error);

        Assert.Null(MessageCodec.Decode(atLimit + " ", out error));
        Assert.Equal("line is 65537 bytes, over 65536", error);

        // Counted in UTF-8 bytes, not characters: 21,846 three-byte characters are 65,538 bytes.
        var wide = """{"type":"setGroupManual","v":8,"groupId":""" + "\"" + new string('€', 21846) + "\",\"percent\":50}";
        Assert.Null(MessageCodec.Decode(wide, out error));
        Assert.Equal($"line is {Encoding.UTF8.GetByteCount(wide)} bytes, over 65536", error);
    }

    [Fact]
    public void HistoryChunk_200SamplesUnderLimit()
    {
        var line = MessageCodec.Encode(SampleHistory(200, 3));
        Assert.True(Encoding.UTF8.GetByteCount(line) < MessageCodec.MaxLineBytes, $"{Encoding.UTF8.GetByteCount(line)} bytes");
        var chunk = Assert.IsType<HistoryChunk>(MessageCodec.Decode(line, out var error));
        Assert.Null(error);
        Assert.Equal(200, chunk.Samples.Count);
        Assert.Equal([99999, 99999, 99999], chunk.Samples[199].AvgRpm);
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 23, 59, 59, 999, TimeSpan.FromHours(-5)).AddSeconds(1990), chunk.Samples[199].Utc);
        Assert.True(chunk.Final);

        Assert.Null(MessageCodec.Decode(MessageCodec.Encode(SampleHistory(201, 3)), out error));
        Assert.Equal("historyChunk: 201 samples, at most 200", error);
    }

    [Fact]
    public void RoundTrip_EveryMessageType()
    {
        var expectedTypes = new[]
        {
            "heartbeat", "closeForUpdate", "hello", "goodbye", "state", "historyChunk", "setMode", "setAllManual",
            "setGroupMode", "setGroupManual", "setGroupCurve", "setGroupInput", "setLighting", "setSpeedChoice", "maxNow", "getHistory", "setHandedOver", "setFanGroup", "closeFanApp", "setFanAppAutoClose", "setCase", "setFanSlot",
            "setGroupLighting", "setFanLighting", "setFanLighting",
        };
        var messages = EveryMessage();
        Assert.Equal(expectedTypes.Length, messages.Count);
        for (var i = 0; i < messages.Count; i++)
        {
            var m = messages[i];
            var line = MessageCodec.Encode(m);
            Assert.StartsWith($"{{\"type\":\"{expectedTypes[i]}\",\"v\":{MessageCodec.ProtocolVersion}", line);
            Assert.DoesNotContain('\n', line);

            var decoded = MessageCodec.Decode(line, out var error);
            Assert.Null(error);
            Assert.IsType(m.GetType(), decoded);
            Assert.Equal(line, MessageCodec.Encode(decoded!)); // every field survives, exactly

            // Every field is required: drop any one and the line is refused.
            var obj = JsonNode.Parse(line)!.AsObject();
            foreach (var name in obj.Select(p => p.Key).Where(k => k != "type").ToList())
            {
                var copy = JsonNode.Parse(line)!.AsObject();
                copy.Remove(name);
                Assert.Null(MessageCodec.Decode(copy.ToJsonString(), out error));
                Assert.StartsWith($"{expectedTypes[i]}: ", error);
            }
        }

        // Exact shape of the versioned messages.
        Assert.Equal(
            """{"type":"state","v":8,"cpuC":61.5,"gpuC":null,"pawnIoMissing":false,"boardFansAvailable":true,"boardFans":[{"name":"CPU_FAN","rpm":1200},{"name":"SYS_FAN1","rpm":0}],"controllers":[{"key":"quad-1","productId":8800,"family":"RiingQuad","tested":true,"gone":false,"stuck":false,"ports":[{"port":1,"rpm":1500,"reportedPercent":70,"targetPercent":70,"noFan":false,"stalled":false,"controlled":true,"name":"Port 1","canControl":true,"otherWriter":false,"releasing":false},{"port":2,"rpm":null,"reportedPercent":null,"targetPercent":100,"noFan":true,"stalled":false,"controlled":true,"name":"Port 2","canControl":true,"otherWriter":false,"releasing":false}],"source":"tt"}],"groups":[{"id":"case","name":"Case fans","kind":"Case","mode":"Auto","manualSpeed":70,"curve":[{"tempC":50,"speedPercent":50},{"tempC":80,"speedPercent":100}],"input":"CpuGpuHotter","floorPercent":30,"targetPercent":70,"inputMissing":false,"fanKeys":["tt|quad-1|1"]},{"id":"pump","name":"Pump","kind":"Pump","mode":"Manual","manualSpeed":100,"curve":[{"tempC":50,"speedPercent":70},{"tempC":80,"speedPercent":100}],"input":"Cpu","floorPercent":70,"targetPercent":100,"inputMissing":false,"fanKeys":["tt|quad-1|2"]}],"maxNow":false,"lighting":{"effect":"Breathing","color":{"r":10,"g":20,"b":30},"brightnessPercent":80,"speed":3},"alarms":["Fan stalled: quad-1 port 2"],"fanApps":[{"id":"afterburner","name":"MSI Afterburner","running":true,"autoClose":false}],"readings":[{"key":"lhm|/nvme/0/temperature/0","name":"Drive: Samsung SSD","c":41.5},{"key":"lhm|/lpc/0/temperature/2","name":"Motherboard: System","c":null}],"case":{"caseId":"lian-li-o11-vision","template":"dual","radiator":"side","slots":{"tt|quad-1|1":"side-1"}},"groupLighting":[{"key":"pump","lighting":{"effect":"Solid","color":{"r":255,"g":0,"b":0},"brightnessPercent":60,"speed":2}}],"fanLighting":[{"key":"tt|quad-1|1","lighting":{"effect":"Off","color":{"r":0,"g":0,"b":0},"brightnessPercent":0,"speed":1}}]}""",
            MessageCodec.Encode(SampleState()));
        Assert.Equal("""{"type":"setLighting","v":8,"lighting":{"effect":"Solid","color":{"r":255,"g":0,"b":128},"brightnessPercent":50,"speed":1}}""",
            MessageCodec.Encode(new SetLighting(MessageCodec.ProtocolVersion, new LightingSettings(Effect.Solid, new Rgb(255, 0, 128), 50, 1))));
        Assert.Equal("""{"type":"setGroupManual","v":8,"groupId":"ctrl-1","percent":70}""", MessageCodec.Encode(new SetGroupManual(MessageCodec.ProtocolVersion, "ctrl-1", 70)));
        Assert.Equal("""{"type":"setGroupInput","v":8,"groupId":"gpu","input":"Gpu"}""", MessageCodec.Encode(new SetGroupInput(MessageCodec.ProtocolVersion, "gpu", GroupInput.Gpu)));

        // Nested fields are required too: a colour channel or a lighting field missing is refused.
        Assert.Null(MessageCodec.Decode("""{"type":"setLighting","v":8,"lighting":{"effect":"Solid","color":{"r":255,"g":0},"brightnessPercent":50,"speed":1}}""", out var err));
        Assert.StartsWith("setLighting: invalid: ", err);
        Assert.Null(MessageCodec.Decode("""{"type":"setLighting","v":8,"lighting":{"effect":"Solid","color":{"r":255,"g":0,"b":1},"speed":1}}""", out err));
        Assert.StartsWith("setLighting: invalid: ", err);
        Assert.Null(MessageCodec.Decode("""{"type":"setLighting","v":8,"lighting":{"effect":"Solid","color":{"r":255,"g":0,"b":1},"brightnessPercent":101,"speed":1}}""", out err));
        Assert.Equal("setLighting: brightness 101 is outside 0-100", err);
        Assert.Null(MessageCodec.Decode("""{"type":"setLighting","v":8,"lighting":{"effect":"Disco","color":{"r":255,"g":0,"b":1},"brightnessPercent":50,"speed":1}}""", out err));
        Assert.StartsWith("setLighting: invalid: ", err);
        Assert.Null(MessageCodec.Decode("""{"type":"setMode","v":8,"mode":1}""", out err)); // enums only by name
        Assert.StartsWith("setMode: invalid: ", err);

        // Commands accept nothing else.
        Assert.Null(MessageCodec.Decode("""{"type":"maxNow","v":8,"on":true,"extra":1}""", out err));
        Assert.StartsWith("maxNow: invalid: ", err);
    }

    [Fact]
    public void Codec_UnknownAppId_Rejected()
    {
        Assert.Equal(new CloseFanApp(MessageCodec.ProtocolVersion, "afterburner"), MessageCodec.Decode("""{"type":"closeFanApp","v":8,"appId":"afterburner"}""", out var error));
        Assert.Null(error);
        Assert.Null(MessageCodec.Decode("""{"type":"closeFanApp","v":8,"appId":"notepad"}""", out error));
        Assert.Equal("closeFanApp: unknown fan app", error);
        Assert.Null(MessageCodec.Decode("""{"type":"setFanAppAutoClose","v":8,"appId":"","on":true}""", out error));
        Assert.Equal("setFanAppAutoClose: unknown fan app", error);
        Assert.Equal(new SetFanAppAutoClose(MessageCodec.ProtocolVersion, "icue", false), MessageCodec.Decode("""{"type":"setFanAppAutoClose","v":8,"appId":"icue","on":false}""", out error));
    }
}
