namespace Gust.Core.Devices;

/// <summary>
/// Restarts the USB device behind a controller (by its HID key), like Device Manager's disable and enable.
/// Used only when a stuck controller still refuses writes on a fresh handle. Blocking; true on success.
/// </summary>
public interface IDeviceRestarter
{
    bool Restart(string controllerKey);
}
