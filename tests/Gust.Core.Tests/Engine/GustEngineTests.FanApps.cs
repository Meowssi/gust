using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Settings;

namespace Gust.Core.Tests.Engine;

public sealed partial class GustEngineTests
{
    private static KnownFanApp App(string id) => KnownFanApps.Find(id)!;

    [Fact]
    public void Engine_CloseFanApp_QueuedOnce()
    {
        var e = NewEngine(Manual(70));
        e.Apply(new CloseFanApp(Pv, "afterburner"));
        e.Apply(new CloseFanApp(Pv, "afterburner")); // asked twice: closed once
        e.Apply(new CloseFanApp(Pv, "fancontrol"));
        Assert.Equal(["afterburner", "fancontrol"], e.TakeFanAppCloses());
        Assert.Empty(e.TakeFanAppCloses());
        Assert.Empty(e.AutoCloseFanApps); // asking once never turns on "always"
        Assert.Empty(e.BuildState().FanApps);
    }

    [Fact]
    public void Engine_CloseFanApp_UnknownId_Ignored()
    {
        var e = NewEngine(Manual(70));
        e.Apply(new CloseFanApp(Pv, "notepad"));
        Assert.Empty(e.TakeFanAppCloses());
        Assert.Equal(1, LogCount("ERROR Ignored closeFanApp: unknown fan app"));
    }

    [Fact]
    public void Engine_State_ListsRunningAndAutoClose()
    {
        var e = NewEngine(Manual(70));
        Assert.Empty(e.BuildState().FanApps);

        e.SetRunningFanApps([App("afterburner"), App("speedfan")]);
        e.Apply(new SetFanAppAutoClose(Pv, "speedfan", true));
        e.Apply(new SetFanAppAutoClose(Pv, "icue", true)); // not running, but set to close
        var apps = e.BuildState().FanApps;
        Assert.Equal(
            [new FanAppState("afterburner", "MSI Afterburner", true, false), new FanAppState("speedfan", "SpeedFan", true, true), new FanAppState("icue", "Corsair iCUE", false, true)],
            apps);
        Assert.Equal(["speedfan", "icue"], e.AutoCloseFanApps.OrderBy(i => i == "icue"));

        e.Apply(new SetFanAppAutoClose(Pv, "icue", false));
        e.SetRunningFanApps([]);
        Assert.Equal([new FanAppState("speedfan", "SpeedFan", false, true)], e.BuildState().FanApps);
    }

    [Fact]
    public void Engine_SetFanAppAutoClose_Saved()
    {
        var e = NewEngine(Manual(70));
        e.Apply(new SetFanAppAutoClose(Pv, "fancontrol", true));
        e.Apply(new SetFanAppAutoClose(Pv, "fancontrol", true)); // again: no duplicate
        Assert.Equal(["fancontrol"], _store.Load().AutoClose);
        e.Apply(new SetFanAppAutoClose(Pv, "fancontrol", false));
        Assert.Empty(_store.Load().AutoClose);
    }
}
