using System.Diagnostics;
using Gust.Core.Engine;
using Gust.Core.Fans;
using Gust.Core.Logging;

namespace Gust.Service;

/// <summary>
/// Looks for other fan apps every 2 s (on the guard thread, after the Thermaltake check). It reports which ones run, and ends
/// only the ones the user chose: an app set to "always close it", or one the user asked to close once. Nothing else is
/// ever ended. Only the guard thread calls <see cref="Check"/>.
/// </summary>
public sealed class FanAppGuard
{
    private readonly FileLog _log;
    private readonly HashSet<string> _failing = [];   // app ids whose kill failure is already logged

    public FanAppGuard(FileLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        _log = log;
    }

    public void Check(GustEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        var processes = Process.GetProcesses();
        try
        {
            var names = new List<string>(processes.Length);
            foreach (var p in processes)
            {
                try { names.Add(p.ProcessName); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { /* already gone */ }
            }
            var running = FanAppRules.Running(names);
            engine.SetRunningFanApps(running);

            var always = new HashSet<string>(engine.AutoCloseFanApps, StringComparer.Ordinal);
            var once = new HashSet<string>(engine.TakeFanAppCloses(), StringComparer.Ordinal);
            foreach (var app in KnownFanApps.All)
            {
                if (!always.Contains(app.Id))
                {
                    // No longer set to always close: its next close (a one-time one, or after it is set again) is logged afresh.
                    _log.ClearOnce(ClosedKey(app.Id));
                    _failing.Remove(app.Id);
                }
                if ((always.Contains(app.Id) || once.Contains(app.Id)) && running.Any(r => r.Id == app.Id))
                    Close(app, processes, always.Contains(app.Id));
            }
        }
        finally
        {
            foreach (var p in processes) p.Dispose();
        }
    }

    private static string ClosedKey(string id) => "fanapp-closed:" + id;

    /// <param name="always">Set to always close: it is tried again every 2 s, and an app that keeps relaunching is logged once.</param>
    private void Close(KnownFanApp app, Process[] processes, bool always)
    {
        var killed = false;
        string? failure = null;
        foreach (var p in processes)
        {
            try
            {
                if (!app.ProcessNames.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase)) continue;
                p.Kill(); // only the listed process: anything it started (a browser, a game) is not the user's choice
                killed = true;
            }
            catch (InvalidOperationException) { /* already exiting: neither a success nor a failure */ }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or NotSupportedException or AggregateException)
            {
                failure = ex.Message;
            }
        }
        if (killed)
        {
            if (always) _log.Once(ClosedKey(app.Id), $"Closed {app.Name} (the user chose to always close it); closing it again whenever it starts");
            else _log.Info($"Closed {app.Name} (the user chose this)");
        }
        if (failure is not null)
        {
            if (!always) _log.Error($"Could not close {app.Name}: {failure}");
            else if (_failing.Add(app.Id)) _log.Error($"Could not close {app.Name}: {failure}; retrying every 2 s");
        }
        else if (killed) _failing.Remove(app.Id);
    }
}
