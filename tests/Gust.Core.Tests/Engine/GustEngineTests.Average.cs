using Gust.Core.Devices;
using Gust.Core.Settings;

namespace Gust.Core.Tests.Engine;

/// <summary>Steady temperatures: CPU and GPU are 10 s averages for showing, Auto and the emergency rule (one read per Second()).</summary>
public sealed partial class GustEngineTests
{
    private const string EmergencyAlarm = "ERROR Alarm: Emergency temperature: all fans 100%";

    [Fact]
    public async Task Engine_Average_ShownInStateAndLog()
    {
        var e = await Started(Manual(40));
        Temps(e, 47, 45);
        await Tick(e);
        await Second(e, 57);
        await Second(e, 64);
        await Second(e, 72);
        Assert.Equal(60.0, e.BuildState().CpuC);
        Assert.Equal(60.0, e.LogRow().CpuC);
    }

    [Fact]
    public async Task Engine_SingleSpike_NoEmergency()
    {
        var e = await Started(Manual(40));
        Temps(e, 70, 45);
        await Tick(e);
        for (var t = 1; t <= 10; t++) await Second(e, 70);
        await Second(e, 95);
        AssertPorts(40, RequestPriority.Fan);
        await Second(e, 70);
        AssertPorts(40, RequestPriority.Fan);
        Assert.Equal(0, LogCount(EmergencyAlarm));
    }

    [Fact]
    public async Task Engine_SustainedHeat_TripsWhenAverageReaches90_ClearsBelow80()
    {
        var e = await Started(Manual(40));
        Temps(e, 85, 60);
        await Tick(e); // t = 0
        for (var t = 1; t <= 10; t++) await Second(e, 90, 60);
        AssertPorts(40, RequestPriority.Fan); // t = 10: the t = 0 read of 85 is 10 s old and still counts (89.5)
        await Second(e, 90, 60);              // t = 11: all 90
        AssertPorts(100, RequestPriority.Fan);
        Assert.Equal(1, LogCount(EmergencyAlarm));

        for (var t = 1; t <= 5; t++) await Second(e, 70, 60);
        AssertPorts(100, RequestPriority.Fan); // average still at or above 80
        await Second(e, 70, 60);              // 6th: (5 × 90 + 6 × 70) / 11 = 79.1
        AssertPorts(40, RequestPriority.Fan);
        Assert.Equal(1, LogCount("INFO Alarm cleared: Emergency temperature: all fans 100%"));
    }

    [Fact]
    public async Task Engine_Backstop_TripsAtOnce()
    {
        var e = await Started(Manual(40));
        Temps(e, 50, 45);
        await Tick(e);
        for (var t = 1; t <= 10; t++) await Second(e, 50);
        await Second(e, 100, 60);
        AssertPorts(100, RequestPriority.Fan);
        Assert.Equal(1, LogCount(EmergencyAlarm));
    }

    [Fact]
    public async Task Engine_BackstopTrip_ThenSteady99_NeverDrops()
    {
        // Real cadence: a read every 2 s, a control tick every 1 s.
        var e = await Started(Manual(40));
        Temps(e, 50, 45);
        await Tick(e);
        for (var t = 1; t <= 12; t++) await Second(e, temps: t % 2 == 0, cpu: 50);
        await Second(e, 100, 45); // t = 13: one read at the backstop
        AssertPorts(100, RequestPriority.Fan);
        for (var t = 14; t <= 40; t++)
        {
            await Second(e, temps: t % 2 == 1, cpu: 99);
            AssertPorts(100, RequestPriority.Fan);
        }
        Assert.Equal(1, LogCount(EmergencyAlarm));
    }

    [Fact]
    public async Task Engine_Auto_UsesAverage()
    {
        var e = await Started(Auto());
        Temps(e, 50, 45);
        await Tick(e);
        for (var t = 1; t <= 15; t++) await Second(e, 50);
        AssertPorts(50, RequestPriority.Fan);
        await Second(e, 77); // (10 × 50 + 77) / 11 = 52.5 → 54.2, rounded up to 55%; a raw 77 would be 95%
        AssertPorts(55, RequestPriority.Fan);
    }

    [Fact]
    public async Task Engine_HungWhileHot_NoDipBefore100()
    {
        var e = await Started(Manual(40));
        Temps(e, 50, 45);
        await Tick(e); // t = 0: 40% (a Fan write, so the emergency's own 100% shows below)
        for (var t = 1; t <= 15; t++) await Second(e, 95, 60);
        AssertPorts(100, RequestPriority.Fan);
        for (var t = 1; t <= 12; t++)
        {
            await Second(e, temps: false);
            AssertPorts(100, RequestPriority.Fan);
        }
        Assert.Contains("CPU temperature not read for 12 s", e.BuildState().Alarms);
        Assert.Null(e.BuildState().CpuC); // the average is empty once every read is older than 10 s
    }

    [Fact]
    public async Task Engine_HungWhileHot_ThenRecoversAt85_StaysAt100UntilBelow80()
    {
        var e = await Started(Manual(40));
        Temps(e, 50, 45);
        await Tick(e);
        for (var t = 1; t <= 15; t++) await Second(e, 95, 60); // emergency
        for (var t = 1; t <= 12; t++) await Second(e, temps: false); // hung: the averages empty out
        for (var t = 1; t <= 45; t++) await Second(e, 85, 60); // back, in the 80-90 band, past the 30 s recovery
        AssertPorts(100, RequestPriority.Fan);
        Assert.Contains("Emergency temperature: all fans 100%", e.BuildState().Alarms);

        for (var t = 1; t <= 11; t++) await Second(e, 70, 60); // below 80: clears
        AssertPorts(40, RequestPriority.Fan);
    }

    [Fact]
    public async Task Engine_Resume_ForgetsHotWindow()
    {
        var e = await Started(Manual(40));
        Temps(e, 50, 45);
        await Tick(e); // t = 0: 40%
        for (var t = 1; t <= 15; t++) await Second(e, 95, 60);
        AssertPorts(100, RequestPriority.Fan);

        await e.OnResumeAsync().WaitAsync(Wait);
        await Second(e, 70, 60); // the reads of 95 from before sleep no longer count
        AssertPorts(40, RequestPriority.Fan);
        Assert.Equal(70.0, e.BuildState().CpuC);
    }
}
