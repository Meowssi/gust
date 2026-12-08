using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Gust.Core;
using Gust.Install;
using Gust.Update;

namespace Gust.Tray.Ui;

/// <summary>
/// "Check for updates" on the Settings page (update design §6.7). Gust goes online only from here, on a click. The tray
/// downloads; the installed Gust, with the administrator prompt, does the rest and trusts nothing the tray checked.
/// Whatever goes wrong ends as a line on the page, never as the tray's crash path.
/// </summary>
partial class DashboardWindow
{
    private const int PromptDeclined = 1223; // ERROR_CANCELLED

    /// <summary>While an elevated update runs, a window opened meanwhile offers nothing and is told how it ends.</summary>
    private static readonly ApplyingState Pending = new();

    private CheckResult? _found;
    private CancellationTokenSource? _updateWork;

    /// <summary>The tray's: an update was handed over; the argument is the id of the result that was there before it.</summary>
    internal Action<string?> UpdateHandedOver { get; set; } = _ => { };

    /// <summary>The tray has seen what became of the update (or given up waiting).</summary>
    internal static void UpdateIsOver(PanelView view) => Pending.Ended(view);

    private static string DownloadFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "Gust", "update");

    private void SetUpUpdates()
    {
        UpdateCheck.Click += async (_, _) => await CheckForUpdates();
        UpdateNow.Click += (_, _) => { if (_found is { } found) ShowUpdate(PanelView.Ask(found)); };
        UpdateContinue.Click += async (_, _) => await DownloadAndApply();
        UpdateCancel.Click += (_, _) =>
        {
            if (_updateWork is { } work) work.Cancel(); // a download under way
            else if (_found is { } found) ShowUpdate(PanelView.After(found, Standing())); // "no" to the question
        };
        Closed += (_, _) =>
        {
            _updateWork?.Cancel();
            Pending.Leave(ShowUpdate);
        };
        ShowUpdate(Pending.Watch(ShowUpdate));
    }

    internal void ShowUpdate(PanelView view)
    {
        static Visibility Shows(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;
        UpdateLine.Text = view.Line ?? "";
        UpdateLine.Visibility = Shows(view.Line is not null);
        UpdateNotes.Text = view.Notes ?? "";
        UpdateNotes.Visibility = Shows(!string.IsNullOrWhiteSpace(view.Notes));
        UpdateCheck.IsEnabled = view.CanCheck;
        UpdateNow.Visibility = Shows(view.UpdateNow);
        UpdateContinue.Visibility = Shows(view.Continue);
        UpdateCancel.Visibility = Shows(view.Cancel);
    }

    private static UpdateStanding Standing()
    {
        if (!string.Equals(Environment.ProcessPath, Installer.InstalledExe, StringComparison.OrdinalIgnoreCase)) return UpdateStanding.NotInstalled;
        return UpdateTrust.InstalledNow() == BuildInfo.Number ? UpdateStanding.Ready : UpdateStanding.StaleTray;
    }

    private async Task CheckForUpdates()
    {
        if (Pending.Applying || _updateWork is not null || AppVersion.Parse(BuildInfo.Number) is not { } installed) return;
        using var work = new CancellationTokenSource();
        _updateWork = work;
        _found = null;
        ShowUpdate(PanelView.Checking);
        try
        {
            var source = UpdateTrust.Source();
            using var closing = source as IDisposable;
            var found = await UpdateChecker.CheckAsync(source, installed, UpdateTrust.Flavor, UpdateTrust.Keys, work.Token);
            if (found.Detail is { } why) _log.Info($"Update check: {found.Outcome}: {why}");
            _found = found;
            ShowUpdate(PanelView.After(found, Standing()));
        }
        catch (OperationCanceledException)
        {
            ShowUpdate(PanelView.Idle);
        }
        catch (Exception ex)
        {
            _log.Error($"Update check failed: {ex}");
            ShowUpdate(PanelView.Said(UpdateText.Unreachable));
        }
        finally
        {
            _updateWork = null;
        }
    }

    private async Task DownloadAndApply()
    {
        if (Pending.Applying || _updateWork is not null || _found is not { Outcome: CheckOutcome.Available } found) return;
        if (Standing() != UpdateStanding.Ready)
        {
            ShowUpdate(PanelView.After(found, Standing()));
            return;
        }
        using var work = new CancellationTokenSource();
        _updateWork = work;
        var downloading = true;
        ShowUpdate(PanelView.Downloading(0));
        try
        {
            var folder = DownloadFolder;
            var source = UpdateTrust.Source();
            using var closing = source as IDisposable;
            // Reports arrive after the fact, so one that is late must not paint over what came next.
            var percent = new Progress<int>(p => { if (downloading && !work.IsCancellationRequested) ShowUpdate(PanelView.Downloading(p)); });
            var fetched = await UpdateChecker.DownloadAsync(source, found, UpdateTrust.Flavor, folder, percent, work.Token);
            downloading = false;
            if (!fetched)
            {
                _log.Error("The update did not download, or what arrived is not what its manifest says");
                ShowUpdate(PanelView.Said(UpdateText.NotDownloaded));
                return;
            }
            work.Token.ThrowIfCancellationRequested(); // the window was closed as the download ended

            Pending.Began();
            ShowUpdate(PanelView.Applying);
            var before = UpdateResult.Load(UpdateTrust.Paths.Result)?.Id;
            _log.Info($"Starting the update to {found.Manifest!.Version}");
            var exit = await Task.Run(() => RunApply(folder)); // the prompt blocks until it is answered
            var line = exit is { } code ? UpdateText.ForExit(code) : UpdateText.NothingChanged;
            if (line is null)
            {
                UpdateHandedOver(before); // stays "Updating" until the tray learns more, or is replaced
                return;
            }
            _log.Info($"The update did not start: {line}");
            Pending.Ended(PanelView.Said(line)); // on whichever window is open now
        }
        catch (OperationCanceledException)
        {
            ShowUpdate(PanelView.Said(UpdateText.NothingChanged));
        }
        catch (Exception ex)
        {
            _log.Error($"The update could not start: {ex}");
            var view = PanelView.Said(UpdateText.CouldNotStart);
            if (Pending.Applying) Pending.Ended(view);
            else ShowUpdate(view);
        }
        finally
        {
            downloading = false;
            _updateWork = null;
        }
    }

    /// <summary>The installed Gust applies the download, asking for administrator rights. Null when the prompt was declined.</summary>
    private static ApplyExit? RunApply(string folder)
    {
        var start = new ProcessStartInfo(Installer.InstalledExe, $"--apply-update \"{folder}\"") { UseShellExecute = true, Verb = "runas" };
        try
        {
            using var process = Process.Start(start);
            if (process is null) return ApplyExit.Failed;
            process.WaitForExit();
            return (ApplyExit)process.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == PromptDeclined)
        {
            return null;
        }
    }

#if DEBUG
    /// <summary>Every state of the update panel, for <c>--tray-snapshot</c>. Made up; nothing is asked of anyone.</summary>
    private static IEnumerable<(string Name, PanelView View)> UpdateSnapshotViews()
    {
        var found = new CheckResult(CheckOutcome.Available, new UpdateManifest(AppVersion.Parse("2.1.1")!,
            "- Clearer fan curve.\n- Gust now remembers which page you were on.\n- Fix: the graph no longer jumps when the PC wakes up from sleep after a long time away.", []));
        yield return ("idle", PanelView.Idle);
        yield return ("checking", PanelView.Checking);
        yield return ("newest", PanelView.After(new CheckResult(CheckOutcome.UpToDate), UpdateStanding.Ready));
        yield return ("available", PanelView.After(found, UpdateStanding.Ready));
        yield return ("not-installed", PanelView.After(found, UpdateStanding.NotInstalled));
        yield return ("ask", PanelView.Ask(found));
        yield return ("downloading", PanelView.Downloading(42));
        yield return ("applying", PanelView.Applying);
        yield return ("not-signed", PanelView.After(new CheckResult(CheckOutcome.NotSigned), UpdateStanding.Ready));
    }
#endif
}
