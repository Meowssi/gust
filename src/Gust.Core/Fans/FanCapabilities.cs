namespace Gust.Core.Fans;

[Flags]
public enum FanCapabilities
{
    None = 0,
    Read = 1,
    SetSpeed = 2,
    ReleaseToHardware = 4,
    Lighting = 8,
}
