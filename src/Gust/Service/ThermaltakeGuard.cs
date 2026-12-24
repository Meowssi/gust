using System.Diagnostics;
using System.Xml.Linq;
using Gust.Core.Install;
using Gust.Core.Logging;
using Gust.Install;

namespace Gust.Service;

/// <summary>
/// Keeps Thermaltake's own app away from the controllers (spec §8 Thermaltake's app): <see cref="KillRunning"/>
/// (every 2 s, on the guard thread) ends <c>TTRGBPlus</c>, <c>TTRGBPLUSGUI_V3</c> and <c>Thermaltake Tool</c>
/// with their process trees; <see cref="DisableStartupTask"/> (once at start, off the guard thread) disables the <c>TT RGB PLUS</c>
/// scheduled task if it is enabled, because Thermaltake's <c>startautorun.bat</c> can re-create it.
/// KillRunning is not thread-safe: only the guard thread calls it.
/// </summary>
public sealed class ThermaltakeGuard
{
    public const string TaskName = "TT RGB PLUS";

    private static readonly TimeSpan SchtasksTimeout = TimeSpan.FromSeconds(15);
    private static readonly XNamespace TaskXml = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    private readonly FileLog _log;
    private HashSet<int> _seen = [];

    public ThermaltakeGuard(FileLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        _log = log;
    }

    /// <summary>One round on its own list of processes (the installer).</summary>
    public void KillRunning()
    {
        var processes = Process.GetProcesses();
        try { KillRunning(processes); }
        finally { foreach (var p in processes) p.Dispose(); }
    }

    /// <summary>Ends every Thermaltake process found. Logged once per process id (a kill that fails is logged once too).</summary>
    /// <param name="processes">Every running process, listed once per round for this and <see cref="FanAppGuard"/>; the caller disposes them.</param>
    public void KillRunning(IReadOnlyList<Process> processes)
    {
        ArgumentNullException.ThrowIfNull(processes);
        var seen = new HashSet<int>();
        foreach (var p in processes)
        {
            string name;
            try { name = p.ProcessName; }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { continue; } // already gone
            if (!ThermaltakeApp.ProcessNames.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;

            var id = p.Id;
            seen.Add(id);
            var first = !_seen.Contains(id);
            try
            {
                p.Kill(entireProcessTree: true);
                if (first) _log.Info($"Closed Thermaltake's {name}.exe (process {id}) so it cannot change fan speeds");
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or AggregateException)
            {
                if (first) _log.Error($"Could not close Thermaltake's {name}.exe (process {id}): {ex.Message}; retrying every 2 s");
            }
        }
        _seen = seen; // ids no longer running are forgotten, so a reused id is logged again
    }

    /// <summary>
    /// If the task exists and is enabled: disables it, logs, and records <c>ttTaskDisabledByGust: true</c> in
    /// install-state.json (so uninstall can turn it back on). A missing task changes nothing. When
    /// install-state.json exists but cannot be read, the task is left enabled and the file untouched: a
    /// disable that cannot be recorded could never be undone, and a rewritten file would lose its
    /// <c>saved100</c> marks. Safe to run off the guard thread (it shares nothing with <see cref="KillRunning"/>).
    /// </summary>
    public void DisableStartupTask()
    {
        var (code, xml) = Schtasks("/Query", "/TN", TaskName, "/XML");
        if (code != 0)
        {
            // No such task (or it cannot be read): nothing to disable. Logged, so "details in the log" holds.
            _log.Info($"Thermaltake's \"{TaskName}\" task not found or not readable (schtasks /Query exit {code}): {xml.Trim()}");
            return;
        }
        bool enabled;
        try { enabled = IsEnabled(xml); }
        catch (Exception ex) when (ex is System.Xml.XmlException or InvalidOperationException)
        {
            _log.Error($"Could not read Thermaltake's \"{TaskName}\" task: {ex.Message}");
            return;
        }
        if (!enabled)
        {
            _log.Info($"Thermaltake's \"{TaskName}\" startup task is already disabled (schtasks /Query exit 0)");
            return;
        }

        var path = DataFolder.InstallStatePath;
        var state = InstallState.Load(path);
        if (!state.IsReadable)
        {
            _log.Error($"Thermaltake's \"{TaskName}\" startup task is enabled, but {path} cannot be read ({state.Error}); "
                + "the task is left enabled and the file untouched (Thermaltake's app is still closed every 2 s)");
            return;
        }

        var (changeCode, output) = Schtasks("/Change", "/TN", TaskName, "/DISABLE");
        if (changeCode != 0)
        {
            _log.Error($"Could not disable Thermaltake's \"{TaskName}\" startup task (schtasks exit {changeCode}): {output.Trim()}");
            return;
        }
        _log.Info($"Disabled Thermaltake's \"{TaskName}\" startup task (schtasks /Change exit 0): {output.Trim()}");
        state.MarkTtTaskDisabled();
        try { state.Save(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Error($"Could not record the disabled task in {path}: {ex.Message}");
        }
    }

    /// <summary>A task is enabled unless its Settings say <c>&lt;Enabled&gt;false&lt;/Enabled&gt;</c> (absent means enabled).</summary>
    private static bool IsEnabled(string xml)
    {
        var start = xml.IndexOf('<');
        if (start > 0) xml = xml[start..];
        var doc = XDocument.Parse(xml);
        var enabled = doc.Root?.Element(TaskXml + "Settings")?.Element(TaskXml + "Enabled")?.Value;
        return enabled is null || !string.Equals(enabled.Trim(), "false", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Runs schtasks.exe from System32 (never from PATH); a run that does not finish in 15 s is ended and counts as failed.</summary>
    private (int ExitCode, string Output) Schtasks(params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi);
            if (p is null) return (-1, "schtasks did not start");
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(SchtasksTimeout))
            {
                try { p.Kill(); } catch (Exception) { /* it may have just ended */ }
                return (-1, "schtasks did not finish in 15 s");
            }
            p.WaitForExit(); // the output readers finish too
            return (p.ExitCode, stdout.Result + stderr.Result);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            _log.Error($"Could not run schtasks: {ex.Message}");
            return (-1, ex.Message);
        }
    }
}
