namespace Gust.Update.Tests;

public class HandOverTests
{
    /// <summary>"Failed, nothing was changed" while the supervisor goes on to update would be false.</summary>
    [Theory]
    [InlineData(true, true, ApplyExit.HandedOver)]
    [InlineData(true, false, ApplyExit.HandedOver)]
    [InlineData(false, true, ApplyExit.HandedOver)]
    [InlineData(false, false, ApplyExit.Failed)]
    public void Only_a_supervisor_that_ended_without_a_marker_did_not_take_over(bool marker, bool running, ApplyExit expected) =>
        Assert.Equal(expected, HandOver.Judge(marker, running));
}
