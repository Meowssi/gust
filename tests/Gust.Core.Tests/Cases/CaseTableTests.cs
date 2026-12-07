using Gust.Core.Cases;

namespace Gust.Core.Tests.Cases;

public class CaseTableTests
{
    [Fact]
    public void Table_HasAboutTwentyCases_UniqueIds_EveryTemplateKnown()
    {
        Assert.InRange(CaseTable.All.Count, 20, 30);
        Assert.Equal(CaseTable.All.Count, CaseTable.All.Select(c => c.Id).Distinct().Count());
        Assert.All(CaseTable.All, c => Assert.NotNull(CaseTemplates.Find(c.Template)));
    }

    [Fact]
    public void O11Vision_RealLayout_SideBottomRear_NoTopNoFront()
    {
        var c = CaseTable.ById("lian-li-o11-vision")!;
        Assert.True(c.Exact);
        Assert.Equal(CaseTemplates.Dual, c.Template);
        var ids = CaseLayout.Slots(c).Select(s => s.Id).ToList();
        Assert.Equal(["bottom-1", "bottom-2", "bottom-3", "side-1", "side-2", "side-3", "rear-1", "rear-2"], ids);
    }

    [Fact]
    public void Slots_AreUniqueAndInsideTheBox()
    {
        foreach (var c in CaseTable.All.Concat(CaseTemplates.All.Select(t => CaseTemplates.Generic(t.Id))))
        {
            var slots = CaseLayout.Slots(c);
            Assert.Equal(slots.Count, slots.Select(s => s.Id).Distinct().Count());
            Assert.All(slots, s =>
            {
                Assert.InRange(s.X, -0.5, 0.5);
                Assert.InRange(s.Y, 0, 1);
                Assert.InRange(s.Z, -0.5, 0.5);
            });
        }
    }

    [Theory]
    [InlineData("Lian Li O11 Vision ATX Mid Tower Case", "lian-li-o11-vision")]
    [InlineData("Lian Li O11 Dynamic EVO XL", "lian-li-o11-dynamic-evo")]
    [InlineData("Lian Li PC-O11 Dynamic ATX Mid Tower Case", "lian-li-o11-dynamic")]
    [InlineData("Corsair 4000D Airflow ATX Mid Tower Case", "corsair-4000d")]
    [InlineData("NZXT H7 Flow ATX Mid Tower Case", "nzxt-h7-flow")]
    [InlineData("o11vision", "lian-li-o11-vision")]
    public void Finder_KnownCase_MatchesTheTable(string name, string id)
    {
        var m = CaseFinder.Match(name);
        Assert.True(m.Exact);
        Assert.Equal(id, m.Case!.Id);
    }

    [Theory]
    [InlineData("Some Brand Cube Mini ITX Desktop Case", CaseTemplates.SmallForm)]
    [InlineData("Acme Dual-Chamber Showcase", CaseTemplates.Dual)]
    [InlineData("Unknown Mid Tower", CaseTemplates.Tower)]
    [InlineData("", CaseTemplates.Tower)]
    [InlineData(null, CaseTemplates.Tower)]
    public void Finder_UnknownCase_FallsBackToNearestTemplate(string? name, string template)
    {
        var m = CaseFinder.Match(name);
        Assert.False(m.Exact);
        Assert.Null(m.Case);
        Assert.Equal(template, m.Template);
    }

    [Fact]
    public void Finder_DoesNotMatchInsideWords() => Assert.Null(CaseFinder.Match("Sporty11visionary").Case);

    [Fact]
    public void Finder_O11AirMini_IsNotTakenForTheDynamic() => Assert.NotEqual("lian-li-o11-dynamic", CaseFinder.Match("Lian Li O11 Air Mini").Case?.Id);
}
