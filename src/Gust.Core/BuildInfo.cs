using System.Reflection;

namespace Gust.Core;

/// <summary>Which build this is, for the logs and the Settings page, so a tester's report names it.</summary>
public static class BuildInfo
{
    /// <summary>The release number from Directory.Build.props, with the commit it was built from.</summary>
    public static string Version { get; } =
        Describe(typeof(BuildInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    /// <summary>"2.0.0-beta.4+0123abc…" becomes "2.0.0-beta.4 (0123abc)".</summary>
    public static string Describe(string? informational)
    {
        if (string.IsNullOrEmpty(informational)) return "unknown";
        var plus = informational.IndexOf('+');
        if (plus < 0) return informational;
        var number = informational[..plus];
        var commit = informational[(plus + 1)..];
        return commit.Length == 0 ? number : $"{number} ({commit[..Math.Min(7, commit.Length)]})";
    }
}
