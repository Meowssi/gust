using Gust.Core.Devices;
using Gust.Core.Devices.Thermaltake;
using Xunit;

namespace Gust.Core.Tests.Devices;

public class TtProtocolTests
{
    private static byte[] B(string hex) =>
        hex.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(h => Convert.ToByte(h, 16)).ToArray();

    private static void AssertStarts(string hex, byte[] actual)
    {
        var expected = B(hex);
        Assert.Equal(expected, actual.Take(expected.Length).ToArray());
    }

    [Fact]
    public void ReadFan_Bytes()
    {
        var r = TtProtocol.ReadFan(3, 193);
        Assert.Equal(193, r.Length);
        AssertStarts("00 33 51 03", r);
        Assert.All(r.Skip(4), b => Assert.Equal(0, b));
    }

    [Fact]
    public void SetSpeed_Bytes()
    {
        var r = TtProtocol.SetSpeed(2, 70, 193);
        Assert.Equal(193, r.Length);
        AssertStarts("00 32 51 02 01 46", r);
        Assert.All(r.Skip(6), b => Assert.Equal(0, b));
    }

    [Fact]
    public void SetSpeed_RejectsOutOfRange()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TtProtocol.SetSpeed(1, -1, 193));
        Assert.Throws<ArgumentOutOfRangeException>(() => TtProtocol.SetSpeed(1, 101, 193));
        Assert.Throws<ArgumentOutOfRangeException>(() => TtProtocol.SetSpeed(0, 50, 193));
        Assert.Throws<ArgumentOutOfRangeException>(() => TtProtocol.SetSpeed(6, 50, 193));
    }

    [Fact]
    public void Init_And_Save_Bytes()
    {
        AssertStarts("00 FE 33", TtProtocol.Init(65));
        AssertStarts("00 32 53", TtProtocol.Save(65));
        Assert.Equal(65, TtProtocol.Init(65).Length);
        Assert.Equal(65, TtProtocol.Save(65).Length);
    }

    [Fact]
    public void QuadLighting_GrbOrderAndHeader()
    {
        var r = TtProtocol.QuadLighting(1, new[] { new Rgb(1, 2, 3) }, 193);
        Assert.Equal(193, r.Length);
        AssertStarts("00 32 52 01 24 02 01 03", r);
        Assert.Equal(193, TtProtocol.QuadLighting(1, new Rgb[54], 193).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => TtProtocol.QuadLighting(1, new Rgb[63], 193));
    }

    [Fact]
    public void TrioLighting_Chunks()
    {
        var leds = new Rgb[54];
        for (int i = 0; i < 54; i++) leds[i] = new Rgb((byte)(i + 1), 0, 0);
        var chunks = TtProtocol.TrioLighting(2, leds, 65);
        Assert.Equal(3, chunks.Count);
        for (int n = 1; n <= 3; n++)
        {
            Assert.Equal(65, chunks[n - 1].Length);
            AssertStarts($"00 32 52 02 24 03 {n:X2} 00", chunks[n - 1]);
        }
        // chunk 1 = LEDs 0-18: GRB, so R is the second byte of each triple
        Assert.Equal(1, chunks[0][9]);
        Assert.Equal(19, chunks[0][8 + 18 * 3 + 1]);
        // chunk 3 = LEDs 38-53, then zeros
        Assert.Equal(39, chunks[2][9]);
        Assert.Equal(54, chunks[2][8 + 15 * 3 + 1]);
        Assert.All(chunks[2].Skip(8 + 16 * 3), b => Assert.Equal(0, b));
    }

    [Fact]
    public void PlusLighting_Header()
    {
        var r = TtProtocol.PlusLighting(4, new[] { new Rgb(1, 2, 3) }, 193);
        AssertStarts("00 32 52 04 18", r);
    }

    [Fact]
    public void ParseFanReply_Fixtures()
    {
        string[] q1 = { "00 33 51 01 FF 64 B7 06", "00 33 51 02 FF 64 8D 06", "00 33 51 03 FF 64 73 06", "00 33 51 04 FF 64 2E 06", "00 33 51 05 FF 64 5E 06" };
        string[] q2 = { "00 33 51 01 FF 64 B8 06", "00 33 51 02 FF 64 97 06", "00 33 51 03 FF 64 85 06", "00 33 51 04 FF 64 F9 05", "00 33 51 05 FF 64 AB 06" };
        foreach (var set in new[] { q1, q2 })
            for (int i = 0; i < 5; i++)
            {
                var raw = B(set[i]);
                var f = TtProtocol.ParseFanReply(raw, i + 1);
                Assert.NotNull(f);
                Assert.Equal(i + 1, f!.Value.Port);
                Assert.Equal(100, f.Value.SpeedPercent);
                Assert.Equal(raw[6] + raw[7] * 256, f.Value.Rpm);
            }
        for (int n = 1; n <= 5; n++)
            Assert.Equal(new FanReading(n, 100, 0), TtProtocol.ParseFanReply(B($"00 33 51 0{n} FF 64 00 00"), n));
        Assert.Equal(new FanReading(1, 100, 1719), TtProtocol.ParseFanReply(B("00 33 51 01 FF 64 B7 06"), 1));
        Assert.Equal(new FanReading(4, 100, 1529), TtProtocol.ParseFanReply(B("00 33 51 04 FF 64 F9 05"), 4));
        Assert.Equal(new FanReading(3, 100, 0), TtProtocol.ParseFanReply(B("00 33 51 03 FF 64 00 00"), 3));
        Assert.Equal(new FanReading(1, 100, 1719), TtProtocol.ParseFanReply(B("00 33 51 01 00 64 B7 06"), 1));
    }

    [Fact]
    public void ParseFanReply_NoPortAndMismatch()
    {
        Assert.Null(TtProtocol.ParseFanReply(B("00 33 51 FE FF 64 B7 06"), 1));
        Assert.Null(TtProtocol.ParseFanReply(B("00 33 51 02 FF 64 8D 06"), 1));
        Assert.Null(TtProtocol.ParseFanReply(B("00 32 51 01 FF 64 B7 06"), 1));
    }

    [Fact]
    public void IsAck()
    {
        Assert.True(TtProtocol.IsAck(B("00 32 51 FC"), 0x32, 0x51));
        Assert.False(TtProtocol.IsAck(B("00 32 51 FE"), 0x32, 0x51));
        Assert.False(TtProtocol.IsAck(B("00 32 52 FC"), 0x32, 0x51));
    }

    [Fact]
    public void Matches_ReadFanNeedsPort()
    {
        var req = TtProtocol.ReadFan(2, 193);
        Assert.False(TtProtocol.Matches(req, B("00 33 51 01 FF 64 B7 06")));
        Assert.True(TtProtocol.Matches(req, B("00 33 51 02 FF 64 8D 06")));
        Assert.True(TtProtocol.Matches(req, B("00 33 51 FE FF 64 00 00")));
        Assert.True(TtProtocol.Matches(TtProtocol.SetSpeed(1, 50, 193), B("00 32 51 FC")));
    }
}
