using Gust.Core.Devices;

namespace Gust.Core.Fans;

public enum FanSourceKind { UsbController, Motherboard, GraphicsCard }

/// <summary>
/// One place fans come from (a USB controller family, the motherboard chip, the graphics card). The engine
/// lists devices from every source, opens them, and reads or writes the fans each one describes. Only a fan with
/// <see cref="FanCapabilities.SetSpeed"/> is ever written, and only when it is a <see cref="FanSourceKind.UsbController"/>
/// fan or one the user handed over to Gust; every other fan is read and left alone.
/// </summary>
public interface IFanSource
{
    /// <summary>One of <see cref="FanSourceIds"/>.</summary>
    string Id { get; }

    FanSourceKind Kind { get; }

    /// <summary>The devices present now. May throw; the caller catches.</summary>
    IReadOnlyList<ControllerInfo> Enumerate();

    /// <summary>
    /// The fans of one device. Must be pure: no device I/O (it runs under the engine lock). Must not return null entries.
    /// </summary>
    IReadOnlyList<FanDescriptor> DescribeFans(ControllerInfo device);

    /// <summary>Opens the device. Throws <see cref="IOException"/> when it cannot be opened; the caller catches.</summary>
    IFanController Open(ControllerInfo device, bool sendInit);

    /// <summary>Restarts the device (USB only), like Device Manager's disable and enable. Blocking; true on success.</summary>
    bool TryRestartDevice(string deviceKey) => false;
}
