using Gust.Core.Devices;
using Gust.Core.Devices.Thermaltake;
using Gust.Core.Fans;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Devices;

public sealed class ThermaltakeSourceTests
{
    private readonly FakeClock _clock = new();

    private sealed class RecordingRestarter : IDeviceRestarter
    {
        public List<string> Calls { get; } = [];
        public bool Restart(string controllerKey) { Calls.Add(controllerKey); return true; }
    }

    [Fact]
    public void ThermaltakeSource_DescribesFivePortsKeyedByControllerKeyAndPort()
    {
        var quad = FakeDiscovery.Quad("quad-1", 0x2260);
        var source = new ThermaltakeSource(new FakeDiscovery(_clock, quad));

        var fans = source.DescribeFans(quad);

        Assert.Equal("tt", source.Id);
        Assert.Equal(FanSourceKind.UsbController, source.Kind);
        Assert.Equal(5, fans.Count);
        Assert.Equal(["tt|quad-1|1", "tt|quad-1|2", "tt|quad-1|3", "tt|quad-1|4", "tt|quad-1|5"], fans.Select(f => f.Key.ToString()));
        Assert.Equal(["Port 1", "Port 2", "Port 3", "Port 4", "Port 5"], fans.Select(f => f.Name));
        Assert.All(fans, f => Assert.Equal(30, f.MinPercent));
        Assert.All(fans, f => Assert.Equal(FanCapabilities.Read | FanCapabilities.SetSpeed | FanCapabilities.Lighting, f.Capabilities));
    }

    [Fact]
    public void ThermaltakeSource_LedsFollowFamily()
    {
        var quad = FakeDiscovery.Quad("quad-1", 0x2260);
        var trio = FakeDiscovery.Trio("trio-1", 0x2137);
        var plus = new ControllerInfo("plus-1", @"\\?\hid#plus-1", 0x1FA5, ControllerFamily.RiingPlus, false, 65, 65);
        var source = new ThermaltakeSource(new FakeDiscovery(_clock));

        Assert.All(source.DescribeFans(quad), f => Assert.Equal(54, f.Leds));
        Assert.All(source.DescribeFans(trio), f => Assert.Equal(54, f.Leds));
        Assert.All(source.DescribeFans(plus), f => Assert.Equal(12, f.Leds));
    }

    [Fact]
    public void ThermaltakeSource_TryRestartDevice_DelegatesOrReturnsFalse()
    {
        var restarter = new RecordingRestarter();
        IFanSource with = new ThermaltakeSource(new FakeDiscovery(_clock), restarter);
        IFanSource without = new ThermaltakeSource(new FakeDiscovery(_clock));

        Assert.True(with.TryRestartDevice("quad-1"));
        Assert.Equal(["quad-1"], restarter.Calls);
        Assert.False(without.TryRestartDevice("quad-1"));
    }
}
