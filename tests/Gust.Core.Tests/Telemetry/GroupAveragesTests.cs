using Gust.Core.Control;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Telemetry;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Telemetry;

public class GroupAveragesTests
{
    private static State With(params ControllerState[] controllers)
    {
        var s = TestStates.Basic();
        return s with
        {
            Controllers = controllers,
            Groups =
            [
                TestStates.Group("case", "Case fans", GroupKind.Case, FanMode.Manual, 70, "tt|q1|1", "tt|q1|2", "tt|q1|3", "tt|q1|4"),
                TestStates.Group("pump", "Pump", GroupKind.Pump, FanMode.Manual, 100, "tt|q2|1"),
                TestStates.Group("gpu", "Graphics card", GroupKind.Gpu, FanMode.Manual, 70),
            ],
        };
    }

    [Fact]
    public void From_AveragesPresentFansWithReadings_SkippingNoFanAndMissingRpm()
    {
        var s = With(TestStates.Controller("q1",
            TestStates.Port(1, 1000), TestStates.Port(2, 1502), TestStates.Port(3, 0, noFan: true), TestStates.Port(4, null)));
        var avg = GroupAverages.From(s);
        Assert.Equal(1251, avg["case"]); // (1000 + 1502) / 2
        Assert.Equal(0, avg["pump"]); // its controller is not there
        Assert.Equal(0, avg["gpu"]); // no fans
    }

    [Fact]
    public void From_GoneController_Counts0()
    {
        var gone = TestStates.Controller("q2", TestStates.Port(1, 2000)) with { Gone = true };
        Assert.Equal(0, GroupAverages.From(With(gone))["pump"]);
    }

    [Fact]
    public void From_EveryGroupHasAnEntry()
    {
        var avg = GroupAverages.From(With());
        Assert.True(avg.ContainsKey("case") && avg.ContainsKey("pump") && avg.ContainsKey("gpu"));
        Assert.Equal(3, avg.Count);
    }
}
