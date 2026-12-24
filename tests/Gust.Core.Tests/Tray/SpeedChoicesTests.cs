using Gust.Core.Control;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Settings;
using Gust.Core.Tests.Fakes;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Tray;

public class SpeedChoicesTests
{
    public static TheoryData<SpeedChoice> Choices => [.. SpeedChoices.All];

    [Fact]
    public void Curves_KeepTheFloor_AndReachFullBeforeAnEmergency()
    {
        foreach (var choice in SpeedChoices.All)
        {
            if (SpeedChoices.Curve(choice) is not { } curve) { Assert.Equal(SpeedChoice.Full, choice); continue; }
            Assert.Null(SettingsValidator.ValidateCurve(curve, FanFloors.Case));
            Assert.Equal(100, curve[^1].SpeedPercent);
            Assert.True(curve[^1].TempC < Math.Min(EmergencyRule.TripCpu, EmergencyRule.TripGpu));
        }
        Assert.Equal([30, 50, 70], SpeedChoices.All.Where(c => c != SpeedChoice.Full).Select(c => SpeedChoices.Curve(c)![0].SpeedPercent));
    }

    [Theory]
    [MemberData(nameof(Choices))]
    public void Speed_ReplacesWhateverWasThere_AndShowsAsChosen(SpeedChoice choice)
    {
        var old = TestStates.AddGroup(TestStates.Basic() with { MaxNow = true }, TestStates.Group("ctrl-1", "Controller 1", GroupKind.Custom, FanMode.Auto, 40, "tt|quad-2|1"));
        old = TestStates.WithGroup(old, "ctrl-1", g => g with { Input = GroupInput.Gpu, Curve = [new CurvePoint(20, 35), new CurvePoint(90, 60)] });
        old = TestStates.WithGroup(old, "pump", g => g with { Mode = FanMode.Auto, ManualSpeed = 80 });
        var now = TestStates.WithSpeed(old, choice);
        Assert.False(now.MaxNow);
        Assert.Equal(choice, SpeedChoices.Current(now));
        Assert.Contains(now.Groups, g => g is { Id: "pump", Mode: FanMode.Manual, ManualSpeed: 100 });
        Assert.All(now.Groups, g => Assert.True(SpeedChoices.Has(g, choice))); // a group without fans too
    }

    [Theory]
    [MemberData(nameof(Choices))]
    public void Speed_ValuesBeforeMode_NeverBelowAFloor(SpeedChoice choice)
    {
        var s = TestStates.Basic();
        foreach (var byGroup in TrayCommands.Speed(s, choice).GroupBy(c => c switch
                 { SetGroupCurve x => x.GroupId, SetGroupInput x => x.GroupId, SetGroupManual x => x.GroupId, SetGroupMode x => x.GroupId, _ => "?" }))
        {
            Assert.IsType<SetGroupMode>(byGroup.Last());
            var floor = s.Groups.Single(g => g.Id == byGroup.Key).FloorPercent;
            foreach (var curve in byGroup.OfType<SetGroupCurve>()) Assert.Null(SettingsValidator.ValidateCurve(curve.Points, floor));
            foreach (var manual in byGroup.OfType<SetGroupManual>()) Assert.Equal(100, manual.Percent);
        }
    }

    [Fact]
    public void Speed_IsSentAgain_WhenTheStateAlreadyShowsIt()
    {
        // Quiet then Full within a second: the state still says Full, but Quiet is on its way, so Full must be sent.
        var full = TestStates.WithSpeed(TestStates.Basic(), SpeedChoice.Full);
        Assert.NotEmpty(TrayCommands.Speed(full, SpeedChoice.Full));
        Assert.Throws<ArgumentOutOfRangeException>(() => TrayCommands.Speed(full, (SpeedChoice)9));
    }

    [Fact]
    public void Current_NullForSpeedsFromAnOlderGust()
    {
        Assert.Null(SpeedChoices.Current(TestStates.Basic())); // Manual 70%
        var quiet = TestStates.WithSpeed(TestStates.Basic(), SpeedChoice.Quiet);
        Assert.Null(SpeedChoices.Current(TestStates.WithGroup(quiet, "case", g => g with { Input = GroupInput.Cpu })));
        Assert.Null(SpeedChoices.Current(TestStates.WithGroup(quiet, "pump", g => g with { ManualSpeed = 80 })));
        // A graphics card group Gust runs nothing in does not count.
        Assert.Equal(SpeedChoice.Quiet, SpeedChoices.Current(TestStates.WithGroup(quiet, "gpu", g => g with { Mode = FanMode.Manual })));
    }

    [Fact]
    public void FreshInstall_IsFull()
    {
        var s = TestStates.Basic();
        s = s with { Groups = [.. GustSettings.Default.Groups.Select(g => new GroupState(g.Id, g.Name, g.Kind, g.Mode, g.ManualSpeed, g.Curve, g.Input, FanFloors.For(g.Kind), 100, false, []))] };
        Assert.Equal(SpeedChoice.Full, SpeedChoices.Current(s));
    }

    [Fact]
    public void HandingOverACardFan_BringsItsGroupInLineFirst()
    {
        const string fan = "gpu|card|1";
        var s = TestStates.WithSpeed(TestStates.Basic(), SpeedChoice.Cool);
        s = TestStates.Wire(TestStates.WithGroup(s, "gpu", g => g with { Mode = FanMode.Manual, FanKeys = [fan] }), fan);
        s = s with { Controllers = [.. s.Controllers.Select(c => c with { Source = FanSourceIds.GraphicsCard })] };
        foreach (var commands in new[] { TrayCommands.HandOver(s, fan, true), TrayCommands.HandOverAll(s, []) })
        {
            Assert.Equal(new SetHandedOver(MessageCodec.ProtocolVersion, fan, true), commands[^1]);
            Assert.Equal(new SetGroupMode(MessageCodec.ProtocolVersion, "gpu", FanMode.Auto), commands[^2]);
        }
        // Speeds from an older Gust stay as they are.
        Assert.Single(TrayCommands.HandOver(TestStates.WithGroup(s, "case", g => g with { Mode = FanMode.Manual }), fan, true));
    }

    [Fact]
    public void Texts()
    {
        Assert.Equal("Quiet: 30% up to 60°, then faster as your PC gets hotter. 100% from 80°.", SpeedChoices.Explain(SpeedChoice.Quiet));
        Assert.Equal("Always 100%", SpeedChoices.Hint(SpeedChoice.Full));
        Assert.Equal("Gust is not controlling any fan yet. Switch fans on under Fans.", SpeedChoices.Now(TestStates.Basic()));

        var s = TestStates.Wire(TestStates.WithGroup(TestStates.Basic() with { CpuC = 72.4, GpuC = 47 }, "case", g => g with { FanKeys = ["tt|quad-1|1"] }));
        Assert.Equal("Now: CPU 72°, fans at 70%.", SpeedChoices.Now(s));
        Assert.Equal("Now: Graphics card 80°, fans at 70%.", SpeedChoices.Now(s with { GpuC = 80 }));
        Assert.Equal("Now: Graphics card 47°, fans at 70%.", SpeedChoices.Now(s with { CpuC = null }));
        Assert.Equal("Now: fans at 70%.", SpeedChoices.Now(s with { CpuC = null, GpuC = double.NaN }));
        Assert.Equal("No temperature reading, so fans at 100% to be safe.",
            SpeedChoices.Now(TestStates.WithGroup(s, "case", g => g with { InputMissing = true, TargetPercent = 100 })));
    }
}
