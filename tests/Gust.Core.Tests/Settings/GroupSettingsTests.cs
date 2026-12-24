using System.Text.Json;
using Gust.Core.Control;
using Gust.Core.Fans;
using Gust.Core.Lighting;
using Gust.Core.Logging;
using Gust.Core.Settings;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Settings;

public sealed class GroupSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gust-test-" + Guid.NewGuid().ToString("N"));
    private string Path_ => Path.Combine(_dir, "settings.json");

    public GroupSettingsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private SettingsStore NewStore() =>
        new(Path_, new FileLog(Path.Combine(_dir, "logs"), "gust", "[test]", new FakeClock()));

    private static GustSettings With(string id, Func<GroupSettings, GroupSettings> change) =>
        GustSettings.Default with { Groups = [.. GustSettings.Default.Groups.Select(g => g.Id == id ? change(g) : g)] };

    private static CurvePoint[] Pts(params (int, int)[] p) => p.Select(x => new CurvePoint(x.Item1, x.Item2)).ToArray();

    [Fact]
    public void Default_HasThreeBuiltInGroups()
    {
        var d = GustSettings.Default;
        Assert.Equal(2, d.Version);
        Assert.Equal(["case", "pump", "gpu"], d.Groups.Select(g => g.Id));
        var c = d.Group("case");
        Assert.Equal(("Case fans", GroupKind.Case, FanMode.Manual, 100, GroupInput.CpuGpuHotter), (c.Name, c.Kind, c.Mode, c.ManualSpeed, c.Input));
        Assert.Equal(Pts((50, 50), (80, 100)), c.Curve);
        var p = d.Group("pump");
        Assert.Equal(GroupKind.Pump, p.Kind);
        Assert.Equal(FanMode.Manual, p.Mode);
        Assert.Equal(100, p.ManualSpeed);
        Assert.Equal(Pts((50, 70), (80, 100)), p.Curve);
        var g = d.Group("gpu");
        Assert.Equal((FanMode.Manual, 100), (g.Mode, g.ManualSpeed)); // like every other group: the Full button
        Assert.Equal(GroupInput.Gpu, g.Input);
        Assert.Equal(Pts((50, 40), (80, 100)), g.Curve);
        Assert.Empty(d.Assignments);
        Assert.Empty(d.HandedOver);
    }

    [Fact]
    public void Default_IsValid() => Assert.Null(SettingsValidator.Validate(GustSettings.Default));

    [Fact]
    public void Floors_PumpIs70_OthersAre30()
    {
        Assert.Equal(70, FanFloors.For(GroupKind.Pump));
        Assert.Equal(30, FanFloors.For(GroupKind.Case));
        Assert.Equal(30, FanFloors.For(GroupKind.Gpu));
        Assert.Equal(30, FanFloors.For(GroupKind.Custom));
        Assert.Equal(45, FanFloors.Effective(GroupKind.Case, 45));
        Assert.Equal(70, FanFloors.Effective(GroupKind.Pump, 45));
        Assert.Equal(30, FanFloors.Effective(GroupKind.Case, 20));
    }

    [Fact]
    public void Validate_CaseManualBelow30_Rejected() =>
        Assert.Equal("group case: speed 29 is outside 30-100", SettingsValidator.Validate(With("case", g => g with { ManualSpeed = 29 })));

    [Fact]
    public void Validate_PumpManualBelow70_Rejected()
    {
        Assert.Equal("group pump: speed 60 is outside 70-100", SettingsValidator.Validate(With("pump", g => g with { ManualSpeed = 60 })));
        Assert.Null(SettingsValidator.Validate(With("pump", g => g with { ManualSpeed = 70 })));
    }

    [Fact]
    public void Validate_PumpCurvePointBelow70_Rejected() =>
        Assert.Equal("group pump: curve speed 60 is outside 70-100",
            SettingsValidator.Validate(With("pump", g => g with { Curve = [.. Pts((50, 60), (80, 100))] })));

    [Fact]
    public void Validate_MissingBuiltInGroup_Rejected() =>
        Assert.Equal("missing built-in group pump",
            SettingsValidator.Validate(GustSettings.Default with { Groups = [.. GustSettings.Default.Groups.Where(g => g.Id != "pump"), .. Extra(2)] }));

    private static GroupSettings[] Extra(int n) =>
        Enumerable.Range(1, n).Select(i => new GroupSettings("extra-" + i, "Extra", GroupKind.Custom, FanMode.Manual, 100, [.. Pts((50, 50), (80, 100))], GroupInput.Cpu)).ToArray();

    [Fact]
    public void Validate_DuplicateGroupId_Rejected() =>
        Assert.Equal("duplicate group id case",
            SettingsValidator.Validate(GustSettings.Default with { Groups = [.. GustSettings.Default.Groups, GustSettings.Default.Group("case")] }));

    [Fact]
    public void Validate_AssignmentToUnknownGroup_Rejected() =>
        Assert.Equal("assignment for tt|a|1 names unknown group nope",
            SettingsValidator.Validate(GustSettings.Default with { Assignments = new() { ["tt|a|1"] = "nope" } }));

    [Fact]
    public void Validate_AssignmentOrHandedOverBadKey_Rejected()
    {
        Assert.Equal("assignment key 'x' is not a fan key",
            SettingsValidator.Validate(GustSettings.Default with { Assignments = new() { ["x"] = "case" } }));
        Assert.Equal("handed-over key 'x' is not a fan key",
            SettingsValidator.Validate(GustSettings.Default with { HandedOver = ["x"] }));
    }

    [Fact]
    public void Validate_Version1_Rejected() =>
        Assert.Equal("unsupported version 1", SettingsValidator.Validate(GustSettings.Default with { Version = 1 }));

    [Fact]
    public void Store_RoundTripsV2()
    {
        var original = GustSettings.Default with
        {
            Groups = [.. GustSettings.Default.Groups, new GroupSettings("loop-1", "Loop", GroupKind.Custom, FanMode.Auto, 55, [.. Pts((40, 35), (90, 100))], GroupInput.CpuGpuHotter)],
            Assignments = new() { ["tt|a|1"] = "loop-1", ["mb|chip|2"] = "case" },
            HandedOver = ["mb|chip|2", "gpu|card|0"],
        };
        var store = NewStore();
        store.Save(original);
        var loaded = store.Load();
        Assert.Equal(original.Version, loaded.Version);
        Assert.Equal(original.Groups.Count, loaded.Groups.Count);
        for (var i = 0; i < original.Groups.Count; i++)
        {
            var a = original.Groups[i];
            var b = loaded.Groups[i];
            Assert.Equal((a.Id, a.Name, a.Kind, a.Mode, a.ManualSpeed, a.Input), (b.Id, b.Name, b.Kind, b.Mode, b.ManualSpeed, b.Input));
            Assert.True(a.Curve.SequenceEqual(b.Curve));
        }
        Assert.Equal(original.Assignments.OrderBy(k => k.Key), loaded.Assignments.OrderBy(k => k.Key));
        Assert.True(original.HandedOver.SequenceEqual(loaded.HandedOver));
        Assert.Equal(original.Lighting, loaded.Lighting);
    }

    [Fact]
    public void Store_UnknownExtraField_Accepted()
    {
        var store = NewStore();
        store.Save(GustSettings.Default);
        var json = File.ReadAllText(Path_);
        File.WriteAllText(Path_, json.Insert(json.LastIndexOf('}'), ",\"futureField\": 1"));
        using (JsonDocument.Parse(File.ReadAllText(Path_))) { }
        var loaded = store.Load();
        Assert.Equal(3, loaded.Groups.Count);
        Assert.True(File.Exists(Path_));
        Assert.Empty(Directory.GetFiles(_dir, "settings.json.corrupt-*"));
    }
}
