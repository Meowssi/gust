using System.Xml.Linq;

namespace Gust.Update.Tests;

public sealed class UpdateFilesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("gust-files-test-").FullName;
    private readonly UpdatePaths _paths;
    private readonly UpdateFiles _files;
    private static readonly UpdateMarker Marker = new("id", "1.0.0", "2.0.0", 1, SettingsExisted: true, WantTray: false);

    public UpdateFilesTests()
    {
        _paths = new UpdatePaths(Path.Combine(_root, "install"), Path.Combine(_root, "data"));
        _files = new UpdateFiles(_paths);
        Directory.CreateDirectory(_paths.UpdateDir);
        Directory.CreateDirectory(_paths.DataDir);
        File.WriteAllText(_paths.InstalledExe, "old exe");
        File.WriteAllText(_paths.Settings, "old settings");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void NewVersionInstalled()
    {
        File.WriteAllText(_paths.InstalledExe, "new exe");
        File.WriteAllText(_paths.Settings, "new settings");
    }

    [Fact]
    public void The_kept_copies_put_the_old_exe_and_settings_back()
    {
        _files.KeepPrevious(Marker);
        NewVersionInstalled();

        _files.RestorePreviousExe();
        _files.RestoreSettings(Marker);

        Assert.Equal("old exe", File.ReadAllText(_paths.InstalledExe));
        Assert.Equal("old settings", File.ReadAllText(_paths.Settings));
        Assert.Equal("new exe", File.ReadAllText(_paths.FailedExe));
    }

    [Fact]
    public void Restoring_works_twice_and_with_no_installed_exe()
    {
        _files.KeepPrevious(Marker);
        NewVersionInstalled();
        _files.RestorePreviousExe();
        _files.RestorePreviousExe();
        Assert.Equal("old exe", File.ReadAllText(_paths.InstalledExe));

        File.Delete(_paths.InstalledExe);
        _files.RestorePreviousExe();
        Assert.Equal("old exe", File.ReadAllText(_paths.InstalledExe));
    }

    /// <summary>A running exe can be renamed but not overwritten; the rollback must work then.</summary>
    [Fact]
    public void An_installed_exe_that_cannot_be_overwritten_is_moved_aside()
    {
        _files.KeepPrevious(Marker);
        NewVersionInstalled();
        using (new FileStream(_paths.InstalledExe, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            _files.RestorePreviousExe();

        Assert.Equal("old exe", File.ReadAllText(_paths.InstalledExe));
    }

    [Fact]
    public void With_no_kept_copy_the_installed_exe_stays_where_it_is()
    {
        NewVersionInstalled();
        Assert.ThrowsAny<IOException>(() => _files.RestorePreviousExe());
        Assert.Equal("new exe", File.ReadAllText(_paths.InstalledExe));
    }

    [Fact]
    public void Settings_that_did_not_exist_are_left_alone()
    {
        File.Delete(_paths.Settings);
        var marker = Marker with { SettingsExisted = false };
        _files.KeepPrevious(marker);
        File.WriteAllText(_paths.Settings, "new settings");

        _files.RestoreSettings(marker);

        Assert.Equal("new settings", File.ReadAllText(_paths.Settings));
    }

    [Fact]
    public void Install_state_is_never_copied_or_changed()
    {
        var state = Path.Combine(_paths.DataDir, "install-state.json");
        File.WriteAllText(state, "before");
        _files.KeepPrevious(Marker);
        File.WriteAllText(state, "after a controller was saved");
        _files.RestorePreviousExe();
        _files.RestoreSettings(Marker);

        Assert.Equal("after a controller was saved", File.ReadAllText(state));
        Assert.DoesNotContain(Directory.GetFiles(_paths.UpdateDir), f => Path.GetFileName(f).Contains("install-state", StringComparison.Ordinal));
    }

    [Fact]
    public void The_finisher_task_runs_as_SYSTEM_at_start_up_and_every_5_minutes_also_on_battery()
    {
        var xml = UpdateTaskXml.For(@"C:\Program Files\Gust\update\supervisor.exe", new DateTime(2026, 12, 7, 10, 0, 0));
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var task = XDocument.Parse(xml).Root!;
        string Value(string name) => task.Descendants(ns + name).Single().Value;

        Assert.Equal("S-1-5-18", Value("UserId"));
        Assert.Equal("PT1M", Value("Delay"));
        Assert.Equal("PT5M", Value("Interval"));
        Assert.Equal("2026-12-07T10:05:00", Value("StartBoundary"));
        Assert.Equal("false", Value("DisallowStartIfOnBatteries"));
        Assert.Equal("false", Value("StopIfGoingOnBatteries"));
        Assert.Equal("IgnoreNew", Value("MultipleInstancesPolicy"));
        Assert.Equal(@"C:\Program Files\Gust\update\supervisor.exe", Value("Command"));
        Assert.Equal("--finish-update", Value("Arguments"));
    }
}
