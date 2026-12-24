using Gust.Core.Control;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Tests.Fakes;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Tray;

public class GroupViewTests
{
    [Fact]
    public void Rows_CaseAlways_OthersOnlyWithFans()
    {
        var s = TestStates.Basic();
        Assert.Equal(["case"], GroupView.Rows(s).Select(r => r.Group.Id));

        var withPump = TestStates.Wire(TestStates.WithGroup(s, "pump", g => g with { FanKeys = ["tt|quad-1|1", "tt|quad-1|2"] }));
        Assert.Equal(["case", "pump"], GroupView.Rows(withPump).Select(r => r.Group.Id));
    }

    [Fact]
    public void Rows_AverageRpmAndFanCount()
    {
        var s = TestStates.Basic() with
        {
            Groups = [TestStates.Group("case", "Case fans", GroupKind.Case, FanMode.Manual, 70, "tt|quad-1|1", "tt|quad-1|2", "tt|quad-1|3")],
            Controllers = [TestStates.Controller("quad-1", TestStates.Port(1, 1500), TestStates.Port(2, 1700), TestStates.Port(3, 0, noFan: true))],
        };
        var row = Assert.Single(GroupView.Rows(s));
        Assert.Equal(3, row.FanCount);
        Assert.Equal(1600, row.AverageRpm);

        var none = GroupView.Rows(TestStates.Basic())[0];
        Assert.Null(none.AverageRpm);
    }

    [Fact]
    public void FanSpeeds_LeaveOutThePumpStoppedFansAndLostControllers()
    {
        var s = TestStates.Basic() with
        {
            Groups = [TestStates.Group("pump", "Pump", GroupKind.Pump, FanMode.Manual, 100, "tt|quad-1|4")],
            Controllers =
            [
                TestStates.Controller("quad-1", TestStates.Port(1, 1000), TestStates.Port(2, 0), TestStates.Port(3, 900, noFan: true), TestStates.Port(4, 3000)),
                TestStates.Controller("quad-2", TestStates.Port(1, 1200)),
                TestStates.Controller("quad-3", TestStates.Port(1, 800)) with { Gone = true },
                TestStates.Controller("quad-4", TestStates.Port(1, 700)) with { Stuck = true },
            ],
        };
        Assert.Equal([1000, 1200], GroupView.FanSpeeds(s));
    }

    [Fact]
    public void RunsAny_OnlyWhenGustRunsOneOfTheGroupsFans()
    {
        var left = TestStates.Port(1, 900) with { Controlled = false };
        var releasing = TestStates.Port(2, 900) with { Releasing = true };
        var group = TestStates.Group("gpu", "Graphics card", GroupKind.Gpu, FanMode.Auto, 70, "tt|card|1", "tt|card|2");
        var s = TestStates.Basic() with { Groups = [group], Controllers = [TestStates.Controller("card", left, releasing)] };
        Assert.False(StateView.RunsAny(s, group));

        var run = s with { Controllers = [TestStates.Controller("card", TestStates.Port(1, 900), releasing)] };
        Assert.True(StateView.RunsAny(run, group));
    }

    [Fact]
    public void InputText_NamesAllThree()
    {
        Assert.Equal("CPU", GroupView.InputText(GroupInput.Cpu));
        Assert.Equal("Graphics card", GroupView.InputText(GroupInput.Gpu));
        Assert.Equal("Hotter of CPU and graphics card", GroupView.InputText(GroupInput.CpuGpuHotter));
    }
}
