using Gust.Core;

namespace Gust.Core.Tests;

public class BuildInfoTests
{
    [Theory]
    [InlineData("2.0.0-beta.4+c226ee17a1ac32920df6b9b63e5024a1f8b1bdad", "2.0.0-beta.4 (c226ee1)")]
    [InlineData("2.0.0-beta.4", "2.0.0-beta.4")]
    [InlineData("2.0.0+ab12", "2.0.0 (ab12)")]
    [InlineData("2.0.0+", "2.0.0")]
    [InlineData("", "unknown")]
    [InlineData(null, "unknown")]
    public void Describe_ShortensTheCommit(string? informational, string expected) =>
        Assert.Equal(expected, BuildInfo.Describe(informational));

    /// <summary>The build must carry a real version, not the SDK's default 1.0.0.</summary>
    [Fact]
    public void Version_IsTheReleaseNumber() => Assert.StartsWith("2.", BuildInfo.Version);
}
