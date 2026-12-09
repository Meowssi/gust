using System.Globalization;
using System.Text;
using Gust.Core.Sensors;
using Gust.Core.Telemetry;

namespace Gust.Core.Tests.Telemetry;

public sealed class TempLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gust-templog-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset T0 = new(2026, 12, 6, 23, 59, 50, TimeSpan.Zero);

    // UTC is the "local" time here, so the dates are fixed whatever the PC's zone.
    private TempLog Log() => new(_dir, utc => utc.UtcDateTime);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static TempLogRow Row(DateTimeOffset utc, double? drive = 41.25, string driveName = "Samsung SSD", params TempLogGroup[] groups) =>
        new(utc, 61.54, null,
            [new TemperatureReading("lhm|/intelcpu/0/temperature/0", "CPU Package", 61.54), new TemperatureReading("lhm|/nvme/0/temperature/0", driveName, drive)],
            groups.Length == 0 ? [new TempLogGroup("case", "Case fans", 70, 1650)] : groups);

    private string[] Lines(string day) => File.ReadAllLines(Path.Combine(_dir, $"temps-{day}.csv"), Encoding.UTF8);

    [Fact]
    public void Write_NewFile_HeaderThenRow_InvariantOneDecimal()
    {
        Assert.True(Log().Write(Row(T0)));
        var lines = Lines("2026-12-06");
        Assert.Equal(
        [
            "Time,CPU 10 s average (control) °C,Graphics card 10 s average (control) °C,CPU Package °C,Samsung SSD °C,Case fans %,Case fans rpm",
            "2026-12-06 23:59:50,61.5,,61.5,41.3,70,1650",
        ], lines);
    }

    [Fact]
    public void Write_NewFile_StartsWithByteOrderMark_Once()
    {
        var log = Log();
        log.Write(Row(T0));
        log.Write(Row(T0.AddSeconds(5)));
        var bytes = File.ReadAllBytes(Path.Combine(_dir, "temps-2026-12-06.csv"));
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Equal(1, CountOf(bytes, [0xEF, 0xBB, 0xBF]));
    }

    [Fact]
    public void Write_UsesInvariantCulture_UnderACommaDecimalCulture()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try { Log().Write(Row(T0)); }
        finally { CultureInfo.CurrentCulture = before; }
        Assert.Equal("2026-12-06 23:59:50,61.5,,61.5,41.3,70,1650", Lines("2026-12-06")[1]);
    }

    [Fact]
    public void Write_SameColumns_NoNewHeader()
    {
        var log = Log();
        log.Write(Row(T0));
        log.Write(Row(T0.AddSeconds(5), drive: null));
        var lines = Lines("2026-12-06");
        Assert.Equal(3, lines.Length);
        Assert.Equal("2026-12-06 23:59:55,61.5,,61.5,,70,1650", lines[2]); // no reading: empty cell
    }

    [Fact]
    public void Write_ColumnsChange_AppendsHeader()
    {
        var log = Log();
        log.Write(Row(T0));
        log.Write(Row(T0.AddSeconds(2), driveName: "Samsung SSD 990")); // a name change
        log.Write(Row(T0.AddSeconds(4), driveName: "Samsung SSD 990", groups: [new TempLogGroup("case", "Case fans", 70, 1650), new TempLogGroup("pump", "Pump", 100, 1800)]));
        var lines = Lines("2026-12-06");
        Assert.Equal(6, lines.Length);
        Assert.StartsWith("Time,", lines[2]);
        Assert.Contains("Samsung SSD 990 °C", lines[2]);
        Assert.StartsWith("Time,", lines[4]);
        Assert.EndsWith("Pump %,Pump rpm", lines[4]);
        Assert.EndsWith(",70,1650,100,1800", lines[5]);
    }

    [Fact]
    public void Write_DayChange_NewFileWithHeader()
    {
        var log = Log();
        log.Write(Row(T0));
        log.Write(Row(T0.AddSeconds(15)));
        Assert.Equal(2, Lines("2026-12-06").Length);
        var next = Lines("2026-12-07");
        Assert.Equal(2, next.Length);
        Assert.StartsWith("Time,", next[0]);
        Assert.StartsWith("2026-12-07 00:00:05,", next[1]);
    }

    [Fact]
    public void Write_NewRun_OnExistingFile_WritesHeaderAgain_NoSecondMark()
    {
        Log().Write(Row(T0));
        Log().Write(Row(T0.AddSeconds(5)));
        var lines = Lines("2026-12-06");
        Assert.Equal(4, lines.Length);
        Assert.StartsWith("Time,", lines[2]);
        Assert.Equal(1, CountOf(File.ReadAllBytes(Path.Combine(_dir, "temps-2026-12-06.csv")), [0xEF, 0xBB, 0xBF]));
    }

    [Fact]
    public void Write_QuotesNamesWithCommasAndQuotes()
    {
        Log().Write(Row(T0, driveName: "Drive, \"fast\""));
        Assert.Contains(",\"Drive, \"\"fast\"\" °C\",", Lines("2026-12-06")[0]);
    }

    [Fact]
    public void Write_KeepsSevenDays_DeletesOlderLogs_OnlyGustCsv()
    {
        Directory.CreateDirectory(_dir);
        foreach (var day in new[] { "2026-11-29", "2026-11-30", "2026-12-01" })
            File.WriteAllText(Path.Combine(_dir, $"temps-{day}.csv"), "x");
        File.WriteAllText(Path.Combine(_dir, "temps-notadate.csv"), "x");
        File.WriteAllText(Path.Combine(_dir, "gust-2026-11-01.log"), "x");
        Log().Write(Row(T0)); // 2026-12-06: keeps 11-30 to 12-06
        Assert.False(File.Exists(Path.Combine(_dir, "temps-2026-11-29.csv")));
        Assert.True(File.Exists(Path.Combine(_dir, "temps-2026-11-30.csv")));
        Assert.True(File.Exists(Path.Combine(_dir, "temps-2026-12-01.csv")));
        Assert.True(File.Exists(Path.Combine(_dir, "temps-notadate.csv")));
        Assert.True(File.Exists(Path.Combine(_dir, "gust-2026-11-01.log")));
    }

    [Fact]
    public void Write_Failure_ReturnsFalse_ThenRetriesWithHeader()
    {
        var log = Log();
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "temps-2026-12-06.csv");
        using (new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None)) // someone holds the file shut
            Assert.False(log.Write(Row(T0)));
        Assert.Equal(1, log.Pending);
        File.Delete(path);
        Assert.True(log.Write(Row(T0.AddSeconds(5))));
        Assert.Equal(0, log.Pending);
        var lines = Lines("2026-12-06");
        Assert.StartsWith("Time,", lines[0]);
        Assert.Equal(["2026-12-06 23:59:50", "2026-12-06 23:59:55"], lines[1..].Select(l => l[..19])); // the held-back row is not lost
    }

    [Fact]
    public void Write_LockedByAnotherApp_RowsWait_AcrossTheDayChange()
    {
        var log = Log();
        log.Write(Row(T0));
        var path = Path.Combine(_dir, "temps-2026-12-06.csv");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) // Excel: others may read, not write
        {
            Assert.False(log.Write(Row(T0.AddSeconds(5))));
            Assert.False(log.Write(Row(T0.AddSeconds(15)))); // rows stay in order: the next day's wait behind today's
        }
        Assert.Equal(2, log.Pending);
        Assert.True(log.Write(Row(T0.AddSeconds(25))));
        Assert.Equal(0, log.Pending);
        var today = Lines("2026-12-06");
        Assert.Equal("2026-12-06 23:59:55", today[^1][..19]);
        var next = Lines("2026-12-07");
        Assert.Equal(["2026-12-07 00:00:05", "2026-12-07 00:00:15"], next.Where(l => !l.StartsWith("Time,")).Select(l => l[..19]));
    }

    [Fact]
    public void Write_HeldBackRows_AreCapped_OldestDropped()
    {
        var log = new TempLog(_dir, utc => utc.UtcDateTime, maxPending: 10);
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "temps-2026-12-06.csv"), "");
        using (new FileStream(Path.Combine(_dir, "temps-2026-12-06.csv"), FileMode.Open, FileAccess.Read, FileShare.Read))
            for (var i = 0; i < 15; i++) log.Write(Row(T0.AddSeconds(i)));
        Assert.Equal(10, log.Pending);
        Assert.True(log.Write(Row(T0.AddSeconds(15))));
        Assert.Equal("2026-12-06 23:59:56", Lines("2026-12-06")[1][..19]); // at most 10 waited: the 6 oldest of the 16 were dropped
    }

    [Fact]
    public void Write_LockedThenFree_NoExtraHeader()
    {
        var log = Log();
        log.Write(Row(T0));
        using (new FileStream(Path.Combine(_dir, "temps-2026-12-06.csv"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.False(log.Write(Row(T0.AddSeconds(2))));
        Assert.True(log.Write(Row(T0.AddSeconds(4))));
        Assert.Single(Lines("2026-12-06"), l => l.StartsWith("Time,"));
        Assert.Equal(4, Lines("2026-12-06").Length);
    }

    [Fact]
    public void PathFor_GregorianWhateverTheCulture()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("th-TH"); // Buddhist calendar: 2569
        try { Assert.EndsWith("temps-2026-12-06.csv", Log().PathFor(new DateTime(2026, 12, 6))); }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void Write_EmptyExistingFile_GetsTheByteOrderMark()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "temps-2026-12-06.csv");
        File.WriteAllBytes(path, []);
        Log().Write(Row(T0));
        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(path)[..3]);
    }

    private static int CountOf(byte[] haystack, byte[] needle)
    {
        var n = 0;
        for (var i = 0; i + needle.Length <= haystack.Length; i++)
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle)) n++;
        return n;
    }
}
