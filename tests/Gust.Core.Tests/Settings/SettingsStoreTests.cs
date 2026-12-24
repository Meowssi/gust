using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Fans;
using Gust.Core.Lighting;
using Gust.Core.Logging;
using Gust.Core.Settings;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Settings;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gust-test-" + Guid.NewGuid().ToString("N"));
    private string Path_ => Path.Combine(_dir, "settings.json");

    public SettingsStoreTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private FileLog Log => _log ??= new FileLog(Path.Combine(_dir, "logs"), "gust", "[test]", new FakeClock());
    private FileLog? _log;

    private SettingsStore NewStore() => new(Path_, Log);

    private string LogText() => File.Exists(Log.TodayPath) ? File.ReadAllText(Log.TodayPath) : "";

    private const string V1Text =
        """{"version":1,"mode":"Manual","allManualSpeed":100,"controllerManualSpeeds":{"a":60},"curve":[{"tempC":50,"speedPercent":50},{"tempC":80,"speedPercent":100}],"lighting":{"effect":"Rainbow","color":{"r":255,"g":255,"b":255},"brightnessPercent":100,"speed":2}}""";

    [Fact]
    public async Task Load_FileHeldForAMoment_KeepsTheSettings()
    {
        NewStore().Save(GustSettings.Default with { Lighting = GustSettings.Default.Lighting with { BrightnessPercent = 37 } });
        var held = new FileStream(Path_, FileMode.Open, FileAccess.Read, FileShare.None);
        var release = Task.Run(async () => { await Task.Delay(150); held.Dispose(); });
        Assert.Equal(37, NewStore().Load().Lighting.BrightnessPercent);
        await release;
        Assert.Single(Directory.GetFiles(_dir, "settings.json*"));
    }

    [Fact]
    public void Load_V1File_MigratesAndKeepsOriginal()
    {
        File.WriteAllText(Path_, V1Text);
        var s = NewStore().Load();
        Assert.Equal(60, s.Group("ctrl-1").ManualSpeed);
        Assert.Equal(V1Text, File.ReadAllText(Path.Combine(_dir, "settings.v1.json")));
        Assert.Contains("\"version\": 2", File.ReadAllText(Path_));
        Assert.Contains("Settings moved from v1 to v2; the old file is kept as settings.v1.json", LogText());
    }

    [Fact]
    public void Load_V1File_SecondStart_DoesNotTouchBackup()
    {
        File.WriteAllText(Path_, V1Text);
        NewStore().Load();
        var backup = Path.Combine(_dir, "settings.v1.json");
        var stamp = File.GetLastWriteTimeUtc(backup);
        var bytes = File.ReadAllBytes(backup);
        Thread.Sleep(30);
        var s = NewStore().Load();
        Assert.Equal(60, s.Group("ctrl-1").ManualSpeed);
        Assert.Equal(bytes, File.ReadAllBytes(backup));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(backup));
        Assert.Single(Directory.GetFiles(_dir, "settings.v1*.json"));
    }

    [Fact]
    public void Load_V1File_BackupNameTaken_UsesStampedName()
    {
        File.WriteAllText(Path_, V1Text);
        File.WriteAllText(Path.Combine(_dir, "settings.v1.json"), "old");
        NewStore().Load();
        Assert.Equal("old", File.ReadAllText(Path.Combine(_dir, "settings.v1.json")));
        var stamped = Assert.Single(Directory.GetFiles(_dir, "settings.v1-*.json"));
        Assert.Equal(V1Text, File.ReadAllText(stamped));
    }

    [Fact]
    public void Load_V1File_BackupFails_KeepsV1FileAndRunsMigrated()
    {
        File.WriteAllText(Path_, V1Text);
        Directory.CreateDirectory(Path.Combine(_dir, "settings.v1.json"));
        var s = NewStore().Load();
        Assert.Equal(60, s.Group("ctrl-1").ManualSpeed);
        Assert.Equal(V1Text, File.ReadAllText(Path_));
        Assert.Contains("Could not keep settings.v1.json", LogText());
    }

    [Fact]
    public void Load_V1File_PersistFails_KeepsV1FileAndRunsMigrated()
    {
        File.WriteAllText(Path_, V1Text);
        Directory.CreateDirectory(Path_ + ".tmp"); // the temp write fails
        var s = NewStore().Load();
        Assert.Equal(60, s.Group("ctrl-1").ManualSpeed);
        Assert.Equal(V1Text, File.ReadAllText(Path_));
        Assert.Empty(Directory.GetFiles(_dir, "settings.json.corrupt-*"));
        Assert.Contains("Could not save", LogText());
    }

    [Fact]
    public void Save_BackupFails_Throws()
    {
        File.WriteAllText(Path_, V1Text);
        Directory.CreateDirectory(Path.Combine(_dir, "settings.v1.json"));
        var ex = Assert.Throws<IOException>(() => NewStore().Save(GustSettings.Default));
        Assert.Contains("Could not keep settings.v1.json", ex.Message);
        Assert.Equal(V1Text, File.ReadAllText(Path_));
    }

    [Fact]
    public void Save_OverUnmigratedV1File_BacksUpFirst()
    {
        File.WriteAllText(Path_, V1Text);
        NewStore().Save(GustSettings.Default);
        Assert.Equal(V1Text, File.ReadAllText(Path.Combine(_dir, "settings.v1.json")));
        Assert.Contains("\"version\": 2", File.ReadAllText(Path_));
    }

    [Fact]
    public void Load_InvalidV1File_MovedAsideDefaults()
    {
        File.WriteAllText(Path_, V1Text.Replace("\"allManualSpeed\":100", "\"allManualSpeed\":10"));
        var s = NewStore().Load();
        Assert.Single(Directory.GetFiles(_dir, "settings.json.corrupt-*"));
        Assert.False(File.Exists(Path_));
        Assert.Equal(GustSettings.Default.Groups, s.Groups, GroupComparer);
    }

    [Fact]
    public void Load_FutureVersion_MovedAsideDefaults()
    {
        File.WriteAllText(Path_, V1Text.Replace("\"version\":1", "\"version\":3"));
        var s = NewStore().Load();
        Assert.Single(Directory.GetFiles(_dir, "settings.json.corrupt-*"));
        Assert.False(File.Exists(Path_));
        Assert.Equal(GustSettings.Default.Groups, s.Groups, GroupComparer);
    }

    [Fact]
    public void Load_Missing_ReturnsDefault_Manual100()
    {
        var s = NewStore().Load();
        Assert.Equal(FanMode.Manual, s.Group("case").Mode);
        Assert.Equal(100, s.Group("case").ManualSpeed);
        Assert.Equal(2, s.Version);
    }

    [Fact]
    public void Load_CorruptJson_RenamesAside()
    {
        File.WriteAllText(Path_, "{ not json");
        var s = NewStore().Load();
        Assert.Equal(FanMode.Manual, s.Group("case").Mode);
        Assert.False(File.Exists(Path_));
        Assert.Single(Directory.GetFiles(_dir, "settings.json.corrupt-*"));
    }

    private const string ValidJson =
        """
        {"version":2,"groups":[
         {"id":"case","name":"Case fans","kind":"Case","mode":"Manual","manualSpeed":100,
          "curve":[{"tempC":50,"speedPercent":50},{"tempC":80,"speedPercent":100}],"input":"CpuGpuHotter"},
         {"id":"pump","name":"Pump","kind":"Pump","mode":"Manual","manualSpeed":100,
          "curve":[{"tempC":50,"speedPercent":70},{"tempC":80,"speedPercent":100}],"input":"CpuGpuHotter"},
         {"id":"gpu","name":"Graphics card","kind":"Gpu","mode":"Auto","manualSpeed":100,
          "curve":[{"tempC":50,"speedPercent":40},{"tempC":80,"speedPercent":100}],"input":"Gpu"}],
         "assignments":{"tt|a|1":"case"},"handedOver":[],
         "lighting":{"effect":"Rainbow","color":{"r":255,"g":255,"b":255},"brightnessPercent":100,"speed":2}}
        """;

    private void AssertRenamedAside(string json)
    {
        File.WriteAllText(Path_, json);
        var s = NewStore().Load();
        Assert.Equal(GustSettings.Default.Groups, s.Groups, GroupComparer);
        Assert.Empty(s.Assignments);
        Assert.Equal(GustSettings.Default.Lighting, s.Lighting);
        Assert.False(File.Exists(Path_));
        Assert.Single(Directory.GetFiles(_dir, "settings.json.corrupt-*"));
    }

    private static readonly GroupEq GroupComparer = new();

    private sealed class GroupEq : IEqualityComparer<GroupSettings>
    {
        public bool Equals(GroupSettings? a, GroupSettings? b) =>
            a is not null && b is not null && a.Id == b.Id && a.Name == b.Name && a.Kind == b.Kind && a.Mode == b.Mode
            && a.ManualSpeed == b.ManualSpeed && a.Input == b.Input && a.Curve.SequenceEqual(b.Curve);
        public int GetHashCode(GroupSettings g) => g.Id.GetHashCode();
    }

    [Fact]
    public void Load_ValidJson_IsAccepted()
    {
        File.WriteAllText(Path_, ValidJson);
        var s = NewStore().Load();
        Assert.Equal("case", s.Assignments["tt|a|1"]);
        Assert.True(File.Exists(Path_));
    }

    [Fact]
    public void Load_V1File_RenamesAside() => AssertRenamedAside(ValidJson.Replace("\"version\":2", "\"version\":1"));

    [Fact]
    public void Load_GroupSpeedOutOfRange_RenamesAside() =>
        AssertRenamedAside(ValidJson.Replace("\"manualSpeed\":100", "\"manualSpeed\":29"));

    [Fact]
    public void Load_OnePointCurve_RenamesAside() =>
        AssertRenamedAside(ValidJson.Replace(",{\"tempC\":80,\"speedPercent\":100}", ""));

    [Fact]
    public void Load_EqualCurveTemperatures_RenamesAside() =>
        AssertRenamedAside(ValidJson.Replace("\"tempC\":80", "\"tempC\":50"));

    [Fact]
    public void Load_BrightnessOutOfRange_RenamesAside() =>
        AssertRenamedAside(ValidJson.Replace("\"brightnessPercent\":100", "\"brightnessPercent\":101"));

    [Fact]
    public void Load_UndefinedMode_RenamesAside() =>
        AssertRenamedAside(ValidJson.Replace("\"mode\":\"Auto\"", "\"mode\":7"));

    [Fact]
    public void Load_MissingField_RenamesAside() =>
        AssertRenamedAside(ValidJson.Replace("\"assignments\":{\"tt|a|1\":\"case\"},", ""));

    [Fact]
    public void Load_MissingNestedField_RenamesAside() =>
        AssertRenamedAside(ValidJson.Replace(",\"b\":255", ""));

    [Fact]
    public void Load_NullField_RenamesAside() =>
        AssertRenamedAside(ValidJson.Replace("\"assignments\":{\"tt|a|1\":\"case\"}", "\"assignments\":null"));

    [Fact]
    public void Save_InvalidSettings_ThrowsAndWritesNothing()
    {
        var store = NewStore();
        var bad = GustSettings.Default with { Groups = [.. GustSettings.Default.Groups.Select(g => g.Id == "case" ? g with { ManualSpeed = 5 } : g)] };
        Assert.Throws<ArgumentException>(() => store.Save(bad));
        Assert.False(File.Exists(Path_));
        Assert.False(File.Exists(Path_ + ".tmp"));
    }

    [Fact]
    public void SaveThenLoad_RoundTrips()
    {
        var original = GustSettings.Default with
        {
            Groups = [.. GustSettings.Default.Groups,
                new GroupSettings("loop-1", "Loop", GroupKind.Custom, FanMode.Auto, 60,
                    [new CurvePoint(40, 35), new CurvePoint(70, 70), new CurvePoint(90, 100)], GroupInput.Cpu)],
            Lighting = new LightingSettings(Effect.Wave, new Rgb(10, 20, 30), 55, 3),
        };
        var store = NewStore();
        store.Save(original);
        var loaded = store.Load();
        Assert.Equal(original.Version, loaded.Version);
        Assert.Equal(original.Groups, loaded.Groups, GroupComparer);
        Assert.Equal(original.Lighting, loaded.Lighting);
        Assert.False(File.Exists(Path_ + ".tmp"));
    }

    [Fact]
    public void InMemory_LoadsDefault_SaveValidatesAndWritesNothing()
    {
        var store = SettingsStore.InMemory();
        Assert.Equal(FanMode.Manual, store.Load().Group("case").Mode);
        Assert.Equal(100, store.Load().Group("case").ManualSpeed);
        var auto = GustSettings.Default with { Groups = [.. GustSettings.Default.Groups.Select(g => g.Id == "case" ? g with { Mode = FanMode.Auto } : g)] };
        store.Save(auto);
        var bad = GustSettings.Default with { Groups = [.. GustSettings.Default.Groups.Select(g => g.Id == "case" ? g with { ManualSpeed = 10 } : g)] };
        Assert.Throws<ArgumentException>(() => store.Save(bad));
        Assert.Equal(FanMode.Manual, store.Load().Group("case").Mode); // nothing kept, nothing written
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public void Settings_PieceOneV2FileWithoutField_Loads()
    {
        var text = System.Text.Json.JsonSerializer.Serialize(GustSettings.Default, new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
        });
        var node = System.Text.Json.Nodes.JsonNode.Parse(text)!.AsObject();
        node.Remove("autoCloseApps");
        Assert.DoesNotContain("autoCloseApps", node.ToJsonString());
        File.WriteAllText(Path_, node.ToJsonString());
        var s = NewStore().Load();
        Assert.Empty(Directory.GetFiles(_dir, "settings.json.corrupt-*"));
        Assert.Equal(2, s.Version);
        Assert.Null(s.AutoCloseApps);
        Assert.Empty(s.AutoClose);
    }

    [Fact]
    public void Settings_AutoCloseApps_RoundTrip()
    {
        var store = NewStore();
        store.Save(GustSettings.Default with { AutoCloseApps = ["fancontrol"] });
        Assert.Equal(["fancontrol"], NewStore().Load().AutoClose);
    }

    [Fact]
    public void Settings_UnknownAutoCloseId_Rejected()
    {
        var ok = GustSettings.Default with { AutoCloseApps = ["afterburner"] };
        Assert.Null(SettingsValidator.Validate(ok));
        Assert.Null(SettingsValidator.Validate(GustSettings.Default));
        Assert.Equal("auto-close app 'notepad' is not a known fan app", SettingsValidator.Validate(ok with { AutoCloseApps = ["notepad"] }));
        Assert.NotNull(SettingsValidator.Validate(ok with { AutoCloseApps = [.. Enumerable.Repeat("afterburner", 33)] }));
    }
    /// <summary>Default settings as camel-case JSON, so a test can edit fields the record would not let it write.</summary>
    private static System.Text.Json.Nodes.JsonObject DefaultJson() =>
        System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(GustSettings.Default, new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
        }))!.AsObject();

    [Fact]
    public void Settings_PieceOneFile_NoReleasing_Loads()
    {
        var node = DefaultJson();
        node.Remove("releasing");
        node.Remove("autoCloseApps");
        node["handedOver"] = new System.Text.Json.Nodes.JsonArray("mb|chip|1");
        File.WriteAllText(Path_, node.ToJsonString());
        var s = NewStore().Load();
        Assert.Empty(Directory.GetFiles(_dir, "settings.json.corrupt-*"));
        Assert.Null(s.Releasing);
        Assert.Empty(s.ReleasingKeys);
        Assert.Equal(["mb|chip|1"], s.HandedOver);
    }

    [Fact]
    public void Settings_Releasing_RoundTripAndValidated()
    {
        var store = NewStore();
        store.Save(GustSettings.Default with { Releasing = ["mb|chip|2"] });
        Assert.Equal(["mb|chip|2"], NewStore().Load().ReleasingKeys);

        Assert.Equal("releasing key 'nope' is not a fan key", SettingsValidator.Validate(GustSettings.Default with { Releasing = ["nope"] }));
        Assert.NotNull(SettingsValidator.Validate(GustSettings.Default with { Releasing = [.. Enumerable.Range(1, 257).Select(i => $"mb|chip|{i}")] }));
        Assert.Null(SettingsValidator.Validate(GustSettings.Default with { Releasing = null }));
    }

    [Fact]
    public void Validator_KeyInBoth_HandledOnLoad()
    {
        var both = GustSettings.Default with { HandedOver = ["mb|chip|1"], Releasing = ["mb|chip|1", "mb|chip|2"] };
        Assert.Equal("fan mb|chip|1 is both handed over and being given back", SettingsValidator.Validate(both));
        Assert.Throws<ArgumentException>(() => NewStore().Save(both));

        var node = DefaultJson();
        node["handedOver"] = new System.Text.Json.Nodes.JsonArray("mb|chip|1");
        node["releasing"] = new System.Text.Json.Nodes.JsonArray("mb|chip|1", "mb|chip|2");
        File.WriteAllText(Path_, node.ToJsonString());
        var s = NewStore().Load();
        Assert.Empty(Directory.GetFiles(_dir, "settings.json.corrupt-*"));
        Assert.Equal(["mb|chip|1"], s.HandedOver);   // treated as handed over
        Assert.Equal(["mb|chip|2"], s.ReleasingKeys); // dropped from the releasing list only
    }

    [Fact]
    public void Settings_UnknownAutoCloseId_DroppedOnLoad_NotRejected()
    {
        var node = DefaultJson();
        node["autoCloseApps"] = new System.Text.Json.Nodes.JsonArray("afterburner", "notepad", "old-app");
        node["groups"]![0]!["manualSpeed"] = 55;
        File.WriteAllText(Path_, node.ToJsonString());
        var s = NewStore().Load();
        Assert.Empty(Directory.GetFiles(_dir, "settings.json.corrupt-*"));
        Assert.Equal(55, s.Group("case").ManualSpeed);   // nothing else lost
        Assert.Equal(["afterburner"], s.AutoClose);
        Assert.Equal(1, LogText().Split(Environment.NewLine).Count(l => l.Contains("Settings: dropped unknown auto-close apps notepad, old-app", StringComparison.Ordinal)));
    }
}
