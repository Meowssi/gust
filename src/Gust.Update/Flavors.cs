namespace Gust.Update;

/// <summary>The two builds and their fixed file names. An older Gust reads these names in a newer release, so they never change.</summary>
public static class Flavors
{
    public const string Standard = "standard";
    public const string Ai = "ai";

    /// <summary>The exe inside the build's zip.</summary>
    public static string ExeName(string flavor) => $"{Prefix(flavor)}.exe";

    /// <summary>The release asset holding the build.</summary>
    public static string ZipName(string flavor, AppVersion version) => $"{Prefix(flavor)}-v{version}.zip";

    private static string Prefix(string flavor) => flavor switch
    {
        Standard => "Gust",
        Ai => "Gust-AI",
        _ => throw new ArgumentException($"'{flavor}' is not a build of Gust.", nameof(flavor)),
    };
}
