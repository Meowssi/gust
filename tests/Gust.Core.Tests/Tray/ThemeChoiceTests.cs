using Gust.Core.Tray;

namespace Gust.Core.Tests.Tray;

public class ThemeChoiceTests
{
    [Fact]
    public void FourLooks_EachWithAName()
    {
        Assert.Equal(["Mac Light", "Mac Dark", "Glass Light", "Glass Dark"], ThemeChoice.All.Select(ThemeChoice.Label));
    }

    [Theory]
    [InlineData("MacLight", ThemeName.MacLight)]
    [InlineData("MacDark", ThemeName.MacDark)]
    [InlineData("GlassLight", ThemeName.GlassLight)]
    [InlineData("GlassDark", ThemeName.GlassDark)]
    public void ASavedLook_IsReadBack(string saved, ThemeName expected) => Assert.Equal(expected, ThemeChoice.Parse(saved));

    [Theory]
    [InlineData("Storm", ThemeName.MacDark)]
    [InlineData("Graphite", ThemeName.MacDark)]
    [InlineData("Light", ThemeName.MacLight)]
    public void AnOldLook_KeepsItsBrightness(string saved, ThemeName expected) => Assert.Equal(expected, ThemeChoice.Parse(saved));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2")]
    [InlineData("Neon")]
    [InlineData("glassdark")]
    public void AnythingElse_IsTheDefault(string? saved) => Assert.Equal(ThemeName.MacDark, ThemeChoice.Parse(saved));
}
