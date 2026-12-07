using System.Text.Json;
using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Lighting;
using Gust.Core.Sensors;

namespace Gust.Core.Tests.Ipc;

public class ProtocolV2Tests
{
    private sealed record HeartbeatV1(int V, long TempAgeMs, long ControlAgeMs, IReadOnlyList<HeartbeatController> Controllers);

    private const string V2Heartbeat =
        """{"type":"heartbeat","v":2,"tempAgeMs":1500,"controlAgeMs":800,"controllers":[{"key":"A","rtAgeMs":250,"notObeying":false,"gone":true}],"sources":[{"id":"tt","devices":1,"protecting":true}]}""";

    private static State SampleState() => new(
        MessageCodec.ProtocolVersion, 61.5, null, false, true,
        [new BoardFan("CPU_FAN", 1200)],
        [new ControllerState("quad-1", 0x2260, ControllerFamily.RiingQuad, true, false, false,
            [new PortState(1, 1500, 70, 70, false, false, true, "Port 1", true, false, false)], "tt")],
        [
            new GroupState("case", "Case fans", GroupKind.Case, FanMode.Auto, 70, [new CurvePoint(50, 50), new CurvePoint(80, 100)],
                GroupInput.CpuGpuHotter, 30, 70, false, ["tt|quad-1|1"]),
            new GroupState("pump", "Pump", GroupKind.Pump, FanMode.Manual, 100, [new CurvePoint(50, 70), new CurvePoint(80, 100)],
                GroupInput.Cpu, 70, 100, false, []),
        ],
        false,
        new LightingSettings(Effect.Breathing, new Rgb(10, 20, 30), 80, 3),
        [], [], [new ReadingState("lhm|/nvme/0/temperature/0", "Drive: Samsung SSD", 41.5)], null, [], []);

    [Fact]
    public void Protocol_Version_Is7() => Assert.Equal(7, MessageCodec.ProtocolVersion);

    [Fact]
    public void Protocol_Heartbeat_AppendedFields_FrozenPrefixByteIdentical()
    {
        var line = MessageCodec.Encode(new Heartbeat(2, 1500, 800, [new HeartbeatController("A", 250, false, true)],
            [new HeartbeatSource("tt", 1, true)]));
        Assert.Equal(V2Heartbeat, line);
        Assert.Equal("""{"type":"heartbeat","v":2,"tempAgeMs":1500,"controlAgeMs":800,"controllers":[{"key":"A","rtAgeMs":250,"notObeying":false,"gone":true}]""",
            line[..line.IndexOf(",\"sources\"", StringComparison.Ordinal)]);
    }

    [Fact]
    public void Protocol_Heartbeat_VersionIsAppendedAndOmittedWhenNull()
    {
        var without = new Heartbeat(2, 1500, 800, [], []);
        Assert.DoesNotContain("\"version\"", MessageCodec.Encode(without));

        var line = MessageCodec.Encode(without with { Version = "2.0.0-beta.5" });
        Assert.EndsWith(",\"sources\":[],\"version\":\"2.0.0-beta.5\"}", line);
        var read = Assert.IsType<Heartbeat>(MessageCodec.Decode(line, out var error));
        Assert.Null(error);
        Assert.Equal("2.0.0-beta.5", read.Version);
    }

    /// <summary>The update check reads a NEWER service's heartbeat, so one with more fields must still decode.</summary>
    [Fact]
    public void Protocol_Heartbeat_FromANewerServiceStillDecodes()
    {
        var line = """{"type":"heartbeat","v":99,"tempAgeMs":1,"controlAgeMs":2,"controllers":[],"version":"3.0.0","later":{"x":1}}""";
        var read = Assert.IsType<Heartbeat>(MessageCodec.Decode(line, out var error));
        Assert.Null(error);
        Assert.Equal("3.0.0", read.Version);
        Assert.Null(read.Sources);
    }

    [Fact]
    public void Protocol_Heartbeat_V1Line_DecodesWithNullSources()
    {
        var m = MessageCodec.Decode("""{"type":"heartbeat","v":1,"tempAgeMs":1500,"controlAgeMs":800,"controllers":[]}""", out var error);
        Assert.Null(error);
        var hb = Assert.IsType<Heartbeat>(m);
        Assert.Null(hb.Sources);
        Assert.Equal(1, hb.V);
    }

