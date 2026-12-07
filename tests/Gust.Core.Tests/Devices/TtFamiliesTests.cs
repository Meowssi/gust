using Gust.Core.Devices;
using Gust.Core.Devices.Thermaltake;
using Xunit;

namespace Gust.Core.Tests.Devices;

public class TtFamiliesTests
{
    [Fact]
    public void Classify()
    {
        const ushort V = TtFamilies.VendorId;
        Assert.Equal((ControllerFamily.RiingQuad, true), TtFamilies.Classify(V, 0x2260));
        Assert.Equal((ControllerFamily.RiingQuad, true), TtFamilies.Classify(V, 0x2261));
        foreach (ushort p in new ushort[] { 0x2265, 0x2270, 0x232B })
            Assert.Equal((ControllerFamily.RiingQuad, false), TtFamilies.Classify(V, p));
        Assert.Equal((ControllerFamily.RiingTrio, true), TtFamilies.Classify(V, 0x2137));
        foreach (ushort p in new ushort[] { 0x2135, 0x2145 })
            Assert.Equal((ControllerFamily.RiingTrio, false), TtFamilies.Classify(V, p));
        foreach (ushort p in new ushort[] { 0x1FA5, 0x1FB5 })
            Assert.Equal((ControllerFamily.RiingPlus, false), TtFamilies.Classify(V, p));
        foreach (ushort p in new ushort[] { 0x2271, 0x1FB6, 0x2146 })
            Assert.Null(TtFamilies.Classify(V, p));
        Assert.Null(TtFamilies.Classify(0x1234, 0x2260));
    }

    [Fact]
    public void LedsPerPort()
    {
        Assert.Equal(54, TtFamilies.LedsPerPort(ControllerFamily.RiingQuad));
        Assert.Equal(54, TtFamilies.LedsPerPort(ControllerFamily.RiingTrio));
        Assert.Equal(12, TtFamilies.LedsPerPort(ControllerFamily.RiingPlus));
    }

    [Fact]
    public void SupportsSave_OnlyTrioAndPlus()
    {
        Assert.True(TtFamilies.SupportsSave(ControllerFamily.RiingTrio));
        Assert.True(TtFamilies.SupportsSave(ControllerFamily.RiingPlus));
        Assert.False(TtFamilies.SupportsSave(ControllerFamily.RiingQuad));
        Assert.False(TtFamilies.SupportsSave(ControllerFamily.Motherboard));
    }
}
