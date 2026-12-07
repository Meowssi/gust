using Gust.Core.Sensors;

namespace Gust.Core.Tests.Sensors;

public class ReadingNamesTests
{
    [Theory]
    [InlineData(ReadingPart.Cpu, "Intel Core i9", "CPU Package", "CPU Package")]
    [InlineData(ReadingPart.Cpu, "AMD Ryzen 9", "Core (Tctl/Tdie)", "CPU Core (Tctl/Tdie)")]
    [InlineData(ReadingPart.Gpu, "NVIDIA RTX 5080", "GPU Hot Spot", "Graphics card Hot Spot")]
    [InlineData(ReadingPart.Gpu, "NVIDIA RTX 5080", "GPU Core", "Graphics card Core")]
    [InlineData(ReadingPart.Motherboard, "Nuvoton NCT6798D", "System", "Motherboard System")]
    [InlineData(ReadingPart.Drive, "Samsung SSD 990 PRO", "Temperature", "Samsung SSD 990 PRO")]
    [InlineData(ReadingPart.Drive, "Samsung SSD 990 PRO", "Temperature 2", "Samsung SSD 990 PRO 2")]
    [InlineData(ReadingPart.Drive, "WD Blue", "Composite", "WD Blue Composite")]
    [InlineData(ReadingPart.Other, "Thing", " Hot ", "Thing Hot")]
    public void Plain_GivesPlainNames(ReadingPart part, string hardware, string sensor, string expected) =>
        Assert.Equal(expected, ReadingNames.Plain(part, hardware, sensor));

    [Theory]
    [InlineData(45.5, 45.5)]
    [InlineData(41.29999923706055, 41.3)] // a float sensor value widened to double
    [InlineData(41.26, 41.3)]
    [InlineData(-20.0, -20.0)]
    [InlineData(150.0, 150.0)]
    [InlineData(-40.0, null)] // open thermistor
    [InlineData(150.5, null)]
    [InlineData(double.NaN, null)]
    [InlineData(double.PositiveInfinity, null)]
    public void Sane_DropsBrokenSensors(double c, double? expected) => Assert.Equal(expected, ReadingNames.Sane(c));

    [Fact]
    public void Sane_Null_IsNull() => Assert.Null(ReadingNames.Sane(null));

    [Theory]
    [InlineData("Core #3", true)]
    [InlineData("CPU Core #12", true)]
    [InlineData("P-Core #1", true)]
    [InlineData("E-Core #2", true)]
    [InlineData("CPU Package", false)]
    [InlineData("Core Max", false)]
    [InlineData("Core (Tctl/Tdie)", false)]
    [InlineData("CCD1 (Tdie)", false)]
    public void IsPerCore(string sensor, bool expected) => Assert.Equal(expected, ReadingNames.IsPerCore(sensor));

    [Fact]
    public void IsTemperature_DropsDistanceToTjMax()
    {
        Assert.False(ReadingNames.IsTemperature("CPU Core #1 Distance to TjMax"));
        Assert.True(ReadingNames.IsTemperature("CPU Package"));
    }

    [Fact]
    public void Order_SortsByPartThenKey_AndMakesNamesUnique()
    {
        var ordered = ReadingNames.Order(
        [
            (ReadingPart.Drive, new TemperatureReading("lhm|/nvme/1/temperature/0", "Samsung SSD", 40)),
            (ReadingPart.Other, new TemperatureReading("lhm|/intelcpu/0/temperature/1", "CPU Core #1", 60)),
            (ReadingPart.Cpu, new TemperatureReading("lhm|/intelcpu/0/temperature/9", "CPU Package", 62)),
            (ReadingPart.Drive, new TemperatureReading("lhm|/nvme/0/temperature/0", "Samsung SSD", 38)),
            (ReadingPart.Gpu, new TemperatureReading("lhm|/gpu-nvidia/0/temperature/0", "Graphics card Core", 45)),
            (ReadingPart.Drive, new TemperatureReading("lhm|/nvme/2/temperature/0", "samsung ssd", null)),
        ]);
        Assert.Equal(
            ["CPU Package", "Graphics card Core", "Samsung SSD", "Samsung SSD (2)", "samsung ssd (3)", "CPU Core #1"],
            ordered.Select(r => r.Name));
        Assert.Equal("lhm|/nvme/0/temperature/0", ordered[2].Key);
        Assert.Null(ordered[4].C);
    }
}
