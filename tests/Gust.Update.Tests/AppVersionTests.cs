namespace Gust.Update.Tests;

public class AppVersionTests
{
    private static AppVersion V(string text) => AppVersion.Parse(text) ?? throw new InvalidOperationException(text);

    [Fact]
    public void Beta_10_is_newer_than_beta_4_and_a_final_is_newer_than_any_beta()
    {
        Assert.True(V("2.0.0-beta.10").CompareTo(V("2.0.0-beta.4")) > 0);
        Assert.True(V("2.0.0").CompareTo(V("2.0.0-beta.99")) > 0);
        Assert.True(V("2.0.1-beta.1").CompareTo(V("2.0.0")) > 0);
        Assert.True(V("2.10.0").CompareTo(V("2.9.9")) > 0);
        Assert.Equal(0, V("2.0.0-beta.4").CompareTo(V("2.0.0-beta.4+abc")));
    }

    [Fact]
    public void The_commit_tail_is_dropped() => Assert.Equal("2.0.0-beta.4", V("2.0.0-beta.4+20b6d03").ToString());

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2.0")]
    [InlineData("v2.0.0")]
    [InlineData("2.0.0-rc.1")]
    [InlineData("2.0.0-beta")]
    [InlineData("2.0.0-beta.x")]
    [InlineData("2.0.0.1")]
    [InlineData("-1.0.0")]
    [InlineData(" 2.0.0")]
    [InlineData("2.0.0\n")]
    [InlineData("99999999999.0.0")]
    public void Anything_else_is_not_a_version(string? text) => Assert.Null(AppVersion.Parse(text));

    [Fact]
    public void A_tag_needs_its_v()
    {
        Assert.Equal(V("2.0.0-beta.4"), AppVersion.FromTag("v2.0.0-beta.4"));
        Assert.Null(AppVersion.FromTag("2.0.0"));
        Assert.Null(AppVersion.FromTag("v2.0.0+abc"));
        Assert.Null(AppVersion.FromTag(null));
    }

    [Fact]
    public void A_beta_install_takes_betas_and_finals_and_a_final_takes_finals_only()
    {
        Assert.True(AppVersion.Offers(V("2.0.0-beta.4"), V("2.0.0-beta.5")));
        Assert.True(AppVersion.Offers(V("2.0.0-beta.4"), V("2.0.0")));
        Assert.True(AppVersion.Offers(V("2.0.0"), V("2.1.0")));
        Assert.False(AppVersion.Offers(V("2.0.0"), V("2.1.0-beta.1")));
        Assert.False(AppVersion.Offers(V("2.0.0"), V("2.0.0")));
        Assert.False(AppVersion.Offers(V("2.0.0-beta.5"), V("2.0.0-beta.4")));
    }

    [Fact]
    public void Builds_have_fixed_names()
    {
        Assert.Equal("Gust.exe", Flavors.ExeName(Flavors.Standard));
        Assert.Equal("Gust-AI.exe", Flavors.ExeName(Flavors.Ai));
        Assert.Equal("Gust-v2.0.0-beta.5.zip", Flavors.ZipName(Flavors.Standard, V("2.0.0-beta.5")));
        Assert.Equal("Gust-AI-v2.0.0-beta.5.zip", Flavors.ZipName(Flavors.Ai, V("2.0.0-beta.5")));
        Assert.Throws<ArgumentException>(() => Flavors.ExeName("other"));
    }
}
