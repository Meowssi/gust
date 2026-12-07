using Gust.Core.Control;
using Gust.Core.Devices.Thermaltake;
using Gust.Core.Engine;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Settings;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Engine;

public sealed partial class GustEngineTests
{
    [Fact]
    public async Task Protocol_OldTrayCommandsAreNotAppliedByEngine()
    {
        var e = await Started(Manual(40));
        e.Apply(new SetMode(1, FanMode.Auto));
        Assert.Equal(1, LogCount("ERROR Ignored setMode: version 1 is not 7"));
        Assert.Equal(FanMode.Manual, _store.Load().Group("case").Mode);
    }

    [Fact]
    public async Task Protocol_Heartbeat_ControllersAreUsbOnly_SourcesListEverySource()
    {
        _store.Save(GustSettings.Default);
        var mb = new FakeDiscovery(_clock, FakeDiscovery.Quad("mb-chip", 0x2260));
        var e = new GustEngine([new ThermaltakeSource(_discovery), new FakeSource(mb, "mb", FanSourceKind.Motherboard, 3)], _store, _log, _clock);
        await e.StartAsync().WaitAsync(Wait);
        Temps(e);
        await Tick(e);

        var hb = e.BuildHeartbeat();
        Assert.Equal(MessageCodec.ProtocolVersion, hb.V);
        Assert.Equal(["quad-1", "quad-2", "trio-1"], hb.Controllers.Select(c => c.Key));
        Assert.Equal([new HeartbeatSource("tt", 3, true), new HeartbeatSource("mb", 0, true)], hb.Sources); // the board has no handed-over fan: not watched, not counted
    }

    [Fact]
    public async Task Protocol_Heartbeat_LockHeld_StillBuilds()
    {
        var e = await Started(Manual(40));
        using var held = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var holder = new Thread(() =>
        {
            using (e.HoldLockForTest())
            {
                held.Set();
                release.Wait(TimeSpan.FromSeconds(30));
            }
        }) { IsBackground = true };
        holder.Start();
        Assert.True(held.Wait(Wait));
        try
        {
            var hb = await Task.Run(() => e.BuildHeartbeat()).WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(3, hb.Controllers.Count);
            Assert.NotNull(hb.Sources);
        }
        finally
        {
            release.Set();
            Assert.True(holder.Join(Wait));
        }
    }
}
