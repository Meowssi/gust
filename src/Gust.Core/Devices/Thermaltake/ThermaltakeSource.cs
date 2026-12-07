using Gust.Core.Fans;

namespace Gust.Core.Devices.Thermaltake;

/// <summary>The Thermaltake Riing controllers as a fan source: five ports per controller, each read, written and lit.</summary>
public sealed class ThermaltakeSource(IControllerDiscovery discovery, IDeviceRestarter? restarter = null) : IFanSource
{
    private const int MinPercent = 30;
    private readonly IControllerDiscovery _discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));

    public string Id => FanSourceIds.Thermaltake;

    public FanSourceKind Kind => FanSourceKind.UsbController;

    public IReadOnlyList<ControllerInfo> Enumerate() => _discovery.Enumerate();

    public IReadOnlyList<FanDescriptor> DescribeFans(ControllerInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var leds = TtFamilies.LedsPerPort(info.Family);
        var fans = new FanDescriptor[TtFamilies.PortCount];
        for (var port = 1; port <= TtFamilies.PortCount; port++)
            fans[port - 1] = new FanDescriptor(new FanKey(Id, info.Key, port), $"Port {port}",
                FanCapabilities.Read | FanCapabilities.SetSpeed | FanCapabilities.Lighting, MinPercent, leds);
        return fans;
    }

    public IFanController Open(ControllerInfo info, bool sendInit) => _discovery.Open(info, sendInit);

    public bool TryRestartDevice(string deviceKey) => restarter?.Restart(deviceKey) ?? false;
}
