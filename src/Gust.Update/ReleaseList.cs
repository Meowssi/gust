using System.Text.Json;

namespace Gust.Update;

/// <summary>A published release that is newer than this install: its number and where its files are.</summary>
public sealed record ReleaseCandidate(AppVersion Version, IReadOnlyDictionary<string, Uri> Assets);

/// <summary>
/// GitHub's list of releases. Read for the numbers and the file addresses alone: nothing in it is trusted, and nothing it
/// says is shown. What a release holds is what its signed manifest says.
/// </summary>
public static class ReleaseList
{
    /// <summary>The newest release this install may take, or null when there is none.</summary>
    /// <exception cref="FormatException">The answer is not a list of releases (a sign-in page, an error message).</exception>
    public static ReleaseCandidate? Newest(byte[] json, AppVersion installed)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(installed);
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) throw new FormatException("not a list of releases");
            ReleaseCandidate? best = null;
            foreach (var release in document.RootElement.EnumerateArray())
            {
                if (release.ValueKind != JsonValueKind.Object) continue;
                if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) continue;
                if (AppVersion.FromTag(Text(release, "tag_name")) is not { } version || !AppVersion.Offers(installed, version)) continue;
                if (best is null || version.CompareTo(best.Version) > 0) best = new ReleaseCandidate(version, Assets(release));
            }
            return best;
        }
        catch (JsonException ex)
        {
            throw new FormatException("not a list of releases", ex);
        }
    }

    private static Dictionary<string, Uri> Assets(JsonElement release)
    {
        var assets = new Dictionary<string, Uri>(StringComparer.Ordinal);
        if (!release.TryGetProperty("assets", out var list) || list.ValueKind != JsonValueKind.Array) return assets;
        foreach (var asset in list.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object) continue;
            if (Text(asset, "name") is { } name && Uri.TryCreate(Text(asset, "browser_download_url"), UriKind.Absolute, out var address))
                assets.TryAdd(name, address);
        }
        return assets;
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
