using Gust.Core.Control;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Tray;

public class CurveGridTests
{
    private static (string?, string?)[] Rows(params (string?, string?)[] rows) => rows;

    [Fact]
    public void CurveGrid_ValidRows_GivePoints()
    {
        var error = CurveGrid.Parse(Rows(("40", "35"), (" 60 ", "70"), ("85", "100")), out var points);
        Assert.Null(error);
        Assert.Equal([new CurvePoint(40, 35), new CurvePoint(60, 70), new CurvePoint(85, 100)], points);
    }

    [Fact]
    public void CurveGrid_NeedsTwoToEightRows()
    {
        Assert.Equal("The curve needs 2 to 8 points; it has 1.", CurveGrid.Parse(Rows(("50", "50")), out var none));
        Assert.Empty(none);
        var nine = Enumerable.Range(0, 9).Select(i => ((string?)(10 + 10 * i).ToString(), (string?)"50")).ToArray();
        Assert.Equal("The curve needs 2 to 8 points; it has 9.", CurveGrid.Parse(nine, out _));
        var eight = nine[..8];
        Assert.Null(CurveGrid.Parse(eight, out var ok));
        Assert.Equal(8, ok.Count);
    }

    [Fact]
    public void CurveGrid_CellsMustBeWholeNumbers()
    {
        Assert.Equal("Row 2: the temperature must be a whole number.", CurveGrid.Parse(Rows(("40", "40"), ("6O", "70")), out _));
        Assert.Equal("Row 1: the speed must be a whole number.", CurveGrid.Parse(Rows(("40", ""), ("60", "70")), out _));
        Assert.Equal("Row 1: the speed must be a whole number.", CurveGrid.Parse(Rows(("40", null), ("60", "70")), out _));
        Assert.Equal("Row 2: the speed must be a whole number.", CurveGrid.Parse(Rows(("40", "40"), ("60", "70.5")), out _));
    }

    [Fact]
    public void CurveGrid_TemperaturesRise_RangesHold()
    {
        Assert.Equal("Row 2: each temperature must be higher than the row above.", CurveGrid.Parse(Rows(("60", "40"), ("60", "70")), out _));
        Assert.Equal("Row 3: each temperature must be higher than the row above.", CurveGrid.Parse(Rows(("40", "40"), ("60", "70"), ("50", "80")), out _));
        Assert.Equal("Row 2: the speed must be 30 to 100%.", CurveGrid.Parse(Rows(("40", "40"), ("60", "29")), out _));
        Assert.Equal("Row 1: the speed must be 30 to 100%.", CurveGrid.Parse(Rows(("40", "101"), ("60", "70")), out _));
        Assert.Equal("Row 2: the temperature must be 0 to 110 °C.", CurveGrid.Parse(Rows(("40", "40"), ("111", "70")), out _));
        Assert.Equal("Row 1: the temperature must be 0 to 110 °C.", CurveGrid.Parse(Rows(("-1", "40"), ("60", "70")), out var none));
        Assert.Empty(none);
    }
}
