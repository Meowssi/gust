namespace Gust.Update;

/// <summary>Where an update keeps things: <c>update\</c> under Program Files (administrators only) and the data folder.</summary>
public sealed record UpdatePaths(string InstallDir, string DataDir)
{
    public string InstalledExe => Path.Combine(InstallDir, "Gust.exe");
    public string UpdateDir => Path.Combine(InstallDir, "update");
    public string Supervisor => Path.Combine(UpdateDir, "supervisor.exe");
    public string PreviousExe => Path.Combine(UpdateDir, "Gust.previous.exe");
    public string FailedExe => Path.Combine(UpdateDir, "failed.exe");
    public string SettingsBackup => Path.Combine(UpdateDir, "settings.backup.json");

    /// <summary>Read by a newer exe's install: this name never changes.</summary>
    public string Marker => Path.Combine(UpdateDir, "pending.json");

    public string Settings => Path.Combine(DataDir, "settings.json");

    /// <summary>Read by a newer tray: this name never changes.</summary>
    public string Result => Path.Combine(DataDir, "update-result.json");

    /// <summary>Debug builds only: a test key and a local feed.</summary>
    public string TestFile => Path.Combine(InstallDir, "update-test.json");
}
