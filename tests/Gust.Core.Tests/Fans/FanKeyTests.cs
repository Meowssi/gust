using Gust.Core.Fans;
using Xunit;

namespace Gust.Core.Tests.Fans;

public class FanKeyTests
{
    [Fact] public void FanKey_ToString_UsesPipeSeparatedForm()
    {
        var k = new FanKey("tt", @"HID\VID_264A&PID_2260\7&1&0000", 3);
        Assert.Equal(@"tt|HID\VID_264A&PID_2260\7&1&0000|3", k.ToString());
        Assert.True(FanKey.TryParse(k.ToString(), out var back));
        Assert.Equal(k, back);
    }

    [Fact] public void FanKey_DeviceContainingPipeOrColon_RoundTrips()
    {
        var k = new FanKey("mb", "a|b:c", 0);
        Assert.True(FanKey.TryParse(k.ToString(), out var back));
        Assert.Equal(("mb", "a|b:c", 0), (back.Source, back.Device, back.Index));
    }

    [Fact] public void FanKey_TryParse_RejectsMalformedText()
    {
        foreach (var bad in new string?[] { null, "", "tt", "tt|x", "|x|1", "tt||1", "TT|x|1", "toolongsrc|x|1",
                                            "tt|x|-1", "tt|x|+1", "tt|x|a", "tt|x|1 ", "tt|x|01", "tt|x|", "tt|" + new string('d', 200) + "|1" })
            Assert.False(FanKey.TryParse(bad, out _), bad ?? "null");
    }
}
