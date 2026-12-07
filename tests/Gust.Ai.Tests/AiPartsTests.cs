using Gust.Ai;

namespace Gust.Ai.Tests;

public sealed class AiPartsTests
{
    private const string List = """
        [PCPartPicker Part List](https://pcpartpicker.com/list/abc123)

        Type|Item|Price
        :----|:----|:----
        **Case** | [Lian Li O11 Vision ATX Mid Tower Case](https://pcpartpicker.com/product/xyz/lian-li) | $139.99 @ Amazon
        **CPU Cooler** | [Thermaltake TH360 360 mm](https://pcpartpicker.com/product/abc) | $120.00
        """;

    [Fact]
    public void Removes_Every_Web_Link_And_Keeps_The_Names()
    {
        Assert.Null(AiParts.Prepare(List, out var text));
        Assert.DoesNotContain("http", text);
        Assert.DoesNotContain("pcpartpicker.com", text);
        Assert.DoesNotContain("Part List", text);
        Assert.Contains("Lian Li O11 Vision ATX Mid Tower Case", text);
        Assert.Contains("Thermaltake TH360", text);
    }

    [Fact]
    public void Plain_Text_Lists_Lose_Their_Links_Too()
    {
        Assert.Null(AiParts.Prepare("PCPartPicker Part List: https://pcpartpicker.com/list/q\nCase: Lian Li O11 Vision (www.example.com/x)", out var text));
        Assert.Equal("Case: Lian Li O11 Vision ()", text);
    }

    [Theory]
    [InlineData("https://pcpartpicker.com/list/abc123")]
    [InlineData("  pcpartpicker.com/list/abc123  ")]
    [InlineData("uk.pcpartpicker.com/list/abc123")]
    public void A_Link_Alone_Is_Explained(string pasted)
    {
        Assert.Contains("That is a link", AiParts.Prepare(pasted, out var text));
        Assert.Equal("", text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("hello there, build me something")]
    [InlineData("CPU: AMD Ryzen 7 9800X3D")]
    public void Needs_A_Case_Line(string? pasted) => Assert.NotNull(AiParts.Prepare(pasted, out _));

    [Fact]
    public void Refuses_Very_Long_Text()
    {
        Assert.NotNull(AiParts.Prepare("Case: Lian Li O11 Vision\n" + new string('x', AiParts.MaxChars), out _));
        Assert.NotNull(AiParts.Prepare("Case: Lian Li O11 Vision\n" + new string('x', AiParts.MaxPasted), out _));
    }

    [Fact]
    public void Drops_Control_Characters()
    {
        Assert.Null(AiParts.Prepare("Case: Lian\u0007 Li\u0000 O11\r\n", out var text));
        Assert.Equal("Case: Lian Li O11", text);
    }
}
