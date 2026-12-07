using Gust.Core.Control;

namespace Gust.Core.Tests.Control;

public class SpeedPolicyTests
{
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    private static PolicyInput Manual40(params string[] present) => new(
        MaxNow: false,
        EmergencyActive: false,
        AllFansFailSafe: false,
        Latched: false,
        TrayHold: false,
        PipeHold: false,
        GoneWithFans: None,
        Stuck: None,
        NotObeying: None,
        PresentKeys: present.Length == 0 ? ["2260", "2261"] : present,
        StuckMeansAllFans: None);

    private static void AssertAll100(PolicyInput i, string reasonStart)
    {
        var d = SpeedPolicy.ForcedFull(i);
        Assert.Equal(i.PresentKeys.Count, d.Count);
        foreach (var k in i.PresentKeys) Assert.Contains(k, d);
        Assert.StartsWith(reasonStart, SpeedPolicy.Reason(i, "Manual"));
    }

    [Fact]
    public void AllFans_Latched() => AssertAll100(Manual40() with { Latched = true }, "Latched");

    [Fact]
    public void AllFans_FailSafe() => AssertAll100(Manual40() with { AllFansFailSafe = true }, "Fail-safe");

    [Fact]
    public void AllFans_Emergency() => AssertAll100(Manual40() with { EmergencyActive = true }, "Emergency");

    [Fact]
    public void AllFans_MaxNow() => AssertAll100(Manual40() with { MaxNow = true }, "Max now");

    [Fact]
    public void AllFans_TrayHold() => AssertAll100(Manual40() with { TrayHold = true }, "Tray hold");

    [Fact]
    public void AllFans_PipeHold() => AssertAll100(Manual40() with { PipeHold = true }, "Pipe hold");

    [Fact]
    public void AllFans_GoneWithFans() =>
        AssertAll100(Manual40() with { GoneWithFans = new HashSet<string> { "2262" } }, "Controller gone");

    [Fact]
    public void SpeedPolicy_StuckNonUsb_IsAllFansCause()
    {
        var i = Manual40("2260", "2261", "mb-b", "mb-a") with
        {
            Stuck = new HashSet<string> { "mb-b", "mb-a" },
            StuckMeansAllFans = new HashSet<string> { "mb-a", "mb-b", "gpu-x" },
        };
        AssertAll100(i, "Fan source not answering");
        Assert.Equal("Fan source not answering: mb-a, mb-b", SpeedPolicy.Reason(i, "Manual"));

        // After the gone-with-fans cause.
        var gone = i with { GoneWithFans = new HashSet<string> { "2262" } };
        Assert.StartsWith("Controller gone with fans running", SpeedPolicy.Reason(gone, "Manual"));
    }

    [Fact]
    public void SpeedPolicy_StuckUsb_StillPerController()
    {
        var i = Manual40("2260", "2261", "mb-a") with
        {
            Stuck = new HashSet<string> { "2260" },
            StuckMeansAllFans = new HashSet<string> { "mb-a" }, // watched but not stuck
        };
        Assert.Equal(new HashSet<string> { "2260" }, SpeedPolicy.ForcedFull(i));
        Assert.Equal("Manual; 100% for controller 2260 (stuck or not obeying)", SpeedPolicy.Reason(i, "Manual"));
    }

    [Fact]
    public void NoCause_NothingForced_ReasonIsModeText()
    {
        var i = Manual40();
        Assert.Empty(SpeedPolicy.ForcedFull(i));
        Assert.Equal("Manual", SpeedPolicy.Reason(i, "Manual"));
        Assert.Equal("Auto", SpeedPolicy.Reason(i, "Auto"));
    }

    [Fact]
    public void StuckOrNotObeying_OnlyThatController100()
    {
        var i = Manual40("2260", "2261", "2262") with
        {
            Stuck = new HashSet<string> { "2260" },
            NotObeying = new HashSet<string> { "2261" },
        };
        var d = SpeedPolicy.ForcedFull(i);
        Assert.Contains("2260", d);
        Assert.Contains("2261", d);
        Assert.DoesNotContain("2262", d);
        Assert.Equal("Manual; 100% for controller 2260, 2261 (stuck or not obeying)", SpeedPolicy.Reason(i, "Manual"));
    }

    [Fact]
    public void ForcedFull_OnlyPresentKeys()
    {
        var i = Manual40("2260") with { Stuck = new HashSet<string> { "9999" } };
        Assert.Empty(SpeedPolicy.ForcedFull(i));
    }
}
