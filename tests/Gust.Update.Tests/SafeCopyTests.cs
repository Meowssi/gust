namespace Gust.Update.Tests;

public sealed class SafeCopyTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("gust-copy-test-").FullName;
    private string Source => Path.Combine(_folder, "source.exe");
    private string Destination => Path.Combine(_folder, "install", "Gust.exe");

    public SafeCopyTests() => File.WriteAllText(Source, "new");

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void Old()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Destination)!);
        File.WriteAllText(Destination, "old");
    }

    private void NothingLeftOver() => Assert.False(File.Exists(Destination + ".new"));

    [Fact]
    public void Creates_and_replaces()
    {
        SafeCopy.Replace(Source, Destination);
        Assert.Equal("new", File.ReadAllText(Destination));
        File.WriteAllText(Source, "newer");
        SafeCopy.Replace(Source, Destination);
        Assert.Equal("newer", File.ReadAllText(Destination));
        NothingLeftOver();
    }

    [Fact]
    public void A_destination_held_for_a_moment_is_retried()
    {
        Old();
        var held = new FileStream(Destination, FileMode.Open, FileAccess.Read, FileShare.None);
        var waits = 0;

        SafeCopy.Replace(Source, Destination, wait: () => { waits++; held.Dispose(); });

        Assert.Equal(1, waits);
        Assert.Equal("new", File.ReadAllText(Destination));
        NothingLeftOver();
    }

    [Fact]
    public void A_destination_held_throughout_keeps_its_old_contents()
    {
        Old();
        var waits = 0;
        using (new FileStream(Destination, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var error = Record.Exception(() => SafeCopy.Replace(Source, Destination, attempts: 3, wait: () => waits++));
            Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString() ?? "no error");
        }
        Assert.Equal(2, waits);
        Assert.Equal("old", File.ReadAllText(Destination));
        NothingLeftOver();
    }

    [Fact]
    public void A_missing_source_changes_nothing_and_is_not_retried()
    {
        Old();
        File.Delete(Source);
        var waits = 0;

        Assert.Throws<FileNotFoundException>(() => SafeCopy.Replace(Source, Destination, wait: () => waits++));

        Assert.Equal(0, waits);
        Assert.Equal("old", File.ReadAllText(Destination));
        NothingLeftOver();
    }

    [Theory]
    [InlineData(true, null, null, true)]     // nobody is updating
    [InlineData(true, 10, 99, true)]         // a leftover marker with the lock free: a manual repair may run
    [InlineData(false, 10, 10, true)]        // the supervisor's own child
    [InlineData(false, 10, 11, false)]       // someone else while an update runs
    [InlineData(false, null, 10, false)]
    [InlineData(false, null, null, false)]
    public void Only_the_supervisors_child_may_install_while_an_update_runs(bool free, int? supervisor, int? parent, bool expected) =>
        Assert.Equal(expected, InstallGate.MayProceed(free, supervisor, parent));
}