    [Fact]
    public void Protocol_Heartbeat_V1TrayDecoder_ReadsV2Line()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Skip,
        };
        var json = V2Heartbeat.Replace("{\"type\":\"heartbeat\",", "{");
        var hb = JsonSerializer.Deserialize<HeartbeatV1>(json, options)!;
        Assert.Equal(2, hb.V);
        Assert.Equal(1500, hb.TempAgeMs);
        Assert.Equal(800, hb.ControlAgeMs);
        Assert.Equal([new HeartbeatController("A", 250, false, true)], hb.Controllers);
    }

    [Fact]
    public void Protocol_State_V1Line_RefusedAndProbeNamesVersion1()
    {
        var v1 = MessageCodec.Encode(SampleState()).Replace("\"v\":7", "\"v\":1");
        Assert.Null(MessageCodec.Decode(v1, out var error));
        Assert.Contains("version 1 is not 7", error);
        Assert.Equal(1, ProtocolProbe.OtherStateVersion(v1));
        Assert.Null(ProtocolProbe.OtherStateVersion(MessageCodec.Encode(SampleState())));
    }

    [Fact]
    public void Protocol_State_V2_RoundTripsWithGroups()
    {
        var s = SampleState();
        var back = Assert.IsType<State>(MessageCodec.Decode(MessageCodec.Encode(s), out var error));
        Assert.Null(error);
        Assert.Equal(s.Groups.Count, back.Groups.Count);
        for (var i = 0; i < s.Groups.Count; i++)
        {
            var (a, b) = (s.Groups[i], back.Groups[i]);
            Assert.Equal((a.Id, a.Name, a.Kind, a.Mode, a.ManualSpeed, a.Input, a.FloorPercent, a.TargetPercent, a.InputMissing),
                (b.Id, b.Name, b.Kind, b.Mode, b.ManualSpeed, b.Input, b.FloorPercent, b.TargetPercent, b.InputMissing));
            Assert.Equal(a.Curve, b.Curve);
            Assert.Equal(a.FanKeys, b.FanKeys);
        }
        Assert.Equal(s.Controllers[0].Ports, back.Controllers[0].Ports);
        Assert.Equal(MessageCodec.Encode(s), MessageCodec.Encode(back));
    }

    [Fact]
    public void Protocol_State_BadLookRefused()
    {
        var bad = SampleState() with { FanLighting = [new KeyedLighting("tt|quad-1|1", new LightingSettings(Effect.Solid, new Rgb(1, 2, 3), 100, 9))] };
        Assert.Null(MessageCodec.Decode(MessageCodec.Encode(bad), out var e1));
        Assert.Contains("fan tt|quad-1|1 look", e1);
        var badKey = SampleState() with { GroupLighting = [new KeyedLighting("Bad Id", LightingSettings.Default)] };
        Assert.Null(MessageCodec.Decode(MessageCodec.Encode(badKey), out _));
    }

    [Fact]
    public void Protocol_State_AtTheLookCapsStaysFarUnderTheLineLimit()
    {
        // The longest keys and the widest look, at both caps.
        var look = new LightingSettings(Effect.Breathing, new Rgb(255, 255, 255), 100, 4);
        var device = new string('d', Gust.Core.Fans.FanKey.MaxLength - "tt||100".Length);
        var s = SampleState() with
        {
            GroupLighting = [.. Enumerable.Range(0, Gust.Core.Settings.SettingsValidator.MaxLooks).Select(i => new KeyedLighting($"g{i}".PadRight(64, 'x'), look))],
            FanLighting = [.. Enumerable.Range(0, Gust.Core.Settings.SettingsValidator.MaxLooks).Select(i => new KeyedLighting($"tt|{device}|{100 + i}"[..Gust.Core.Fans.FanKey.MaxLength], look))],
        };
        var bytes = System.Text.Encoding.UTF8.GetByteCount(MessageCodec.Encode(s));
        Assert.True(bytes < MessageCodec.MaxLineBytes / 2, $"{bytes} bytes");
    }

    [Fact]
    public void Protocol_Commands_V1VersionRefused()
    {
        Assert.Null(MessageCodec.Decode("""{"type":"setMode","v":1,"mode":"Auto"}""", out var error));
        Assert.Contains("version 1 is not 7", error);
    }

    [Fact]
    public void Protocol_GroupCommands_InvalidValuesRefused()
    {
        Assert.Null(MessageCodec.Decode("""{"type":"setGroupManual","v":7,"groupId":"Bad Id","percent":50}""", out _));
        Assert.Null(MessageCodec.Decode("""{"type":"setGroupManual","v":7,"groupId":"case","percent":29}""", out _));
        Assert.Null(MessageCodec.Decode("""{"type":"setGroupCurve","v":7,"groupId":"case","points":[{"tempC":50,"percent":50}]}""", out _));
        Assert.Null(MessageCodec.Decode("""{"type":"setGroupInput","v":7,"groupId":"case","input":"Drive"}""", out _));
        Assert.Null(MessageCodec.Decode("""{"type":"setControllerManual","v":7,"key":"quad-1","percent":50}""", out var e1));
        Assert.Contains("unknown type", e1);
        Assert.Null(MessageCodec.Decode("""{"type":"setCurve","v":7,"points":[]}""", out var e2));
        Assert.Contains("unknown type", e2);
    }
}
