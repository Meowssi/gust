using System.Globalization;
using System.Text.RegularExpressions;

namespace Gust.Update;

/// <summary>
/// A Gust release number: <c>X.Y.Z</c> or <c>X.Y.Z-beta.N</c>, nothing else. Ordered by number, then beta number; a final is
/// newer than any beta of the same number.
/// </summary>
public sealed partial record AppVersion(int Major, int Minor, int Patch, int? Beta) : IComparable<AppVersion>
{
    // [0-9], not \d (which takes other scripts' digits); \z, not $ (which allows a trailing newline).
    [GeneratedRegex(@"\A([0-9]{1,9})\.([0-9]{1,9})\.([0-9]{1,9})(?:-beta\.([0-9]{1,9}))?(?:\+[0-9A-Za-z.-]*)?\z")]
    private static partial Regex Shape();

    public bool IsBeta => Beta is not null;

    /// <summary>The version in the text, a <c>+commit</c> tail dropped; null when it is not one.</summary>
    public static AppVersion? Parse(string? text)
    {
        if (text is null || Shape().Match(text) is not { Success: true } m) return null;
        return new AppVersion(Number(1), Number(2), Number(3), m.Groups[4].Success ? Number(4) : null);

        int Number(int group) => int.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>The version of a release tag, <c>v</c> and all; null for any other tag.</summary>
    public static AppVersion? FromTag(string? tag) =>
        tag is ['v', ..] && !tag.Contains('+') ? Parse(tag[1..]) : null;

    /// <summary>True when an install of <paramref name="installed"/> may take <paramref name="candidate"/>: strictly newer, and a final takes finals only.</summary>
    public static bool Offers(AppVersion installed, AppVersion candidate)
    {
        ArgumentNullException.ThrowIfNull(installed);
        ArgumentNullException.ThrowIfNull(candidate);
        return candidate.CompareTo(installed) > 0 && (installed.IsBeta || !candidate.IsBeta);
    }

    public int CompareTo(AppVersion? other)
    {
        if (other is null) return 1;
        var order = (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        return order != 0 ? order : (Beta ?? long.MaxValue).CompareTo(other.Beta ?? long.MaxValue);
    }

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}") + (Beta is { } b ? string.Create(CultureInfo.InvariantCulture, $"-beta.{b}") : "");
}
