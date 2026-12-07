using Gust.Core.Fans;

namespace Gust.Core.Tests.Fans;

public sealed class FanAppRulesTests
{
    [Fact]
    public void Running_MatchesCaseInsensitive()
    {
        var running = FanAppRules.Running(["explorer", "MSIAFTERBURNER", "msi center"]);
        Assert.Equal(["afterburner", "msicenter"], running.Select(a => a.Id));
        Assert.Equal(["msicenter"], FanAppRules.Running(["MSI.CentralServer"]).Select(a => a.Id));
        Assert.Empty(FanAppRules.Running(["explorer", "chrome"]));
    }

    [Fact]
    public void Running_KeepsListOrder()
    {
        var running = FanAppRules.Running(["iCUE", "speedfan", "FanControl", "MSIAfterburner"]);
        Assert.Equal(["afterburner", "fancontrol", "speedfan", "icue"], running.Select(a => a.Id));
    }

    [Fact]
    public void ToClose_OnlyAutoCloseIds()
    {
        var running = FanAppRules.Running(["MSIAfterburner", "FanControl", "iCUE"]);
        Assert.Equal(["fancontrol"], FanAppRules.ToClose(running, ["fancontrol", "speedfan"]).Select(a => a.Id));
        Assert.Empty(FanAppRules.ToClose(running, []));
    }

    [Fact]
    public void KnownApps_IdsUnique()
    {
        Assert.Equal(KnownFanApps.All.Count, KnownFanApps.All.Select(a => a.Id).Distinct().Count());
    }
}
