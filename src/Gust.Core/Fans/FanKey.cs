namespace Gust.Core.Fans;

public static class FanSourceIds
{
    public const string Thermaltake = "tt";
    public const string Motherboard = "mb";
    public const string GraphicsCard = "gpu";
}

/// <summary>Identifies one fan. Text form: <c>source|device|index</c>.</summary>
public readonly record struct FanKey(string Source, string Device, int Index)
{
    public const int MaxLength = 200;

    public override string ToString() => $"{Source}|{Device}|{Index}";

    /// <summary>Accepts canonical text only.</summary>
    public static bool TryParse(string? text, out FanKey key)
    {
        key = default;
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength) return false;

        int first = text.IndexOf('|');
        int last = text.LastIndexOf('|');
        if (first < 1 || last <= first + 1) return false; // empty source, or empty device

        var source = text.Substring(0, first);
        if (source.Length > 8) return false;
        foreach (var c in source)
            if (!(c is >= 'a' and <= 'z' || c is >= '0' and <= '9')) return false;

        var indexText = text.Substring(last + 1);
        if (indexText.Length == 0 || indexText.Length > 9) return false;
        if (indexText.Length > 1 && indexText[0] == '0') return false;
        foreach (var c in indexText)
            if (c is < '0' or > '9') return false;

        key = new FanKey(source, text.Substring(first + 1, last - first - 1), int.Parse(indexText));
        return true;
    }
}
