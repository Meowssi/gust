namespace Gust.Update;

/// <summary>The file work of an update: keep the old exe and settings, and put them back. install-state.json is never touched.</summary>
public sealed class UpdateFiles(UpdatePaths paths)
{
    public void KeepPrevious(UpdateMarker marker)
    {
        ArgumentNullException.ThrowIfNull(marker);
        SafeCopy.Replace(paths.InstalledExe, paths.PreviousExe);
        if (marker.SettingsExisted) SafeCopy.Replace(paths.Settings, paths.SettingsBackup);
    }

    /// <summary>
    /// The new exe is renamed aside (Windows allows that while it runs; overwriting it, it does not) and the kept copy put
    /// in its place. If that fails, the new one is moved back: there is never no exe at all.
    /// </summary>
    public void RestorePreviousExe()
    {
        var ready = paths.InstalledExe + ".restore";
        SafeCopy.Replace(paths.PreviousExe, ready); // fails here, before anything moves, when there is no kept copy
        var aside = paths.FailedExe;
        var moved = false;
        if (File.Exists(paths.InstalledExe))
        {
            try
            {
                File.Move(paths.InstalledExe, aside, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                aside = Path.Combine(paths.UpdateDir, $"failed-{Guid.NewGuid():N}.exe"); // an earlier one is still running
                File.Move(paths.InstalledExe, aside);
            }
            moved = true;
        }
        try
        {
            File.Move(ready, paths.InstalledExe, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (moved) File.Move(aside, paths.InstalledExe);
            throw;
        }
    }

    public void RestoreSettings(UpdateMarker marker)
    {
        ArgumentNullException.ThrowIfNull(marker);
        if (marker.SettingsExisted) SafeCopy.Replace(paths.SettingsBackup, paths.Settings);
    }
}
