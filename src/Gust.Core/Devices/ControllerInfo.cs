namespace Gust.Core.Devices;

public enum ControllerFamily { RiingQuad, RiingTrio, RiingPlus, Motherboard, GraphicsCard }

/// <param name="Key">The device instance id.</param>
public sealed record ControllerInfo(
    string Key,
    string DevicePath,
    ushort ProductId,
    ControllerFamily Family,
    bool Tested,
    int OutputReportLength,
    int InputReportLength);

public readonly record struct FanReading(int Port, int SpeedPercent, int Rpm);
