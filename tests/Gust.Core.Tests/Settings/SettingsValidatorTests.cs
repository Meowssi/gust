using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Lighting;
using Gust.Core.Settings;

namespace Gust.Core.Tests.Settings;

public class SettingsValidatorTests
{
    [Fact]
    public void Speed_Boundaries_29_30_100_101()
    {
        Assert.NotNull(SettingsValidator.ValidateSpeed(29));
        Assert.Null(SettingsValidator.ValidateSpeed(30));
        Assert.Null(SettingsValidator.ValidateSpeed(100));
        Assert.NotNull(SettingsValidator.ValidateSpeed(101));
    }

    [Fact]
    public void Curve_OnePoint_Invalid() =>
        Assert.NotNull(SettingsValidator.ValidateCurve([new CurvePoint(50, 50)]));

    [Fact]
    public void Curve_EqualTemperatures_Invalid() =>
        Assert.NotNull(SettingsValidator.ValidateCurve([new CurvePoint(50, 50), new CurvePoint(50, 80)]));

    [Fact]
    public void Curve_111C_Invalid_110C_Valid()
    {
        Assert.NotNull(SettingsValidator.ValidateCurve([new CurvePoint(50, 50), new CurvePoint(111, 80)]));
        Assert.Null(SettingsValidator.ValidateCurve([new CurvePoint(50, 50), new CurvePoint(110, 80)]));
    }

    [Fact]
    public void Brightness_101_Invalid_100_Valid()
    {
        var ok = new LightingSettings(Effect.Solid, new Rgb(1, 2, 3), 100, 2);
        Assert.Null(SettingsValidator.ValidateLighting(ok));
        Assert.NotNull(SettingsValidator.ValidateLighting(ok with { BrightnessPercent = 101 }));
    }

    [Fact]
    public void LightingSpeed_0_And_5_Invalid()
    {
        var ok = new LightingSettings(Effect.Solid, new Rgb(1, 2, 3), 50, 1);
        Assert.NotNull(SettingsValidator.ValidateLighting(ok with { Speed = 0 }));
        Assert.Null(SettingsValidator.ValidateLighting(ok with { Speed = 4 }));
        Assert.NotNull(SettingsValidator.ValidateLighting(ok with { Speed = 5 }));
    }

    [Fact]
    public void Key_Empty_Invalid()
    {
        Assert.NotNull(SettingsValidator.ValidateKey(""));
        Assert.Null(SettingsValidator.ValidateKey("a"));
        Assert.NotNull(SettingsValidator.ValidateKey(new string('x', 201)));
    }

    private static readonly LightingSettings Red = new(Effect.Solid, new Rgb(255, 0, 0), 100, 1);

    [Fact]
    public void Looks_Valid_Accepted()
    {
        var s = GustSettings.Default with
        {
            GroupLighting = new() { ["pump"] = Red },
            FanLighting = new() { ["tt|quad-1|2"] = Red },
        };
        Assert.Null(SettingsValidator.Validate(s));
    }

    [Fact]
    public void Looks_BadLookOrKey_Refused()
    {
        Assert.Contains("fan look key", SettingsValidator.Validate(GustSettings.Default with { FanLighting = new() { ["not a key"] = Red } }));
        Assert.Contains("look:", SettingsValidator.Validate(GustSettings.Default with { FanLighting = new() { ["tt|quad-1|2"] = Red with { BrightnessPercent = 101 } } }));
        Assert.Contains("look:", SettingsValidator.Validate(GustSettings.Default with { GroupLighting = new() { ["pump"] = null! } }));
        Assert.Contains("unknown group", SettingsValidator.Validate(GustSettings.Default with { GroupLighting = new() { ["gone"] = Red } }));
    }

    [Fact]
    public void Looks_TooMany_Refused()
    {
        var many = Enumerable.Range(1, SettingsValidator.MaxLooks + 1).ToDictionary(i => $"tt|quad-{i}|1", _ => Red);
        Assert.Contains("fan looks", SettingsValidator.Validate(GustSettings.Default with { FanLighting = many }));
    }

    [Fact]
    public void Sanitize_DropsLooksForUnknownGroups_KeepsTheRest()
    {
        var s = GustSettings.Default with { GroupLighting = new() { ["gone"] = Red, ["pump"] = Red } };
        var fixedUp = SettingsValidator.Sanitize(s, out var notes);
        Assert.Equal(["pump"], fixedUp.GroupLooks.Keys);
        Assert.Contains("gone", notes);
        Assert.Null(SettingsValidator.Validate(fixedUp));
    }

    [Fact]
    public void Looks_For_FanThenGroupThenAll()
    {
        var blue = Red with { Color = new Rgb(0, 0, 255) };
        var s = GustSettings.Default with { GroupLighting = new() { ["case"] = blue }, FanLighting = new() { ["tt|q|1"] = Red } };
        Assert.Equal(Red, LightingLooks.For(s, "tt|q|1", "case"));
        Assert.Equal(blue, LightingLooks.For(s, "tt|q|2", "case"));
        Assert.Equal(s.Lighting, LightingLooks.For(s, "tt|q|2", "pump"));
        Assert.Equal(LookSource.Fan, LightingLooks.SourceOf(s, "tt|q|1", "case"));
        Assert.Equal(LookSource.Group, LightingLooks.SourceOf(s, "tt|q|2", "case"));
        Assert.Equal(LookSource.AllFans, LightingLooks.SourceOf(s, "tt|q|2", "pump"));
    }
}
