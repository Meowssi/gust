namespace Gust.Core.Fans;

public static class FanAppRules
{
    /// <summary>Known apps with at least one running process name (case-insensitive), in All's order.</summary>
    public static IReadOnlyList<KnownFanApp> Running(IEnumerable<string> runningProcessNames)
    {
        ArgumentNullException.ThrowIfNull(runningProcessNames);
        var names = new HashSet<string>(runningProcessNames.Where(n => n is not null), StringComparer.OrdinalIgnoreCase);
        return [.. KnownFanApps.All.Where(a => a.ProcessNames.Any(names.Contains))];
    }

    /// <summary>The running apps Gust closes on its own: only ids in <paramref name="autoClose"/>.</summary>
    public static IReadOnlyList<KnownFanApp> ToClose(IReadOnlyList<KnownFanApp> running, IReadOnlyCollection<string> autoClose)
    {
        ArgumentNullException.ThrowIfNull(running);
        ArgumentNullException.ThrowIfNull(autoClose);
        return [.. running.Where(a => autoClose.Contains(a.Id))];
    }
}
