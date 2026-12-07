namespace Gust.Core.Tray;

/// <summary>
/// The wizard's "find this fan by sound" rule (spec §11 step 5): it only ever raises a speed. Built and tested here for the later
/// service-side identify command; nothing in the tray or the service calls it yet (this piece writes no speed).
/// </summary>
public static class IdentifyRule
{
    public const int Full = 100;

    /// <summary>
    /// The speed to write to identify a fan now at <paramref name="currentPercent"/> (null when unknown): 100, or null (refuse) when
    /// <paramref name="requestedPercent"/> would be lower than the fan runs now, or is outside 0-100.
    /// </summary>
    public static int? Raise(int? currentPercent, int requestedPercent)
    {
        if (requestedPercent is < 0 or > 100) return null;
        if (currentPercent is { } now && requestedPercent < now) return null;
        return requestedPercent;
    }

    /// <summary>
    /// What "put it back" means: a fan Gust controls goes back to the speed it had (never below what it ran at before, and 100 when that
    /// is unknown); a fan left alone goes back to its own hardware control (null: write nothing).
    /// </summary>
    public static int? Restore(bool controlled, int? previousPercent) => controlled ? previousPercent ?? Full : null;
}
