namespace Gust.Update;

/// <summary>The largest and longest anything in an update may be.</summary>
public static class UpdateLimits
{
    public const long ReleaseListBytes = 1024 * 1024;
    public const long ManifestBytes = 64 * 1024;
    public const long SignatureBytes = 1024;
    public const long BuildBytes = 100 * 1024 * 1024;
    public const long ExeBytes = 200 * 1024 * 1024;
    public const int NotesCharacters = 2000;
    public static readonly TimeSpan PerRequest = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan BuildDownload = TimeSpan.FromMinutes(10);
}
