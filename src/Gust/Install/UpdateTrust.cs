using System.Diagnostics;
using Gust.Update;
#if DEBUG
using System.Text.Json;
#endif

namespace Gust.Install;

/// <summary>
/// Which keys this build accepts, which build it is, and where the update files live. Debug builds only may also trust a
/// test key named in <c>update-test.json</c> beside the installed exe (a folder only administrators can write). Release
/// builds have no override of any kind.
/// </summary>
internal static class UpdateTrust
{
#if GUST_AI
    public const string Flavor = Flavors.Ai;
#else
    public const string Flavor = Flavors.Standard;
#endif

    public static UpdatePaths Paths { get; } = new(Installer.InstallDir, DataFolder.Root);

    public static IReadOnlyList<string> Keys
    {
        get
        {
#if DEBUG
            if (TestSetting("publicKey") is { } test) return [.. UpdateKeys.PublicKeys, test];
#endif
            return UpdateKeys.PublicKeys;
        }
    }

    /// <summary>Where the tray looks for releases: GitHub, or in a Debug build the test folder when one is set.</summary>
    public static IUpdateSource Source()
    {
#if DEBUG
        if (TestSetting("feed") is { } feed) return new FolderUpdateSource(feed);
#endif
        return HttpUpdateSource.Create();
    }

    /// <summary>The version of the installed file as it is now, or null.</summary>
    public static string? InstalledNow()
    {
        try
        {
            return AppVersion.Parse(FileVersionInfo.GetVersionInfo(Installer.InstalledExe).ProductVersion)?.ToString();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

#if DEBUG
    private static string? TestSetting(string name)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(Paths.TestFile));
            return document.RootElement.TryGetProperty(name, out var value) ? value.GetString() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }
#endif
}
