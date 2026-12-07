namespace Gust.Update.Tests;

/// <summary>The newer exe reads what the older one wrote, so these files keep their names and fields.</summary>
public sealed class UpdateRecordsTests : IDisposable
{
    private readonly string _path = Path.Combine(Directory.CreateTempSubdirectory("gust-records-test-").FullName, "file.json");

    public void Dispose() => Directory.Delete(Path.GetDirectoryName(_path)!, recursive: true);

    [Fact]
    public void A_marker_survives_writing_and_reading_under_fixed_names()
    {
        var marker = new UpdateMarker("id1", "2.0.0-beta.4", "2.0.0-beta.5", 42, true, false, RollingBack: true);
        marker.Save(_path);

        Assert.Equal(marker, UpdateMarker.Load(_path));
        Assert.Contains("\"supervisorPid\":42", File.ReadAllText(_path));
    }

    [Fact]
    public void A_result_survives_writing_and_reading()
    {
        var result = new UpdateResult("id1", UpdateResult.Failed, "2.0.0-beta.4", "2.0.0-beta.5", "why");
        result.Save(_path);

        Assert.Equal(result, UpdateResult.Load(_path));
        Assert.Equal("""{"id":"id1","state":"failed","from":"2.0.0-beta.4","to":"2.0.0-beta.5","reason":"why"}""", File.ReadAllText(_path));
    }

    [Fact]
    public void An_extra_field_from_a_newer_writer_is_ignored()
    {
        File.WriteAllText(_path, """{"id":"a","from":"1.0.0","to":"2.0.0","supervisorPid":7,"settingsExisted":false,"wantTray":true,"later":1}""");
        Assert.Equal(7, UpdateMarker.Load(_path)!.SupervisorPid);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[1]")]
    [InlineData("{}")]
    public void A_missing_or_unreadable_file_is_null(string? text)
    {
        if (text is not null) File.WriteAllText(_path, text);
        Assert.Null(UpdateMarker.Load(_path));
        Assert.Null(UpdateResult.Load(_path));
    }
    /// <summary>An update refused before it began still leaves an answer for whoever was told it is under way.</summary>
    [Fact]
    public void A_refusal_before_anything_ran_is_a_failed_result_that_reads_back()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("gust-records-test-").FullName, "update-result.json");

        UpdateResult.NotStarted("2.0.0-beta.4", "the download was refused").Save(path);

        var read = UpdateResult.Load(path)!;
        Assert.Equal(UpdateResult.Failed, read.State);
        Assert.Equal("2.0.0-beta.4", read.From);
        Assert.Equal("", read.To);
        Assert.Equal("the download was refused", read.Reason);
        Assert.NotEqual(read.Id, UpdateResult.NotStarted("2.0.0-beta.4", "again").Id);
    }
}
