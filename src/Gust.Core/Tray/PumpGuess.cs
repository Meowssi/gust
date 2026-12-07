using Gust.Core.Fans;
using Gust.Core.Ipc;

namespace Gust.Core.Tray;

/// <summary>The motherboard headers the wizard suggests are pumps (spec §11 step 6). The user always confirms.</summary>
public static class PumpGuess
{
    /// <summary>
    /// A header is suspected when its name says pump or AIO, or it is the CPU fan header and the cooler is liquid. Headers already in a
    /// pump group are listed too (ticked). A fan with no speed reading and a name that does not say pump is not suspected.
    /// </summary>
    public static IReadOnlyList<string> Suspects(State s, bool coolerIsLiquid)
    {
        ArgumentNullException.ThrowIfNull(s);
        var pumpKeys = s.Groups.Where(g => g.Kind == GroupKind.Pump).SelectMany(g => g.FanKeys).ToHashSet(StringComparer.Ordinal);
        var list = new List<string>();
        foreach (var row in StateView.BoardFans(s))
        {
            if (row.Gone) continue;
            if (pumpKeys.Contains(row.FanKey) || NamedLikePump(row.Name) || coolerIsLiquid && NamedLikeCpuHeader(row.Name)) list.Add(row.FanKey);
        }
        return list;
    }

    public static bool NamedLikePump(string name) =>
        name.Contains("pump", StringComparison.OrdinalIgnoreCase) || name.Contains("aio", StringComparison.OrdinalIgnoreCase)
        || name.Contains("water", StringComparison.OrdinalIgnoreCase) || name.Contains("liquid", StringComparison.OrdinalIgnoreCase);

    public static bool NamedLikeCpuHeader(string name) =>
        name.Contains("cpu", StringComparison.OrdinalIgnoreCase) && name.Contains("fan", StringComparison.OrdinalIgnoreCase);
}
