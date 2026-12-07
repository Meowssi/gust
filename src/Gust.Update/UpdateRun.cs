namespace Gust.Update;

/// <summary>What an update does to the PC, one step each; <see cref="UpdateRun"/> decides the order.</summary>
public interface IUpdateHost
{
    /// <summary>Keeps a copy of the installed exe and, when there is one, the settings file.</summary>
    void KeepPrevious(UpdateMarker marker);
    void WriteMarker(UpdateMarker marker);
    /// <summary>The task that finishes the job should this process not live to.</summary>
    void RegisterFinisher();
    /// <summary>The new exe's <c>--install</c>: its exit code, or -1 when it did not finish.</summary>
    int RunInstall();
    /// <summary>Null when the service (and the tray, when wanted) stayed healthy; otherwise why not.</summary>
    string? CheckHealth(AppVersion expected, bool tray, TimeSpan firstWithin);
    void CloseTrays();
    void RestorePreviousExe();
    /// <summary>True when the service is stopped.</summary>
    bool StopService(TimeSpan wait);
    void KillService();
    void RestoreSettings(UpdateMarker marker);
    /// <summary>True when the service is running afterwards (also when Windows had already restarted it).</summary>
    bool StartService();
    void StartTray();
    AppVersion? InstalledVersion();
    void Report(UpdateResult result);
    /// <summary>Removes the marker and the finisher task.</summary>
    void Cleanup();
}

/// <summary>
/// The order of an update and of its rollback. The old, already trusted exe runs this; the new release never judges itself.
/// Once anything has been stopped, every way out ends by starting the service. Nothing here touches install-state.json, so a
/// controller saved once is never saved again.
/// </summary>
public static class UpdateRun
{
    private static readonly TimeSpan FirstHeartbeat = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FirstHeartbeatAtStartUp = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(45); // past the service's own 30 s exit when it hangs
    private const int StartTries = 3;

    public static UpdateResult Apply(IUpdateHost host, UpdateMarker marker)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(marker);
        Try(() => host.Report(Result(marker, UpdateResult.Running, null)));
        try
        {
            host.KeepPrevious(marker);
            host.WriteMarker(marker);
            host.RegisterFinisher();
        }
        catch (Exception ex)
        {
            // Nothing has been stopped or replaced yet.
            return End(host, Result(marker, UpdateResult.Failed, "the update could not be prepared: " + ex.Message), cleanUp: true);
        }

        string? why;
        try
        {
            var code = host.RunInstall();
            why = code == 0
                ? host.CheckHealth(To(marker), marker.WantTray, FirstHeartbeat)
                : $"the new version's install failed (exit code {code})";
        }
        catch (Exception ex)
        {
            why = "the update failed: " + ex.Message;
        }
        return why is null ? End(host, Result(marker, UpdateResult.Ok, null), cleanUp: true) : RollBack(host, marker, why);
    }

    /// <summary>For the finisher task: an update whose supervisor did not live to end it.</summary>
    public static UpdateResult Finish(IUpdateHost host, UpdateMarker marker)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(marker);
        if (marker.RollingBack) return RollBack(host, marker, "the update was being undone when it was interrupted");

        AppVersion? installed = null;
        Try(() => installed = host.InstalledVersion());
        if (installed is not null && installed == AppVersion.Parse(marker.From))
        {
            // The exe was never replaced: only make sure the service runs.
            var running = Start(host);
            return End(host, Result(marker, UpdateResult.Failed, "the update did not finish"), cleanUp: running);
        }
        if (installed is null || installed != AppVersion.Parse(marker.To))
            return RollBack(host, marker, "the update did not finish");

        string? why = null;
        try { why = host.CheckHealth(To(marker), tray: false, FirstHeartbeatAtStartUp); }
        catch (Exception ex) { why = "the health check failed: " + ex.Message; }
        return why is null ? End(host, Result(marker, UpdateResult.Ok, null), cleanUp: true) : RollBack(host, marker, why);
    }

    /// <summary>
    /// The old exe goes back FIRST, so that if Windows restarts a crashed service by itself it already starts the old one.
    /// Settings are back before a service that will not stop is killed, for the same reason. Each step runs even when an
    /// earlier one fails.
    /// </summary>
    private static UpdateResult RollBack(IUpdateHost host, UpdateMarker marker, string why)
    {
        Try(host.CloseTrays);
        Try(() => host.WriteMarker(marker with { RollingBack = true }));
        var exeBack = Try(host.RestorePreviousExe);
        var stopped = false;
        Try(() => stopped = host.StopService(StopWait));
        Try(() => host.RestoreSettings(marker));
        if (!stopped) Try(host.KillService);
        var running = Start(host);
        Try(host.StartTray);

        if (!exeBack) why += "; the previous version could not be put back";
        if (!running) why += "; Gust could not be restarted";
        return End(host, Result(marker, UpdateResult.Failed, why), cleanUp: exeBack && running);
    }

    private static bool Start(IUpdateHost host)
    {
        var running = false;
        for (var i = 0; i < StartTries && !running; i++) Try(() => running = host.StartService());
        return running;
    }

    private static UpdateResult End(IUpdateHost host, UpdateResult result, bool cleanUp)
    {
        Try(() => host.Report(result));
        if (cleanUp) Try(host.Cleanup);
        return result;
    }

    private static AppVersion To(UpdateMarker marker) =>
        AppVersion.Parse(marker.To) ?? throw new InvalidOperationException($"'{marker.To}' is not a version.");

    private static UpdateResult Result(UpdateMarker marker, string state, string? reason) => new(marker.Id, state, marker.From, marker.To, reason);

    /// <summary>One step that must not stop the ones after it. The host logs its own errors.</summary>
    private static bool Try(Action step)
    {
        try
        {
            step();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
