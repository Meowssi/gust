using Gust.Core.Control;

namespace Gust.Core.Tests.Control;

public class GroupPolicyTests
{
    [Fact]
    public void GroupPolicy_Manual_UsesManualSpeed() =>
        Assert.Equal(40, GroupPolicy.Speed(new(FanMode.Manual, 40, null, false, 30)));

    [Fact]
    public void GroupPolicy_Manual_BelowFloor_RaisedToFloor() =>
        Assert.Equal(30, GroupPolicy.Speed(new(FanMode.Manual, 20, null, false, 30)));

    [Fact]
    public void GroupPolicy_Manual_Above100_ClampedTo100() =>
        Assert.Equal(100, GroupPolicy.Speed(new(FanMode.Manual, 150, null, false, 30)));

    [Fact]
    public void GroupPolicy_Auto_RaisedToFloor()
    {
        Assert.Equal(70, GroupPolicy.Speed(new(FanMode.Auto, 100, 50, false, 70)));
        Assert.Equal(80, GroupPolicy.Speed(new(FanMode.Auto, 100, 80, false, 70)));
    }

    [Fact]
    public void GroupPolicy_Auto_NoCurveSpeed_Is100() =>
        Assert.Equal(100, GroupPolicy.Speed(new(FanMode.Auto, 40, null, false, 30)));

    [Fact]
    public void GroupPolicy_Auto_InputMissing_Is100() =>
        Assert.Equal(100, GroupPolicy.Speed(new(FanMode.Auto, 40, 35, true, 30)));

    [Fact]
    public void GroupPolicy_Manual_InputMissing_Ignored() =>
        Assert.Equal(40, GroupPolicy.Speed(new(FanMode.Manual, 40, null, true, 30)));

    [Fact]
    public void GroupPolicy_FanSpeed_ClampsToFanFloorAnd100()
    {
        Assert.Equal(45, GroupPolicy.FanSpeed(30, 45));
        Assert.Equal(60, GroupPolicy.FanSpeed(60, 45));
        Assert.Equal(100, GroupPolicy.FanSpeed(200, 30));
    }
}
