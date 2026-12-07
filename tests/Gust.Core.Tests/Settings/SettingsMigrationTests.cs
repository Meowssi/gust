using System.Text.Json;
using System.Text.Json.Serialization;
using Gust.Core.Control;
using Gust.Core.Devices.Thermaltake;
using Gust.Core.Fans;
using Gust.Core.Lighting;
using Gust.Core.Settings;

namespace Gust.Core.Tests.Settings;

public sealed class SettingsMigrationTests
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static GustSettingsV1 V1(FanMode mode, int all, Dictionary<string, int> per, params CurvePoint[] curve) =>
        new(1, mode, all, per, [.. curve], LightingSettings.Default);

    [Fact]
    public void Migrate_RealV1FileShape_BecomesCaseGroup()
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "settings.v1.example.json"));
        var v1 = JsonSerializer.Deserialize<GustSettingsV1>(text, Options)!;
        Assert.Null(SettingsValidator.ValidateV1(v1));

        var result = SettingsMigration.FromV1(v1);

        var c = result.Group("case");
        Assert.Equal(v1.Mode, c.Mode);
        Assert.Equal(v1.AllManualSpeed, c.ManualSpeed);
        Assert.Equal(v1.Curve, c.Curve);
        Assert.Equal(v1.Lighting, result.Lighting);
        Assert.Equal(GustSettings.Default.Group("pump"), result.Group("pump"), GroupEq.Instance);
        Assert.Equal(GustSettings.Default.Group("gpu"), result.Group("gpu"), GroupEq.Instance);
        if (v1.ControllerManualSpeeds.Values.All(s => s == v1.AllManualSpeed)) Assert.Empty(result.Assignments);
        Assert.Empty(result.HandedOver);
        Assert.Null(SettingsValidator.Validate(result));
    }

    [Fact]
    public void Migrate_AutoModeCurveAndSpeed_Carried()
    {
        var curve = new[] { new CurvePoint(40, 30), new CurvePoint(70, 80), new CurvePoint(85, 100) };
        var result = SettingsMigration.FromV1(V1(FanMode.Auto, 55, new(), curve));
        var c = result.Group("case");
        Assert.Equal(FanMode.Auto, c.Mode);
        Assert.Equal(55, c.ManualSpeed);
        Assert.Equal(curve, c.Curve);
        Assert.Equal(GroupInput.CpuGpuHotter, c.Input);
        Assert.Null(SettingsValidator.Validate(result));
    }

    [Fact]
    public void Migrate_PerControllerSpeeds_BecomeOneGroupPerController()
    {
        var result = SettingsMigration.FromV1(V1(FanMode.Manual, 100, new() { ["b"] = 60, ["a"] = 45, ["c"] = 100 },
            new CurvePoint(50, 50), new CurvePoint(80, 100)));

        Assert.Equal(["case", "pump", "gpu", "ctrl-1", "ctrl-2"], result.Groups.Select(g => g.Id));
        var g1 = result.Group("ctrl-1");
        Assert.Equal(GroupKind.Custom, g1.Kind);
        Assert.Equal(45, g1.ManualSpeed);
        Assert.Equal("Controller 1", g1.Name);
        Assert.Equal(60, result.Group("ctrl-2").ManualSpeed);
        Assert.Equal(10, result.Assignments.Count);
        for (var p = 1; p <= TtFamilies.PortCount; p++)
        {
            Assert.Equal("ctrl-1", result.Assignments[$"tt|a|{p}"]);
            Assert.Equal("ctrl-2", result.Assignments[$"tt|b|{p}"]);
        }
        Assert.DoesNotContain(result.Assignments.Keys, k => k.StartsWith("tt|c|"));
        Assert.Null(SettingsValidator.Validate(result));
    }

    [Fact]
    public void Migrate_NoControllerSpeedIsLowerThanV1()
    {
        var per = new Dictionary<string, int> { ["a"] = 45, ["b"] = 60 };
        foreach (var mode in new[] { FanMode.Manual, FanMode.Auto })
        {
            var result = SettingsMigration.FromV1(V1(mode, 100, per, new CurvePoint(50, 50), new CurvePoint(80, 100)));
            foreach (var ctrl in new[] { "a", "b", "x" })
                for (var p = 1; p <= TtFamilies.PortCount; p++)
                {
                    var v1Speed = per.TryGetValue(ctrl, out var own) ? own : 100;
                    var group = result.Group(result.Assignments.GetValueOrDefault($"tt|{ctrl}|{p}", "case"));
                    Assert.True(group.ManualSpeed >= v1Speed, $"{ctrl}|{p} {mode}");
                    if (mode == FanMode.Manual) Assert.Equal(v1Speed, group.ManualSpeed);
                }
        }
    }

    private sealed class GroupEq : IEqualityComparer<GroupSettings>
    {
        public static readonly GroupEq Instance = new();
        public bool Equals(GroupSettings? a, GroupSettings? b) =>
            a is not null && b is not null && a.Id == b.Id && a.Name == b.Name && a.Kind == b.Kind && a.Mode == b.Mode
            && a.ManualSpeed == b.ManualSpeed && a.Input == b.Input && a.Curve.SequenceEqual(b.Curve);
        public int GetHashCode(GroupSettings g) => g.Id.GetHashCode();
    }
}
