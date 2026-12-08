using System.Text;

namespace Gust.Update.Tests;

public class ReleaseListTests
{
    private static AppVersion V(string text) => AppVersion.Parse(text)!;

    private static string? Newest(string installed, params object[] releases) =>
        ReleaseList.Newest(FakeRelease.ListOf(releases), V(installed))?.Version.ToString();

    private static object Tag(string tag, bool draft = false) => FakeRelease.Release(tag, ["gust-update.json"], draft);

    [Fact]
    public void Drafts_and_non_version_tags_are_ignored() =>
        Assert.Equal("2.0.0-beta.5", Newest("2.0.0-beta.4", Tag("v9.0.0", draft: true), Tag("nightly"), Tag("9.9.9"), Tag("v2.0.0-beta.5")));

    [Fact]
    public void Beta_10_beats_beta_4_whatever_the_order() =>
        Assert.Equal("2.0.0-beta.10", Newest("2.0.0-beta.3", Tag("v2.0.0-beta.4"), Tag("v2.0.0-beta.10"), Tag("v2.0.0-beta.9")));

    [Fact]
    public void A_final_install_ignores_betas() =>
        Assert.Equal("2.0.1", Newest("2.0.0", Tag("v2.1.0-beta.1"), Tag("v2.0.1")));

    [Fact]
    public void Nothing_newer_is_null() => Assert.Null(Newest("2.0.0-beta.5", Tag("v2.0.0-beta.5"), Tag("v2.0.0-beta.4")));

    [Fact]
    public void Assets_are_listed_by_name()
    {
        var found = ReleaseList.Newest(FakeRelease.ListOf(FakeRelease.Release("v2.0.0", ["gust-update.json", "a.zip"])), V("1.0.0"))!;
        Assert.Equal("https://github.com/Meowssi/gust/releases/download/v2.0.0/a.zip", found.Assets["a.zip"].AbsoluteUri);
        Assert.Equal(2, found.Assets.Count);
    }

    [Theory]
    [InlineData("{\"message\":\"API rate limit exceeded\"}")]
    [InlineData("<html>Please sign in to the hotel network</html>")]
    [InlineData("")]
    public void Anything_but_a_list_is_a_FormatException(string body) =>
        Assert.Throws<FormatException>(() => ReleaseList.Newest(Encoding.UTF8.GetBytes(body), V("2.0.0")));

    [Fact]
    public void Odd_entries_are_skipped_not_thrown()
    {
        var json = Encoding.UTF8.GetBytes("""
            [1, null, {"tag_name":5}, {"tag_name":"v3.0.0","draft":false},
             {"tag_name":"v2.5.0","assets":[{"name":"x","browser_download_url":"not a url"},{"name":7},3]}]
            """);
        var found = ReleaseList.Newest(json, V("2.0.0"))!;
        Assert.Equal("3.0.0", found.Version.ToString());
        Assert.Empty(found.Assets);
    }
}
