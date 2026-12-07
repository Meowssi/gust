namespace Gust.Core.Devices.Thermaltake;

public static class TtFamilies
{
    public const ushort VendorId = 0x264A;
    public const int PortCount = 5;

    public static (ControllerFamily Family, bool Tested)? Classify(ushort vendorId, ushort productId)
    {
        if (vendorId != VendorId) return null;
        if ((productId >= 0x2260 && productId <= 0x2270) || productId == 0x232B)
            return (ControllerFamily.RiingQuad, productId is 0x2260 or 0x2261);
        if (productId >= 0x2135 && productId <= 0x2145)
            return (ControllerFamily.RiingTrio, productId == 0x2137);
        if (productId >= 0x1FA5 && productId <= 0x1FB5)
            return (ControllerFamily.RiingPlus, false);
        return null;
    }

    /// <summary>
    /// False for the Riing Quad: live (2026-12-05) both Quads froze on the save (<c>32 53</c>), never acked it
    /// even after 5 s, and answered again only after a USB restart. Riing Quad saves are never sent.
    /// </summary>
    public static bool SupportsSave(ControllerFamily f) => f is ControllerFamily.RiingTrio or ControllerFamily.RiingPlus;

    public static int LedsPerPort(ControllerFamily f) => f switch
    {
        ControllerFamily.RiingQuad => 54,
        ControllerFamily.RiingTrio => 54,
        ControllerFamily.RiingPlus => 12,
        ControllerFamily.Motherboard or ControllerFamily.GraphicsCard => 0, // no lighting
        _ => throw new ArgumentOutOfRangeException(nameof(f)),
    };
}
