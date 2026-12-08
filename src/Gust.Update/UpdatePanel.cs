namespace Gust.Update;

/// <summary>The lines the Settings page says about updating.</summary>
public static class UpdateText
{
    public const string Checking = "Checking...";
    public const string UpToDate = "You have the newest version.";
    public const string Unreachable = "Could not reach GitHub. Try again later.";
    public const string NotSigned = "That release is not signed by Gust. Nothing was changed.";
    public const string Unusable = "The newest release cannot be used by this version. Nothing was changed.";
    public const string NoKeys = "This build cannot check for updates.";
    public const string Permission = "Windows will ask permission. Gust closes for a few seconds and fans run at full speed meanwhile.";
    public const string NothingChanged = "Nothing was changed.";
    public const string NotDownloaded = "The download did not finish. Nothing was changed. Try again.";
    public const string OtherAccount = "Sign in as an administrator to update.";
    public const string Refused = "That download did not pass the check. Nothing was changed. See the log.";
    public const string Busy = "An update is already running.";
    public const string CouldNotStart = "The update could not start. Nothing was changed. See the log.";
    public const string Applying = "Updating. Gust closes and comes back by itself.";
    public const string InstallFirst = "To use Update now, install Gust once: run this file with --install.";
    public const string RestartFirst = "Quit Gust and start it again before updating.";

    public static string Available(AppVersion version) => $"{version} is available";

    /// <summary>The line for how <c>--apply-update</c> ended; null when it took over (the result file tells the rest).</summary>
    public static string? ForExit(ApplyExit exit) => exit switch
    {
        ApplyExit.HandedOver => null,
        ApplyExit.OtherAccount => OtherAccount,
        ApplyExit.Refused => Refused,
        ApplyExit.Busy => Busy,
        _ => CouldNotStart,
    };
}

/// <summary>Whether the running tray may start an update.</summary>
public enum UpdateStanding
{
    Ready,

    /// <summary>Not the installed copy: there is nothing to replace from here.</summary>
    NotInstalled,

    /// <summary>The installed file is another version than this tray (a rollback happened under it).</summary>
    StaleTray,
}

/// <summary>What the update panel on the Settings page shows at one moment.</summary>
/// <param name="Notes">The release's own words, from its signed manifest, shown as plain text.</param>
/// <param name="CanCheck">"Check for updates" is pressable.</param>
public sealed record PanelView(string? Line, string? Notes = null, bool CanCheck = false, bool UpdateNow = false, bool Continue = false,
    bool Cancel = false)
{
    public static PanelView Idle { get; } = new(null, CanCheck: true);
    public static PanelView Checking { get; } = new(UpdateText.Checking);
    public static PanelView Applying { get; } = new(UpdateText.Applying);

    /// <summary>A line and nothing more to do than check again.</summary>
    public static PanelView Said(string line) => new(line, CanCheck: true);

    public static PanelView After(CheckResult found, UpdateStanding standing)
    {
        ArgumentNullException.ThrowIfNull(found);
        if (found is not { Outcome: CheckOutcome.Available, Manifest: { } manifest })
        {
            return Said(found.Outcome switch
            {
                CheckOutcome.UpToDate => UpdateText.UpToDate,
                CheckOutcome.NotSigned => UpdateText.NotSigned,
                CheckOutcome.Unusable => UpdateText.Unusable,
                CheckOutcome.NoKeys => UpdateText.NoKeys,
                _ => UpdateText.Unreachable,
            });
        }
        var line = UpdateText.Available(manifest.Version);
        return standing switch
        {
            UpdateStanding.NotInstalled => new PanelView($"{line}. {UpdateText.InstallFirst}", manifest.Notes, CanCheck: true),
            UpdateStanding.StaleTray => new PanelView($"{line}. {UpdateText.RestartFirst}", manifest.Notes, CanCheck: true),
            _ => new PanelView(line, manifest.Notes, CanCheck: true, UpdateNow: true),
        };
    }

    /// <summary>After "Update now", before anything is fetched.</summary>
    public static PanelView Ask(CheckResult found)
    {
        ArgumentNullException.ThrowIfNull(found);
        return new PanelView(UpdateText.Permission, found.Manifest?.Notes, Continue: true, Cancel: true);
    }

    public static PanelView Downloading(int percent) => new($"Downloading... {percent}%", Cancel: true);
}

/// <summary>
/// The one update this tray may be applying, and the window showing it. A window opened meanwhile is the one told how it
/// ended; the one that started it may be closed by then. UI thread only.
/// </summary>
public sealed class ApplyingState
{
    private Action<PanelView>? _window;

    public bool Applying { get; private set; }

    /// <summary>A window opens: it will be told the end of an update. Returns what it shows now.</summary>
    public PanelView Watch(Action<PanelView> show)
    {
        _window = show;
        return Applying ? PanelView.Applying : PanelView.Idle;
    }

    /// <summary>A window closes, and is not kept alive from here.</summary>
    public void Leave(Action<PanelView> show)
    {
        if (_window == show) _window = null;
    }

    public void Began() => Applying = true;

    public void Ended(PanelView view)
    {
        Applying = false;
        _window?.Invoke(view);
    }
}

/// <summary>What the tray says, once, about an update that ran.</summary>
public static class ResultNotice
{
    /// <param name="seenId">The id of the last result already announced.</param>
    /// <param name="installedNow">The version of the installed file as it is now; a rollback that gave up leaves the new one.</param>
    public static string? For(UpdateResult? result, string? seenId, string? installedNow)
    {
        if (result is null || result.Id == seenId || installedNow is null) return null;
        // A result about versions neither of which is installed is from before something else was put there: old news.
        if (installedNow != result.From && installedNow != result.To) return null;
        return result.State switch
        {
            UpdateResult.Ok when installedNow == result.To => $"Updated to {result.To}",
            UpdateResult.Failed when installedNow == result.To =>
                $"The update to {result.To} did not finish cleanly. {result.To} is installed. See the log.",
            UpdateResult.Failed => $"The update failed; you are still on {installedNow}. See the log.",
            _ => null,
        };
    }

    /// <summary>Whether to read the result file again shortly.</summary>
    /// <param name="awaiting">This tray has just handed an update over and has not seen what became of it.</param>
    public static bool KeepLooking(UpdateResult? result, string? seenId, bool awaiting)
    {
        if (result is null || result.Id == seenId) return awaiting;
        return result.State == UpdateResult.Running;
    }
}
