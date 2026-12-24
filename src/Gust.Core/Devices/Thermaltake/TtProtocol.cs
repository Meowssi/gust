namespace Gust.Core.Devices.Thermaltake;

/// <summary>
/// Thermaltake controller wire format. Every array carries report id 0x00 at index 0
/// and is zero-padded to the device's output report length.
/// </summary>
public static class TtProtocol
{
    public const byte Get = 0x33;
    public const byte Set = 0x32;
    public const byte Fan = 0x51;
    public const byte Light = 0x52;
    public const byte SaveFn = 0x53;
    public const byte InitCmd = 0xFE;
    public const byte Ok = 0xFC;
    public const byte NoPort = 0xFE;
    public const byte DirectMode = 0x24;
    public const byte PlusPerLedMode = 0x18;

    private const int TrioLedsPerChunk = 19;
    private const int TrioHeader = 8;

    private static byte[] Blank(int outLen, int minLen)
    {
        if (outLen < minLen) throw new ArgumentOutOfRangeException(nameof(outLen));
        return new byte[outLen];
    }

    private static void CheckPort(int port)
    {
        if (port < 1 || port > TtFamilies.PortCount) throw new ArgumentOutOfRangeException(nameof(port));
    }

    public static byte[] Init(int outLen)
    {
        var b = Blank(outLen, 3);
        b[1] = InitCmd; b[2] = Get;
        return b;
    }

    public static byte[] ReadFan(int port, int outLen)
    {
        CheckPort(port);
        var b = Blank(outLen, 4);
        b[1] = Get; b[2] = Fan; b[3] = (byte)port;
        return b;
    }

    public static byte[] SetSpeed(int port, int percent, int outLen)
    {
        CheckPort(port);
        if (percent < 0 || percent > 100) throw new ArgumentOutOfRangeException(nameof(percent));
        var b = Blank(outLen, 6);
        b[1] = Set; b[2] = Fan; b[3] = (byte)port; b[4] = 0x01; b[5] = (byte)percent;
        return b;
    }

    /// <summary>A report made by <see cref="SetSpeed"/>; its port is at index 3, its percent at index 5.</summary>
    public static bool IsSetSpeed(ReadOnlySpan<byte> report) => report.Length >= 6 && report[1] == Set && report[2] == Fan;

    public static byte[] Save(int outLen)
    {
        var b = Blank(outLen, 3);
        b[1] = Set; b[2] = SaveFn;
        return b;
    }

    private static void PutGrb(byte[] b, int at, ReadOnlySpan<Rgb> leds)
    {
        for (int i = 0; i < leds.Length; i++)
        {
            b[at + i * 3] = leds[i].G;
            b[at + i * 3 + 1] = leds[i].R;
            b[at + i * 3 + 2] = leds[i].B;
        }
    }

    public static byte[] QuadLighting(int port, ReadOnlySpan<Rgb> leds, int outLen)
    {
        CheckPort(port);
        const int header = 5;
        if (header + leds.Length * 3 > outLen) throw new ArgumentOutOfRangeException(nameof(leds));
        var b = Blank(outLen, header);
        b[1] = Set; b[2] = Light; b[3] = (byte)port; b[4] = DirectMode;
        PutGrb(b, header, leds);
        return b;
    }

    public static IReadOnlyList<byte[]> TrioLighting(int port, ReadOnlySpan<Rgb> leds, int outLen)
    {
        CheckPort(port);
        if (TrioHeader + TrioLedsPerChunk * 3 > outLen) throw new ArgumentOutOfRangeException(nameof(outLen));
        var list = new List<byte[]>();
        int chunk = 0;
        for (int start = 0; start < leds.Length; start += TrioLedsPerChunk)
        {
            chunk++;
            int n = Math.Min(TrioLedsPerChunk, leds.Length - start);
            var b = new byte[outLen];
            b[1] = Set; b[2] = Light; b[3] = (byte)port; b[4] = DirectMode;
            b[5] = 0x03; b[6] = (byte)chunk; b[7] = 0x00;
            PutGrb(b, TrioHeader, leds.Slice(start, n));
            list.Add(b);
        }
        return list;
    }

    public static byte[] PlusLighting(int port, ReadOnlySpan<Rgb> leds, int outLen)
    {
        CheckPort(port);
        const int header = 5;
        if (header + leds.Length * 3 > outLen) throw new ArgumentOutOfRangeException(nameof(leds));
        var b = Blank(outLen, header);
        b[1] = Set; b[2] = Light; b[3] = (byte)port; b[4] = PlusPerLedMode;
        PutGrb(b, header, leds);
        return b;
    }

    public static FanReading? ParseFanReply(ReadOnlySpan<byte> report, int port)
    {
        if (report.Length < 8) return null;
        if (report[1] != Get || report[2] != Fan || report[3] != port) return null;
        return new FanReading(port, report[5], report[6] + report[7] * 256);
    }

    public static bool IsAck(ReadOnlySpan<byte> report, byte command, byte function) =>
        report.Length >= 4 && report[1] == command && report[2] == function && report[3] == Ok;

    public static bool Matches(ReadOnlySpan<byte> request, ReadOnlySpan<byte> reply)
    {
        if (request.Length < 3 || reply.Length < 3) return false;
        if (request[1] == Get && request[2] == Fan)
        {
            if (request.Length < 4 || reply.Length < 4) return false;
            if (reply[1] != Get || reply[2] != Fan) return false;
            return reply[3] == request[3] || reply[3] == NoPort;
        }
        return request[1] == reply[1] && request[2] == reply[2];
    }
}
