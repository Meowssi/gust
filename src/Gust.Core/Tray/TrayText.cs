using System.Globalization;
using System.Text.RegularExpressions;
using Gust.Core.Control;
using Gust.Core.Ipc;

namespace Gust.Core.Tray;

/// <summary>The tray's short texts (spec §8 Tray: the tooltip shows CPU and GPU temperature and the mode).</summary>
public static class TrayText
{
    /// <summary>The tooltip limit the tray keeps to (the classic notification-area limit).</summary>
    public const int MaxTooltipLength = 63;

    private const string WatchdogSuffix = " · fans 100%";

    /// <summary>
    /// <c>CPU 54°C · GPU 47°C · Auto</c>; "Gust · no service" before any state. While the tray watchdog is
    /// writing, " · fans 100%" is added. Never longer than <see cref="MaxTooltipLength"/>.
    /// </summary>
    public static string Tooltip(State? state, bool watchdogActive)
    {
        var text = state is null
            ? "Gust · no service"
            : $"CPU {Temperature(state.CpuC)} · GPU {Temperature(state.GpuC)} · {ModeText(state)}";
        if (watchdogActive) text += WatchdogSuffix;
        return text.Length <= MaxTooltipLength ? text : text[..MaxTooltipLength];
    }

    /// <summary>"Max now" while it is on, else the mode the control groups share, or "Mixed" when they disagree.</summary>
    public static string ModeText(State state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.MaxNow) return "Max now";
        return StateView.OverallMode(state) switch
        {
            FanMode.Auto => "Auto",
            FanMode.Manual => "Manual",
            _ => "Mixed",
        };
    }

    /// <summary>A whole-degree temperature ("54°C"), or "--" when there is no reading.</summary>
    public static string Temperature(double? c) =>
        c is { } v && double.IsFinite(v)
            ? Math.Round(v, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + "°C"
            : "--";

    /// <summary>
    /// The service's line for the normal start-up wait (all fans 100% until the first readings; SafetyMonitor's
    /// text). The window shows it; it is not an alarm, so it turns nothing red and pops no notification.
    /// </summary>
    public const string WaitingLine = "Waiting for temperature readings";

    public static bool IsAlarm(string line) => !string.Equals(line, WaitingLine, StringComparison.Ordinal);

    /// <summary>
    /// Lines in <paramref name="now"/> that were not in <paramref name="before"/>, each once, in order (one
    /// notification each). A countdown ("not read for 12 s", "resuming in 30 s") does not make a line new.
    /// </summary>
    public static IReadOnlyList<string> NewAlarms(IReadOnlyList<string> before, IReadOnlyList<string> now)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(now);
        var seen = new HashSet<string>(before.Select(AlarmKey), StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var line in now)
            if (seen.Add(AlarmKey(line))) result.Add(line);
        return result;
    }

    private static readonly Regex Seconds = new(@"\b\d+ s\b", RegexOptions.CultureInvariant);

    private static string AlarmKey(string line) => Seconds.Replace(line, "# s");
    // ---- Motherboard fans (the window's board rows) ----

    public const string BoardSectionTitle = "Motherboard fans";
    public const string SwitchOn = "Gust controls it";
    public const string SwitchOff = "Left alone";
    public const string SwitchReleasing = "Giving back to the board…";
    public const string SwitchReleasingCard = "Giving back to the card…";

    /// <summary>The switch text while a fan is being given back: to the board, or to the graphics card ("gpu" fan keys).</summary>
    public static string Releasing(string fanKey) =>
        fanKey is not null && fanKey.StartsWith(Fans.FanSourceIds.GraphicsCard + "|", StringComparison.Ordinal) ? SwitchReleasingCard : SwitchReleasing;
    public const string CannotControl = "Can't be controlled";
    public const string OtherWriter = "Another app may be writing this fan";
    public const string PumpGroupNote = "Pump · 70% minimum";
    public const string NoBoard = "Motherboard fans: not available on this board";
    public const string LookingForBoard = "Looking for motherboard fans…";
    public const string BoardNeedsDriver = "Motherboard fans: needs driver (PawnIO). Run the Gust installer again to add it.";
    public const string BoardFanNotFound = "Not found";

    // ---- Graphics card fans (the window's card rows) ----

    public const string GpuSectionTitle = "Graphics card fans";
    public const string LookingForGpu = "Looking for graphics card fans…";
    public const string NoGpu = "Graphics card fans: none found that Gust can read";

    /// <summary>
    /// The note under the graphics card section when it has no rows (no "gpu" device at all; a gone one keeps its rows); null when it
    /// has rows. "Looking…" for the first 15 s after the state stream started, then "none found". A card whose fans offer no control
    /// shows its rows with "Can't be controlled" instead.
    /// </summary>
    public static string? GpuNote(State s, TimeSpan sinceStreamStart)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Controllers.Any(c => c.Source == Fans.FanSourceIds.GraphicsCard)) return null;
        return sinceStreamStart < BoardSearchTime ? LookingForGpu : NoGpu;
    }

    /// <summary>The confirm shown before a graphics card fan is given back to the card.</summary>
    public const string CardHandBackWarning =
        "Give this fan back to the graphics card? It should go back to the card's own speed. If it doesn't, restart the PC.";

    /// <summary>How long after the state stream starts the window keeps saying it is looking, before "not available on this board".</summary>
    public static readonly TimeSpan BoardSearchTime = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The note under the motherboard section when it has no rows (no "mb" device at all; a gone one keeps its rows); null when it has
    /// rows. PawnIO missing comes first (the board cannot be read without it); else "Looking…" for the first 15 s after the state stream
    /// started, then "not available on this board".
    /// </summary>
    public static string? BoardNote(State s, TimeSpan sinceStreamStart)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Controllers.Any(c => c.Source == Fans.FanSourceIds.Motherboard)) return null;
        if (s.PawnIoMissing) return BoardNeedsDriver;
        return sinceStreamStart < BoardSearchTime ? LookingForBoard : NoBoard;
    }

    /// <summary>The confirm shown before a fan named like a pump leaves a pump group (<see cref="StateView.PumpLeavesPumpGroup"/>).</summary>
    public const string PumpMoveWarning = "Move the pump out of the pump group? Its lowest speed drops from 70% to 30%.";

    /// <summary>The question before a motherboard or graphics card fan is given back; null when Gust does not run it (nothing to ask).</summary>
    public static string? HandBackQuestion(BoardFanRow? row) =>
        row is not { Controlled: true, Releasing: false } ? null
        : row.FanKey.StartsWith(Fans.FanSourceIds.GraphicsCard + "|", StringComparison.Ordinal) ? CardHandBackWarning
        : HandBackWarning(row.InPumpGroup);

    /// <summary>The confirm shown before a fan is given back to the motherboard. A board may run a pump far below Gust's 70%.</summary>
    public static string HandBackWarning(bool pump) => pump
        ? "Give the pump back to the motherboard? The board then picks its speed, which can be below the 70% Gust keeps it at. If it doesn't go back to its usual speed, restart the PC."
        : "Give this fan back to the motherboard? It should go back to the board's own speed. If it doesn't, restart the PC.";

    /// <summary>The line for an app the user set to close on its own, while it cannot fight Gust (not running, or no board fan controlled).</summary>
    public static string FanAppAutoCloseLine(string name, bool running) => running
        ? $"{name} is running. Gust closes it whenever it runs."
        : $"Gust closes {name} whenever it runs.";

    /// <summary>The one banner shown while other fan apps run and Gust controls a motherboard or graphics card fan.</summary>
    public static string FanAppsBanner(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var list = names.Count <= 1 ? string.Join("", names) : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
        return $"{list} {(names.Count == 1 ? "is" : "are")} running and may fight Gust over the fans it controls.";
    }

    public const string CloseApps = "Close them";
    public const string CloseApp = "Close it";
    public const string HideBanner = "Hide";

    /// <summary>The line under the motherboard fans about headers with nothing plugged in; null when there is nothing to say.</summary>
    public static string? EmptyHeadersLine(int hidden, bool showing) =>
        showing ? "Showing empty headers" : hidden switch { 0 => null, 1 => "1 empty header hidden", _ => $"{hidden} empty headers hidden" };

    /// <summary>A header Gust controls with nothing spinning on it: the short text in the speed column, and its tooltip.</summary>
    public const string NoFanShort = "No fan";
    public const string NothingSpinning = "Nothing spinning. Is a fan plugged in?";

    /// <summary>The line under the motherboard fans about headers Gust drives with nothing on them; null when there are none.</summary>
    public static string? EmptyDrivenLine(int count) => count switch
    {
        0 => null,
        1 => "1 header Gust drives has no fan on it.",
        _ => $"{count} headers Gust drives have no fans on them.",
    };

    public static string GiveBack(int count) => count == 1 ? "Give it back" : "Give them back";
}
