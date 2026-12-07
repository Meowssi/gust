namespace Gust.Core.Tray;

/// <summary>The window's four looks (spec "Window looks").</summary>
public enum ThemeName
{
    MacLight,
    MacDark,
    GlassLight,
    GlassDark,
}

/// <summary>Names of the looks, and how the saved choice is read.</summary>
public static class ThemeChoice
{
    public const ThemeName Default = ThemeName.MacDark;

    public static IReadOnlyList<ThemeName> All { get; } = [ThemeName.MacLight, ThemeName.MacDark, ThemeName.GlassLight, ThemeName.GlassDark];

    public static string Label(ThemeName t) => t switch
    {
        ThemeName.MacLight => "Mac Light",
        ThemeName.MacDark => "Mac Dark",
        ThemeName.GlassLight => "Glass Light",
        ThemeName.GlassDark => "Glass Dark",
        _ => t.ToString(),
    };

    /// <summary>
    /// The saved choice. The three looks Gust had before map to the Mac one of the same brightness, so nobody's window turns from
    /// dark to light (or back) by updating. Anything else unknown is <see cref="Default"/>.
    /// </summary>
    public static ThemeName Parse(string? saved) => saved switch
    {
        "Light" => ThemeName.MacLight,
        "Storm" or "Graphite" => ThemeName.MacDark,
        _ => All.FirstOrDefault(t => t.ToString() == saved, Default),
    };
}
